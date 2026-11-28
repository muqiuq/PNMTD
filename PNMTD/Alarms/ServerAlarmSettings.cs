using System.Text.Json;
using System.Text.Json.Serialization;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Alarms;

/// <summary>The kinds of login the login warnings choose from (docs/fix-run1-plan.md §5.4): the access watch's groups for servers.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LoginGroup>))]
public enum LoginGroup { Remote, Console, Network, Elevation, FileTransfer }

/// <summary>
/// A server's login warnings (docs/fix-run1-plan.md §5.4), every part settable: the level (Off by default, Warning once switched on),
/// successful and failed logins, the kinds (remote and console by default), every account or admins only, and the accounts and source
/// networks (CIDR) left out.
/// </summary>
public sealed record LoginAlarmSettings
{
    public AlarmLevel Level { get; init; } = AlarmLevel.Off;

    public bool Successful { get; init; } = true;

    public bool Failed { get; init; } = true;

    public IReadOnlyList<LoginGroup> Kinds { get; init; } = [LoginGroup.Remote, LoginGroup.Console];

    public bool AdminsOnly { get; init; }

    /// <summary>Accounts that never raise: <c>backup</c>, or <c>CONTOSO\svc-backup</c> (case-insensitive).</summary>
    public IReadOnlyList<string> ExceptAccounts { get; init; } = [];

    /// <summary>Source networks that never raise, normalised: <c>10.8.0.0/16</c>; an address is /32 or /128.</summary>
    public IReadOnlyList<string> ExceptNetworks { get; init; } = [];
}

/// <summary>
/// A server's conditions (docs/fix-run1-plan.md §5.3), stored as <c>agents.alarm_settings</c> (jsonb) and in the platform's defaults
/// (§5.7). The defaults are those of a new server: bursts of failed logins as a warning, critical entries off, unregistered keys as a
/// failure (Linux), logins off, security updates off (Linux), admin logins on. The OS update switches (466, 467) stay columns of their
/// own, with their own right (Servers: Manage).
/// </summary>
public sealed record ServerAlarmSettings
{
    /// <summary>454/954, 464/964: from <see cref="FailedLoginThreshold"/> in 10 minutes, lockouts, on Linux <i>not in sudoers</i>.</summary>
    public AlarmLevel FailedLogins { get; init; } = AlarmLevel.Warning;

    public int FailedLoginThreshold { get; init; } = 10;

    /// <summary>453/953, 463/963: Critical entries in the System and Application logs; the journal's emerg, alert and crit.</summary>
    public AlarmLevel CriticalEntries { get; init; } = AlarmLevel.Off;

    /// <summary>Linux: 465/965, an SSH key added that isn't registered as active.</summary>
    public AlarmLevel KeyAdded { get; init; } = AlarmLevel.Failure;

    /// <summary>Linux: 462/962 while security updates are pending longer than <see cref="SecurityUpdateDays"/>. Not an alarm: it lasts while they are pending.</summary>
    public AlarmLevel SecurityUpdates { get; init; } = AlarmLevel.Off;

    public int SecurityUpdateDays { get; init; } = 7;

    /// <summary>254, 264: an event in the OK range for a new admin login, never a state.</summary>
    public bool AdminLogins { get; init; } = true;

    /// <summary>455/955, 468/968 (§5.4).</summary>
    public LoginAlarmSettings Logins { get; init; } = new();

    public static readonly ServerAlarmSettings Defaults = new();

    /// <summary>The stored JSON, or the defaults when there is none or it doesn't read; a null part (<c>"logins": null</c>) is its default.</summary>
    public static ServerAlarmSettings Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Defaults;
        }
        try
        {
            return (AgentJson.Deserialize<ServerAlarmSettings>(json) ?? Defaults).Complete();
        }
        catch (JsonException)
        {
            return Defaults;
        }
    }

    /// <summary>No null parts: what JSON sent as null takes its default.</summary>
    public ServerAlarmSettings Complete()
    {
        var fresh = new LoginAlarmSettings();
        var l = Logins ?? fresh;
        return this with { Logins = l with { Kinds = l.Kinds ?? fresh.Kinds, ExceptAccounts = l.ExceptAccounts ?? [], ExceptNetworks = l.ExceptNetworks ?? [] } };
    }

    public string Serialize() => AgentJson.Serialize(this);

    /// <summary>Whether two settings are the same, value by value (the lists included).</summary>
    public bool Same(ServerAlarmSettings other) => Serialize() == other.Serialize();

    /// <summary>The level of an alarm kind's condition.</summary>
    public AlarmLevel LevelOf(string kind) => kind switch
    {
        SensorAlarmKinds.FailedLogins => FailedLogins,
        SensorAlarmKinds.CriticalEntry => CriticalEntries,
        SensorAlarmKinds.KeyAdded => KeyAdded,
        SensorAlarmKinds.Login => Logins.Level,
        _ => AlarmLevel.Off,
    };

    /// <summary>The settings with the conditions panel (everything but the logins) of <paramref name="source"/>.</summary>
    public ServerAlarmSettings WithConditions(ServerAlarmSettings source) => source with { Logins = Logins };

    /// <summary>The settings with the logins panel of <paramref name="source"/>.</summary>
    public ServerAlarmSettings WithLogins(ServerAlarmSettings source) => this with { Logins = source.Logins };

    /// <summary>
    /// Checked and normalised for saving (§5.3, §5.4): the threshold 2 to 1000, the days 1 to 365, at most 50 accounts and 50 networks,
    /// each network a CIDR (an address becomes /32 or /128), the kinds once each.
    /// </summary>
    public ServerAlarmSettings Normalized(Api.ApiValidator v, string prefix = "")
    {
        var logins = Complete().Logins;
        var accounts = (logins.ExceptAccounts ?? []).Select(a => a?.Trim() ?? "").Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var networks = new List<string>();
        foreach (var (entry, i) in (logins.ExceptNetworks ?? []).Select((n, i) => (n, i)))
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }
            var (cidr, error) = Connectors.ConnectorNetworks.Normalize(entry);
            v.Check(error is null, $"{prefix}logins.exceptNetworks.{i}", error ?? "");
            if (cidr is not null && !networks.Contains(cidr))
            {
                networks.Add(cidr);
            }
        }
        v.Check(FailedLoginThreshold is >= 2 and <= 1000, $"{prefix}failedLoginThreshold", "Between 2 and 1000 failed logins.")
            .Check(SecurityUpdateDays is >= 1 and <= 365, $"{prefix}securityUpdateDays", "Between 1 and 365 days.")
            .Check(accounts.Count <= 50, $"{prefix}logins.exceptAccounts", "At most 50 accounts.")
            .Check(accounts.All(a => a.Length <= 256), $"{prefix}logins.exceptAccounts", "An account has at most 256 characters.")
            .Check(networks.Count <= 50, $"{prefix}logins.exceptNetworks", "At most 50 networks.");
        return this with
        {
            Logins = logins with
            {
                Kinds = (logins.Kinds ?? []).Distinct().Order().ToList(),
                ExceptAccounts = accounts,
                ExceptNetworks = networks,
            },
        };
    }

    /// <summary>
    /// What changes from <paramref name="before"/> to these settings, in words (§5.7's preview): "Bursts of failed logins: Failure →
    /// Warning", "Logins, except accounts: none → backup". Only the given panels; Linux's own rows only on Linux.
    /// </summary>
    public IReadOnlyList<string> Changes(ServerAlarmSettings before, AgentPlatform platform, bool conditions = true, bool logins = true)
    {
        var lines = new List<string>();
        void Line<T>(string what, T was, T now, Func<T, string>? text = null)
        {
            var a = text is null ? $"{was}" : text(was);
            var b = text is null ? $"{now}" : text(now);
            if (a != b)
            {
                lines.Add($"{what}: {a} → {b}");
            }
        }
        string OnOff(bool value) => value ? "on" : "off";
        string List(IReadOnlyList<string> values) => values.Count == 0 ? "none" : string.Join(", ", values);
        if (conditions)
        {
            Line("Bursts of failed logins", before.FailedLogins, FailedLogins);
            Line("Failed logins in 10 min", before.FailedLoginThreshold, FailedLoginThreshold);
            Line("Critical entries", before.CriticalEntries, CriticalEntries);
            if (platform == AgentPlatform.Linux)
            {
                Line("Unregistered SSH keys", before.KeyAdded, KeyAdded);
                Line("Security updates pending", before.SecurityUpdates, SecurityUpdates);
                Line("Security updates after days", before.SecurityUpdateDays, SecurityUpdateDays);
            }
            Line("Admin logins", before.AdminLogins, AdminLogins, OnOff);
        }
        if (logins)
        {
            var (was, now) = (before.Logins, Logins);
            Line("Logins", was.Level, now.Level);
            Line("Logins, successful", was.Successful, now.Successful, OnOff);
            Line("Logins, failed", was.Failed, now.Failed, OnOff);
            Line("Logins, kinds", was.Kinds, now.Kinds, k => k.Count == 0 ? "none" : string.Join(", ", k.Order().Select(Words)));
            Line("Logins, accounts", was.AdminsOnly, now.AdminsOnly, a => a ? "admins only" : "every account");
            Line("Logins, except accounts", was.ExceptAccounts, now.ExceptAccounts, List);
            Line("Logins, except networks", was.ExceptNetworks, now.ExceptNetworks, List);
        }
        return lines;
    }

    /// <summary>A kind group in words: remote, console, network, elevation, file transfer.</summary>
    public static string Words(LoginGroup group) => group == LoginGroup.FileTransfer ? "file transfer" : group.ToString().ToLowerInvariant();

    /// <summary>A server's settings as the old columns had them (migration FixRun1ServerAlarms): <i>on</i> became Failure.</summary>
    public static ServerAlarmSettings FromSwitches(bool adminLogins, bool failedLogins, int threshold, bool critical, bool keyAdded, bool securityUpdates, int days) => new()
    {
        AdminLogins = adminLogins,
        FailedLogins = failedLogins ? AlarmLevel.Failure : AlarmLevel.Off,
        FailedLoginThreshold = threshold,
        CriticalEntries = critical ? AlarmLevel.Failure : AlarmLevel.Off,
        KeyAdded = keyAdded ? AlarmLevel.Failure : AlarmLevel.Off,
        SecurityUpdates = securityUpdates ? AlarmLevel.Failure : AlarmLevel.Off,
        SecurityUpdateDays = days,
    };

    /// <summary>The code of a condition at a level: the failure code, or its warning twin (§3.4).</summary>
    public static int CodeAt(int failureCode, AlarmLevel level) => level == AlarmLevel.Warning ? StatusCodeRules.WarningOf(failureCode) : failureCode;
}
