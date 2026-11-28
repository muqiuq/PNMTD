using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Cookie.Access;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Agents;

/// <summary>
/// Login warnings on servers (docs/fix-run1-plan.md §5.4): the new and grown login records of a batch, by the server's settings
/// (successful, failed, the kinds, admins only, except accounts and source networks), raise one alarm per outcome, account and source
/// (455/955, 468/968) that ends only when acknowledged. PNMT's own script runs under a run-as account (batch logons on Windows; su or
/// runuser on Linux) are skipped while they last. Independent of Cookie's access watch: no AI, and its <i>Expected</i> answers don't
/// silence these (§14.1, question 15). Lockouts, RDP connection records and the internet's invalid users never count (bursts have them).
/// </summary>
public static class ServerLoginAlarms
{
    /// <summary>A login older than this when it comes (an agent's backlog) raises nothing, as the access watch calls it late.</summary>
    public static readonly TimeSpan LateAfter = AccessWatch.LateAfter;

    /// <summary>A run's login may come a little before its start or after its end.</summary>
    private static readonly TimeSpan RunSlack = TimeSpan.FromMinutes(2);

    /// <summary>A login's kind group (the access watch's), or null for what never raises.</summary>
    public static LoginGroup? GroupOf(LogonKind kind) => kind is LogonKind.Lockout or LogonKind.RdpConnection ? null
        : AccessSignals.GroupOf(AccessTargetKind.Server, kind, AccessSignals.WayOf(kind)) switch
        {
            AccessSignals.Remote => LoginGroup.Remote,
            AccessSignals.Console => LoginGroup.Console,
            AccessSignals.Network => LoginGroup.Network,
            AccessSignals.Elevation => LoginGroup.Elevation,
            AccessSignals.FileTransfer => LoginGroup.FileTransfer,
            _ => null,
        };

    /// <summary>Whether a login raises by the settings (§5.4), PNMT's own runs apart.</summary>
    public static bool Counts(LoginAlarmSettings s, AgentLoginEntity l, DateTime now)
    {
        if (s.Level == AlarmLevel.Off || GroupOf(l.Kind) is not { } group || !s.Kinds.Contains(group))
        {
            return false;
        }
        if (l.Outcome == LogonOutcome.Success ? !s.Successful : !s.Failed)
        {
            return false;
        }
        if (l.User == LinuxLogins.InvalidUser || l.FailureReason == LinuxLogins.InvalidUser)
        {
            return false;
        }
        if (s.AdminsOnly && !l.IsAdmin)
        {
            return false;
        }
        return !ExceptedAccount(s.ExceptAccounts, l) && !ExceptedSource(s.ExceptNetworks, l.SourceAddress) && (l.LastAt ?? l.At) >= now - LateAfter;
    }

    /// <summary>An excepted account: <c>backup</c> matches it in any domain, <c>CONTOSO\backup</c> only there (case-insensitive).</summary>
    public static bool ExceptedAccount(IReadOnlyList<string> accounts, AgentLoginEntity l) => accounts.Any(a =>
        string.Equals(a, l.User, StringComparison.OrdinalIgnoreCase)
        || l.Domain is { } domain && string.Equals(a, $"{domain}\\{l.User}", StringComparison.OrdinalIgnoreCase));

    /// <summary>A source inside one of the excepted networks; a login without a source (the console) never is.</summary>
    public static bool ExceptedSource(IReadOnlyList<string> networks, string? source) =>
        networks.Count > 0 && source is not null && System.Net.IPAddress.TryParse(source, out var address)
        && Connectors.ConnectorNetworks.Contains(networks.Select(n => new Connectors.ConnectorNetwork(n, null)), address);

    /// <summary>
    /// "jdoe logged in from 10.1.2.3 via RDP (admin)", "jdoe became root via sudo", "3 failed logins for root from 203.0.113.5 via SSH"
    /// (§5.4). <paramref name="count"/>: the failures this occurrence adds.
    /// </summary>
    public static string Message(AgentLoginEntity l, int count)
    {
        var user = l.Domain is null ? l.User : $"{l.Domain}\\{l.User}";
        var from = l.SourceAddress is null ? "" : $" from {l.SourceAddress}";
        var how = How(l.Kind);
        if (l.Outcome == LogonOutcome.Failure)
        {
            return $"{count} failed {(count == 1 ? "login" : "logins")} for {user}{from} via {how}";
        }
        if (l.Kind is LogonKind.Sudo or LogonKind.Su)
        {
            return $"{user} became {l.TargetUser ?? "root"} via {how}";
        }
        return $"{user} logged in{from} via {how}{(l.IsAdmin ? " (admin)" : "")}";
    }

    /// <summary>One alarm per outcome, account and source (§5.4): a second login by the same person from there adds to it.</summary>
    public static string Key(AgentLoginEntity l) =>
        $"{(l.Outcome == LogonOutcome.Success ? "ok" : "failed")}|{(l.Domain is null ? l.User : $"{l.Domain}\\{l.User}").ToLowerInvariant()}|{l.SourceAddress ?? "local"}";

    private static string How(LogonKind kind) => kind switch
    {
        LogonKind.Rdp or LogonKind.RdpConnection => "RDP",
        LogonKind.Ssh => "SSH",
        LogonKind.WinRm => "WinRM",
        LogonKind.Sftp => "SFTP",
        LogonKind.Ftp => "FTP",
        LogonKind.Explicit => "explicit credentials",
        LogonKind.Cached => "cached credentials",
        var other => other.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Raises the alarms of a batch's new and grown records (<paramref name="grown"/>: each row with the count it gained), at the
    /// settings' level. Not saved; returns how many occurrences raised or refreshed an alarm.
    /// </summary>
    public static async Task<int> RaiseAsync(PnmtdDbContext db, AgentEntity agent, LoginAlarmSettings settings, IReadOnlyList<(AgentLoginEntity Row, int Added)> grown,
        CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var candidates = grown.Where(g => g.Added > 0 && Counts(settings, g.Row, now)).OrderBy(g => g.Row.At).ToList();
        if (candidates.Count == 0)
        {
            return 0;
        }
        var own = await OwnRunsAsync(db, agent.SensorId, candidates.Min(c => c.Row.At), candidates.Max(c => c.Row.LastAt ?? c.Row.At), ct);
        var platform = AgentPlatformInfo.Of(agent.Platform);
        var code = ServerAlarmSettings.CodeAt(platform.LoginCode, settings.Level);
        var raised = 0;
        foreach (var (row, added) in candidates)
        {
            if (IsOwn(own, row))
            {
                continue;
            }
            await SensorAlarmService.RaiseAsync(db, agent.SensorId, new AlarmRaise(SensorAlarmKinds.Login, Key(row), settings.Level, code, Message(row, added), added), ct);
            raised++;
        }
        return raised;
    }

    /// <summary>A script run of PNMT's under a run-as account (§5.4): the account, and while it lasted.</summary>
    public sealed record OwnRun(string Account, DateTime From, DateTime Until);

    /// <summary>PNMT's runs with an account on the server around these times (a run that never finished lasts until its timeout).</summary>
    public static async Task<List<OwnRun>> OwnRunsAsync(PnmtdDbContext db, Guid sensorId, DateTime first, DateTime last, CancellationToken ct)
    {
        var from = first - RunSlack - TimeSpan.FromDays(1);
        var to = last + RunSlack;
        var runs = await db.AgentScriptRuns.AsNoTracking()
            .Where(r => r.SensorId == sensorId && r.Account != null && r.StartedAt <= to && r.StartedAt >= from)
            .Select(r => new { r.Account, r.StartedAt, r.FinishedAt, r.TimeoutSeconds }).ToListAsync(ct);
        return runs.Select(r => new OwnRun(r.Account!, r.StartedAt - RunSlack, (r.FinishedAt ?? r.StartedAt.AddSeconds(Math.Max(60, r.TimeoutSeconds))) + RunSlack)).ToList();
    }

    /// <summary>
    /// PNMT's own: a batch logon (Windows, also its explicit credentials) or su/sudo (Linux, the run-as account as the target) of a
    /// run's account while the run lasted.
    /// </summary>
    public static bool IsOwn(IReadOnlyList<OwnRun> runs, AgentLoginEntity l)
    {
        var account = l.Kind switch
        {
            LogonKind.Batch or LogonKind.Explicit => l.User,
            LogonKind.Su or LogonKind.Sudo => l.TargetUser,
            _ => null,
        };
        return account is not null && runs.Any(r => SameAccount(r.Account, account) && r.From <= l.At && l.At <= r.Until);
    }

    /// <summary>The user part of both, case-insensitive: <c>CONTOSO\svc</c>, <c>svc@contoso.local</c> and <c>svc</c> are one.</summary>
    private static bool SameAccount(string a, string b) => string.Equals(UserPart(a), UserPart(b), StringComparison.OrdinalIgnoreCase);

    private static string UserPart(string account)
    {
        var name = account.Contains('\\') ? account[(account.LastIndexOf('\\') + 1)..] : account;
        return name.Contains('@') ? name[..name.IndexOf('@')] : name;
    }
}
