using System.Text.Json.Serialization;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Api.V1.Contracts;

/// <summary>
/// <c>GET /system/info</c>. Signed out, only <see cref="Identity"/> (for the login screen); signed in,
/// also the version, the public address, the time zone of per-day values, the 2FA policy, whether the WireGuard
/// gateway is on (docs/mikrotik-plan.md §3.1), whether Redmine and Zabbix are configured, the menus the deployment
/// hides from the drawer (redmine, mail, zabbix: Redmine__HideMenu, Mail__HideMenu, Zabbix__HideMenu), whether Licences &amp; services
/// is turned on (Licenses__Enabled, docs/licences-plan.md §13.2), and whether the git service is configured (Repositories__ServiceKey,
/// docs/git-repositories-plan.md §9).
/// </summary>
public sealed record SystemInfo(
    string Identity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Version = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicBaseUrl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TimeZone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TotpPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? WireGuard = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Redmine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Zabbix = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? HiddenMenus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Licenses = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Repositories = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SignInInfo? SignIn = null);

/// <summary>
/// The sign-in's passkey settings (docs/more-features-2-plan.md §3.8), for Admin → System: the mode, the policy, the limit, and the RP ID
/// passkeys are bound to (null: localhost only).
/// </summary>
public sealed record SignInInfo(string Factors, string PasskeyPolicy, int MaxPasskeys, string? PasskeyRpId);

/// <summary>
/// <c>GET /system/uplink</c>: UplinkCheckTask's view of the internet connection. Without the
/// UplinkCheck settings it never runs, and the uplink counts as up.
/// </summary>
public sealed record UplinkStatus(bool Configured, bool IsUp, DateTime? LastRun, DateTime? LastSuccessfulRun);

/// <summary>
/// A background task's last run against its interval. State: <c>ok</c>, <c>late</c> (no run for
/// three intervals and a minute), <c>notRun</c> (never ran) or <c>off</c> (not configured, or
/// background tasks disabled).
/// </summary>
public sealed record TaskStatus(string Name, string Key, int IntervalSeconds, DateTime? LastRun, string State);

/// <summary>
/// A status code as the docs and the UI's code labels show it. <see cref="Kind"/> by <see cref="StatusCodeRules"/>
/// (docs/fix-run1-plan.md §3.1): 0 to 399 a success, 900 to 999 a warning, any other a failure. <see cref="Success"/>: a success.
/// </summary>
public sealed record StatusCodeInfo(int Code, string Name, bool Success, string Description)
{
    public CodeKind Kind => StatusCodeRules.KindOf(Code);
}

public sealed record SensorTypeInfo(SensorType Type, string Description, string? Parameters, bool CanCreate, bool UsesInterval);

public sealed record NotificationRuleTypeInfo(NotificationRuleType Type, string Description);
