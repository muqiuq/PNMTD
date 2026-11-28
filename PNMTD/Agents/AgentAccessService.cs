using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Agents;

/// <summary>
/// Logins and connections (docs/windows-sensor-plan.md §4.7; docs/linux-sensor-plan.md §5.6), of every platform: stored once
/// per log and record id (a record sent again updates its count, its last time and its logoff); the platform's admin login
/// (254, 264) for a new admin login of a kind that pages there (Windows: console, RDP, SSH, WinRM; Linux: SSH and console,
/// with the key of a key login), within the last hour; its login failures (454, 464) for a burst of failed logins from one
/// source or for one user, or a lockout. On Linux a <c>not in sudoers</c> pages too, and failures for accounts that don't
/// exist (<see cref="LinuxLogins.InvalidUser"/>, the internet's scanners) never count. sudo and su are stored, never page. Since
/// docs/fix-run1-plan.md §5.2 to §5.4 bursts raise alarms (954, 964 as a warning) that last until acknowledged, the login warnings
/// raise theirs (<see cref="ServerLoginAlarms"/>), and the condition is written at once.
/// </summary>
public sealed class AgentAccessService(IDbContextFactory<PnmtdDbContext> dbs, IOptionsMonitor<AgentOptions> options, Cookie.Access.AccessWatch watch,
    ServerConditions conditions)
{
    public const int MaxPerBatch = 1000;

    public async Task AccessAsync(AgentConnection connection, AccessBatch batch, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var agent = await db.Agents.Include(a => a.Sensor).ThenInclude(s => s.Parent).SingleOrDefaultAsync(a => a.SensorId == connection.SensorId, ct);
        if (agent is null || agent.AgentId != connection.AgentId)
        {
            return;
        }
        var platform = AgentPlatformInfo.Of(agent.Platform);
        var records = batch.Entries.Take(MaxPerBatch).ToList();
        var keys = records.Select(r => (Channel: Cuts.Cut(r.Channel, 200), r.RecordId)).ToList();
        var channels = keys.Select(k => k.Channel).Distinct().ToList();
        var ids = keys.Select(k => k.RecordId).Distinct().ToList();
        var existing = await db.AgentLogins.Where(l => l.SensorId == agent.SensorId && channels.Contains(l.Channel) && ids.Contains(l.RecordId))
            .ToDictionaryAsync(l => (l.Channel, l.RecordId), ct);
        var fresh = new List<AgentLoginEntity>();
        var touched = new List<AgentLoginEntity>();
        // docs/fix-run1-plan.md §5.4: what each record added, a new one its count, one sent again the count it grew by.
        var grown = new Dictionary<AgentLoginEntity, int>(ReferenceEqualityComparer.Instance);
        foreach (var record in records)
        {
            var key = (Cuts.Cut(record.Channel, 200), record.RecordId);
            if (!existing.TryGetValue(key, out var row))
            {
                row = new AgentLoginEntity { Id = Guid.NewGuid(), SensorId = agent.SensorId, Channel = key.Item1, RecordId = record.RecordId, Count = 0 };
                db.AgentLogins.Add(row);
                existing[key] = row;
                fresh.Add(row);
            }
            var before = row.Count;
            Apply(row, record);
            touched.Add(row);
            if (row.Count > before)
            {
                grown[row] = grown.GetValueOrDefault(row) + row.Count - before;
            }
        }
        if (agent.Platform == AgentPlatform.Linux)
        {
            // docs/linux-sensor-plan.md §6.3: a login with a key sets that key's last use for that account on this server.
            await SshKeyManager.SshKeyAuthorizations.UsedAsync(db, agent.SensorId, touched, ct);
        }

        var now = Clock.UtcNow;
        var write = agent.Sensor.Enabled && agent.Sensor.Parent.Enabled;
        var settings = Alarms.ServerAlarmSettings.Read(agent.AlarmSettings);
        var noted = false;
        if (write && settings.AdminLogins)
        {
            var admins = fresh.Where(l => l.Outcome == LogonOutcome.Success && l.IsAdmin && platform.AdminLoginKinds.Contains(l.Kind) && l.At > now.AddHours(-1)).ToList();
            var keyNames = agent.Platform == AgentPlatform.Linux ? await KeyNamesAsync(db, admins.Select(l => l.KeyFingerprint).OfType<string>().ToList(), ct) : null;
            foreach (var login in admins)
            {
                var message = agent.Platform == AgentPlatform.Linux ? LinuxAdminMessage(login, keyNames!) : AdminMessage(login);
                // A note in the OK range, never a state (docs/fix-run1-plan.md §5.3): the condition follows it.
                ServerConditions.Before(await SensorEventWriter.WriteAsync(db, agent.SensorId, platform.AdminLoginCode, message, platform.EventSource, ct));
                noted = true;
            }
        }
        await db.SaveChangesAsync(ct);
        var raised = false;
        var failures = settings.FailedLogins;
        if (write && failures != AlarmLevel.Off && records.Any(r => r.Outcome == LogonOutcome.Failure))
        {
            // docs/fix-run1-plan.md §5.2: an alarm per burst, raised or refreshed while it goes on, until it is acknowledged.
            var failed = touched.Where(l => l.Outcome == LogonOutcome.Failure).Distinct().ToList();
            var bursts = agent.Platform == AgentPlatform.Linux
                ? await LinuxBurstsAsync(db, agent, settings.FailedLoginThreshold, fresh, failed, ct)
                : await BurstsAsync(db, agent, settings.FailedLoginThreshold, records, failed, ct);
            var code = Alarms.ServerAlarmSettings.CodeAt(platform.LoginFailuresCode, failures);
            foreach (var (key, message) in bursts)
            {
                await Alarms.SensorAlarmService.RaiseAsync(db, agent.SensorId, new Alarms.AlarmRaise(Alarms.SensorAlarmKinds.FailedLogins, key, failures, code, message), ct);
                raised = true;
            }
        }
        if (write && settings.Logins.Level != AlarmLevel.Off)
        {
            raised |= await ServerLoginAlarms.RaiseAsync(db, agent, settings.Logins, [.. grown.Select(g => (g.Key, g.Value))], ct) > 0;
        }
        if (raised || noted)
        {
            // The condition at once (§5.2); after admin logins alone only while it isn't OK, so a bad state stays bad.
            await db.SaveChangesAsync(ct);
            await conditions.WriteAsync(db, agent.SensorId, new Alarms.ConditionWrite(OnlyIfProblem: !raised), ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        // The access watch (docs/cookie-access-plan.md §4): the new logins, once stored, whatever it finds.
        if (write)
        {
            await watch.ServerLoginsAsync(agent.SensorId, [.. fresh.Select(f => f.Id)], ct);
        }
    }

    private static void Apply(AgentLoginEntity row, LoginRecord record)
    {
        row.At = record.At.UtcDateTime;
        row.LastAt = record.LastAt?.UtcDateTime;
        row.Count = Math.Max(1, record.Count);
        row.Outcome = record.Outcome;
        row.FailureReason = Cuts.CutOrNull(record.FailureReason, 100);
        row.User = Cuts.Cut(record.User, 256);
        row.Domain = Cuts.CutOrNull(record.Domain, 256);
        row.IsAdmin = record.IsAdmin;
        row.Kind = record.Kind;
        row.AuthPackage = Cuts.CutOrNull(record.AuthPackage, 50);
        row.SourceAddress = Cuts.CutOrNull(record.SourceAddress, 100);
        row.SourcePort = record.SourcePort;
        row.Workstation = Cuts.CutOrNull(record.Workstation, 256);
        row.Elevated = record.Elevated;
        row.LogonId = Cuts.CutOrNull(record.LogonId, 40);
        row.LoggedOffAt = record.LoggedOffAt?.UtcDateTime ?? row.LoggedOffAt;
        // Linux (docs/linux-sensor-plan.md §5.6).
        row.KeyFingerprint = Cuts.CutOrNull(record.KeyFingerprint, 100);
        row.TargetUser = Cuts.CutOrNull(record.TargetUser, 256);
        row.Command = Cuts.CutOrNull(record.Command, 2000);
        row.TriedUsers = record.TriedUsers is { Count: > 0 } tried ? tried.Take(10).Select(u => Cuts.Cut(u, 256)).ToList() : null;
    }

    /// <summary>"CONTOSO\jdoe: RDP from 10.0.4.17 (Kerberos)" (§4.7).</summary>
    public static string AdminMessage(AgentLoginEntity login)
    {
        var how = login.Kind switch
        {
            LogonKind.Rdp => "RDP",
            LogonKind.Ssh => "SSH",
            LogonKind.WinRm => "WinRM",
            LogonKind.Console => "console",
            var other => other.ToString(),
        };
        var user = login.Domain is null ? login.User : $"{login.Domain}\\{login.User}";
        var from = login.SourceAddress is null ? "" : $" from {login.SourceAddress}";
        var details = string.Join(", ", new[] { login.AuthPackage, login.Elevated == true ? "elevated" : null }.Where(d => d is not null));
        return $"{user}: {how}{from}{(details.Length > 0 ? $" ({details})" : "")}";
    }

    /// <summary>
    /// Linux's 264 (docs/linux-sensor-plan.md §5.6): "root: SSH from 10.0.4.17 with key SHA256:Kq1f9hJ0…rS2A", "root: SSH from
    /// 10.0.4.17 (password)", "root: console (tty1, password)".
    /// </summary>
    public static string LinuxAdminMessage(AgentLoginEntity login, IReadOnlyDictionary<string, SshKeyName> keyNames)
    {
        var how = login.Kind == LogonKind.Console ? "console" : login.Kind.ToString().ToUpperInvariant();
        var from = login.SourceAddress is not null ? $" from {login.SourceAddress}" : "";
        var with = login.KeyFingerprint is { } fingerprint ? $" with {KeyText(fingerprint, keyNames.GetValueOrDefault(fingerprint))}" : "";
        var details = new[] { login.SourceAddress is null ? login.Workstation : null, login.KeyFingerprint is null ? login.AuthPackage : null }.OfType<string>().ToList();
        return $"{login.User}: {how}{from}{with}{(details.Count > 0 ? $" ({string.Join(", ", details)})" : "")}";
    }

    /// <summary>
    /// How a key is named in events and messages: "key SHA256:Kq1f9hJ0…rS2A" while it isn't registered; with the key manager
    /// (docs/linux-sensor-plan.md §6.4) "key Philipp, laptop (philipp)". The one place that words a key, with <see cref="KeyName"/>.
    /// </summary>
    public static string KeyText(string fingerprint, SshKeyName? name = null) => "key " + KeyName(fingerprint, name);

    /// <summary>A key by its registration, without "key": "Philipp, laptop (philipp)", "Backup server bkp-01 (storage team)", or the short fingerprint.</summary>
    public static string KeyName(string fingerprint, SshKeyName? name = null) =>
        name is null ? SshKeys.Short(fingerprint) : $"{name.Name}{(name.Owner is { Length: > 0 } owner ? $" ({owner})" : "")}";

    /// <summary>
    /// The registered names of these keys, by fingerprint (docs/linux-sensor-plan.md §6.4): from <c>ssh_keys</c>, joined by the
    /// fingerprint's value, with the owner's user name, or the owner's text ("former user jdoe" once the user is deleted). Every
    /// message that names a key comes through here, so a key registered later is named in past logins too.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, SshKeyName>> KeyNamesAsync(PnmtdDbContext db, IReadOnlyCollection<string> fingerprints, CancellationToken ct)
    {
        var registered = await SshKeyManager.SshKeyRegistry.ByFingerprintAsync(db, fingerprints, ct);
        return registered.ToDictionary(p => p.Key, p => p.Value.Naming, StringComparer.Ordinal);
    }

    /// <summary>
    /// Linux's 464 (docs/linux-sensor-plan.md §5.6), as alarms by key (docs/fix-run1-plan.md §5.2): the threshold of failures against
    /// existing accounts within the window from one source or for one user (sudo and su have no source), and each new <c>not in
    /// sudoers</c> and lockout. Failures for accounts that don't exist (<see cref="LinuxLogins.InvalidUser"/>) never count. Only the
    /// sources and users of this batch's failures, so a repeat counts once per batch; stable words while a burst lasts.
    /// </summary>
    private async Task<List<(string Key, string Message)>> LinuxBurstsAsync(PnmtdDbContext db, AgentEntity agent, int setThreshold,
        IReadOnlyList<AgentLoginEntity> fresh, IReadOnlyList<AgentLoginEntity> failed, CancellationToken ct)
    {
        var minutes = Math.Clamp(options.CurrentValue.FailedLoginWindowMinutes, 1, 60);
        var since = Clock.UtcNow.AddMinutes(-minutes);
        var failures = await db.AgentLogins.AsNoTracking()
            .Where(l => l.SensorId == agent.SensorId && l.Outcome == LogonOutcome.Failure && (l.LastAt ?? l.At) >= since
                && (l.FailureReason == null || l.FailureReason != LinuxLogins.InvalidUser))
            .Select(l => new { l.User, l.SourceAddress, l.Count, l.Kind, l.FailureReason })
            .ToListAsync(ct);
        var sources = failed.Select(l => l.SourceAddress).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var users = failed.Select(l => l.User).ToHashSet(StringComparer.Ordinal);
        var threshold = Math.Max(2, setThreshold);
        var messages = new List<(string, string)>();
        foreach (var source in failures.Where(f => f.SourceAddress is not null && sources.Contains(f.SourceAddress)).GroupBy(f => f.SourceAddress!))
        {
            if (source.Sum(f => f.Count) >= threshold)
            {
                var names = source.Select(f => f.User).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(5).ToList();
                messages.Add(($"source:{source.Key}", $"Failed logins from {source.Key}: at least {threshold} in {minutes} min (users: {string.Join(", ", names)})"));
            }
        }
        foreach (var user in failures.Where(f => users.Contains(f.User)).GroupBy(f => f.User, StringComparer.Ordinal))
        {
            // Once from one source, the source's message says it already.
            var from = user.Select(f => f.SourceAddress).Distinct().ToList();
            if (user.Sum(f => f.Count) >= threshold && (from.Count > 1 || from[0] is null))
            {
                var kinds = string.Join(", ", user.Select(f => f.Kind.ToString()).Distinct().Order(StringComparer.Ordinal));
                messages.Add(($"user:{user.Key}", $"Failed logins for {user.Key}: at least {threshold} in {minutes} min ({kinds})"));
            }
        }
        foreach (var refused in fresh.Where(l => l.Outcome == LogonOutcome.Failure && l.FailureReason == LinuxLogins.NotInSudoers))
        {
            messages.Add(($"sudoers:{refused.User}",
                $"{refused.User}: not in sudoers ({refused.Kind.ToString().ToLowerInvariant()}{(refused.Workstation is { } tty ? " on " + tty : "")})"));
        }
        foreach (var locked in fresh.Where(l => l.Outcome == LogonOutcome.Failure && l.FailureReason == LinuxLogins.Lockout))
        {
            var from = locked.SourceAddress ?? locked.Workstation;
            messages.Add(($"lockout:{locked.User}", $"{locked.User} locked{(from is null ? "" : $" (from {from})")}"));
        }
        return messages.DistinctBy(m => m.Item1).Take(10).ToList();
    }

    /// <summary>
    /// The bursts (§4.7), as alarms by key (docs/fix-run1-plan.md §5.2): the threshold of failed logins within the window from one source
    /// or for one user, and lockouts. Only the sources and users of this batch's failures; stable words while a burst lasts.
    /// </summary>
    private async Task<List<(string Key, string Message)>> BurstsAsync(PnmtdDbContext db, AgentEntity agent, int setThreshold, IReadOnlyList<LoginRecord> records,
        IReadOnlyList<AgentLoginEntity> failed, CancellationToken ct)
    {
        var minutes = Math.Clamp(options.CurrentValue.FailedLoginWindowMinutes, 1, 60);
        var since = Clock.UtcNow.AddMinutes(-minutes);
        var failures = await db.AgentLogins.AsNoTracking()
            .Where(l => l.SensorId == agent.SensorId && l.Outcome == LogonOutcome.Failure && (l.LastAt ?? l.At) >= since)
            .Select(l => new { l.User, l.Domain, l.SourceAddress, l.Count, l.Kind, l.Workstation })
            .ToListAsync(ct);
        static string UserOf(string user, string? domain) => domain is null ? user : $"{domain}\\{user}";
        var sources = failed.Select(l => l.SourceAddress).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var users = failed.Select(l => UserOf(l.User, l.Domain)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var threshold = Math.Max(2, setThreshold);
        var messages = new List<(string, string)>();
        foreach (var source in failures.Where(f => f.SourceAddress is not null && f.Kind != LogonKind.Lockout && sources.Contains(f.SourceAddress)).GroupBy(f => f.SourceAddress!))
        {
            var count = source.Sum(f => f.Count);
            if (count >= threshold)
            {
                var names = source.Select(f => f.User).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
                messages.Add(($"source:{source.Key}", $"Failed logins from {source.Key}: at least {threshold} in {minutes} min (users: {string.Join(", ", names)})"));
            }
        }
        foreach (var user in failures.Where(f => f.Kind != LogonKind.Lockout && users.Contains(UserOf(f.User, f.Domain)))
                     .GroupBy(f => UserOf(f.User, f.Domain), StringComparer.OrdinalIgnoreCase))
        {
            var count = user.Sum(f => f.Count);
            if (count >= threshold && user.Select(f => f.SourceAddress).Distinct().Count() > 1)
            {
                messages.Add(($"user:{user.Key.ToLowerInvariant()}", $"Failed logins for {user.Key}: at least {threshold} in {minutes} min from several sources"));
            }
        }
        foreach (var lockout in records.Where(r => r.Kind == LogonKind.Lockout))
        {
            messages.Add(($"lockout:{lockout.User.ToLowerInvariant()}", $"{lockout.User} locked out{(lockout.Workstation is null ? "" : $" (from {lockout.Workstation})")}"));
        }
        return messages.DistinctBy(m => m.Item1).Take(10).ToList();
    }
}

/// <summary>
/// A key's registered name and owner (docs/linux-sensor-plan.md §6.4): what <see cref="AgentAccessService.KeyText"/> names it by. The
/// owner is the user's name or the owner's text; <see cref="Retired"/>: registered, but retired (465 when it appears).
/// </summary>
public sealed record SshKeyName(string Name, string? Owner, bool Retired = false);
