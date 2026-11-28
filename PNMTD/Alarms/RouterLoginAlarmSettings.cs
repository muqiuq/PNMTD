using System.Text.Json;
using System.Text.Json.Serialization;
using PNMTD.Lib.Agent;
using PNMTD.Models.Db;

namespace PNMTD.Alarms;

/// <summary>The ways into a router the login warnings choose from (docs/fix-run1-plan.md §6.2), as RouterOS's log names them.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RouterLoginWay>))]
public enum RouterLoginWay { Winbox, WebFig, Api, Ssh, Telnet, Ftp, Console }

/// <summary>
/// A router's login warnings (docs/fix-run1-plan.md §6.2), stored as <c>mikrotik_routers.login_alarms</c> (jsonb; null: these defaults):
/// the level (Off by default), successful and failed logins, the ways (every one by default), and the accounts and source networks
/// (CIDR) left out, as on servers (§5.4). <i>WireGuard only</i> routers have no log: for them it is off whatever it says.
/// </summary>
public sealed record RouterLoginAlarmSettings
{
    public AlarmLevel Level { get; init; } = AlarmLevel.Off;

    public bool Successful { get; init; } = true;

    public bool Failed { get; init; } = true;

    public IReadOnlyList<RouterLoginWay> Ways { get; init; } = AllWays;

    /// <summary>Accounts that never raise: <c>backup</c> (case-insensitive).</summary>
    public IReadOnlyList<string> ExceptAccounts { get; init; } = [];

    /// <summary>Source networks that never raise, normalised: <c>10.8.0.0/16</c>; an address is /32 or /128.</summary>
    public IReadOnlyList<string> ExceptNetworks { get; init; } = [];

    public static readonly IReadOnlyList<RouterLoginWay> AllWays = Enum.GetValues<RouterLoginWay>();

    public static readonly RouterLoginAlarmSettings Defaults = new();

    /// <summary>The stored JSON, or the defaults when there is none or it doesn't read; a null list is its default.</summary>
    public static RouterLoginAlarmSettings Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Defaults;
        }
        try
        {
            return (AgentJson.Deserialize<RouterLoginAlarmSettings>(json) ?? Defaults).Complete();
        }
        catch (JsonException)
        {
            return Defaults;
        }
    }

    /// <summary>The router's settings in effect: off for a <i>WireGuard only</i> router, which has no log to read.</summary>
    public static RouterLoginAlarmSettings Of(MikrotikRouterEntity router)
    {
        var settings = Read(router.LoginAlarms);
        return router.Mode == Lib.Mikrotik.MikrotikMode.WireGuardOnly ? settings with { Level = AlarmLevel.Off } : settings;
    }

    /// <summary>No null parts: what JSON sent as null takes its default.</summary>
    public RouterLoginAlarmSettings Complete() => this with { Ways = Ways ?? AllWays, ExceptAccounts = ExceptAccounts ?? [], ExceptNetworks = ExceptNetworks ?? [] };

    public string Serialize() => AgentJson.Serialize(this);

    /// <summary>
    /// Checked and normalised for saving (§6.2), as a server's logins (§5.4): at most 50 accounts and 50 networks, each network a CIDR
    /// (an address becomes /32 or /128), the ways once each.
    /// </summary>
    public RouterLoginAlarmSettings Normalized(Api.ApiValidator v, string prefix = "")
    {
        var s = Complete();
        var accounts = s.ExceptAccounts.Select(a => a?.Trim() ?? "").Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var networks = new List<string>();
        foreach (var (entry, i) in s.ExceptNetworks.Select((n, i) => (n, i)))
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }
            var (cidr, error) = Connectors.ConnectorNetworks.Normalize(entry);
            v.Check(error is null, $"{prefix}exceptNetworks.{i}", error ?? "");
            if (cidr is not null && !networks.Contains(cidr))
            {
                networks.Add(cidr);
            }
        }
        v.Check(Enum.IsDefined(s.Level), $"{prefix}level", "Off, Warning or Failure.")
            .Check(s.Ways.All(Enum.IsDefined), $"{prefix}ways", "WinBox, WebFig, API, SSH, Telnet, FTP or the console.")
            .Check(accounts.Count <= 50, $"{prefix}exceptAccounts", "At most 50 accounts.")
            .Check(accounts.All(a => a.Length <= 256), $"{prefix}exceptAccounts", "An account has at most 256 characters.")
            .Check(networks.Count <= 50, $"{prefix}exceptNetworks", "At most 50 networks.");
        return s with { Ways = s.Ways.Distinct().Order().ToList(), ExceptAccounts = accounts, ExceptNetworks = networks };
    }

    /// <summary>The way of a login as the router's log gave it (<see cref="Lib.Mikrotik.RouterLogins.KindOf"/>), or null for another.</summary>
    public static RouterLoginWay? WayOf(LogonKind kind) => kind switch
    {
        LogonKind.Winbox => RouterLoginWay.Winbox,
        LogonKind.Web => RouterLoginWay.WebFig,
        LogonKind.Api => RouterLoginWay.Api,
        LogonKind.Ssh => RouterLoginWay.Ssh,
        LogonKind.Telnet => RouterLoginWay.Telnet,
        LogonKind.Ftp => RouterLoginWay.Ftp,
        LogonKind.Console => RouterLoginWay.Console,
        _ => null,
    };
}
