using System.Text.Json.Serialization;
using PNMTD.Alarms;
using PNMTD.Lib.Agent;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Alarms of servers and routers (docs/fix-run1-plan.md §5.2, §5.6), and the servers' defaults (§5.7).

/// <summary>
/// An alarm (§5.2): its kind, level and code, the newest occurrence's words, when it was raised and last seen, how often; once ended,
/// when, how (<c>acknowledged</c> or <c>setting-off</c>), by whom and the note.
/// </summary>
public sealed record SensorAlarmItem(
    Guid Id,
    string Kind,
    AlarmLevel Level,
    int Code,
    string Message,
    DateTime RaisedAt,
    DateTime LastSeenAt,
    int Count,
    DateTime? EndedAt,
    string? EndedBy,
    string? AcknowledgedByName,
    string? Note);

/// <summary>A sensor's alarms (§5.6): the open ones, newest first, and the last 50 that ended.</summary>
public sealed record SensorAlarmsView(Guid SensorId, IReadOnlyList<SensorAlarmItem> Open, IReadOnlyList<SensorAlarmItem> Ended);

/// <summary>Acknowledging one alarm or all (§5.6): an optional note (at most 500 characters), and the confirmation the dialog asked for.</summary>
public sealed record SensorAlarmAcknowledgeRequest(string? Note, bool Confirmed);

/// <summary>The panels of a server's settings that defaults can be applied to (§5.7).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DefaultsPanel>))]
public enum DefaultsPanel { Conditions, Logins, OsUpdates }

/// <summary>Which servers (§5.7): every server of the platform, a location's (its sub-locations too), or a selection.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DefaultsScope>))]
public enum DefaultsScope { All, Location, Selection }

/// <summary>A platform's defaults for new servers (§5.7): the conditions and login warnings; for Linux the OS update switches.</summary>
public sealed record AgentSettingDefaults(
    AgentPlatform Platform,
    ServerAlarmSettings Alarms,
    bool OsUpdatesEnabled,
    bool HighRiskEvents,
    bool UpdateFailedEvents,
    DateTime? ChangedAt,
    string? ChangedByName);

/// <summary>Saving a platform's defaults; the OS update switches only matter for Linux.</summary>
public sealed record AgentSettingDefaultsRequest(ServerAlarmSettings Alarms, bool OsUpdatesEnabled = true, bool HighRiskEvents = true, bool UpdateFailedEvents = true);

/// <summary>
/// <i>Apply to existing servers…</i> (§5.7): the panels, the servers (<see cref="LocationId"/> for <see cref="DefaultsScope.Location"/>,
/// <see cref="SensorIds"/> for <see cref="DefaultsScope.Selection"/>), and for applying the confirmation.
/// </summary>
public sealed record AgentDefaultsApplyRequest(
    IReadOnlyList<DefaultsPanel> Panels,
    DefaultsScope Scope,
    Guid? LocationId = null,
    IReadOnlyList<Guid>? SensorIds = null,
    bool Confirmed = false);

/// <summary>A server whose settings change, with what changes in words ("Bursts of failed logins: Failure → Warning").</summary>
public sealed record AgentDefaultsChange(Guid SensorId, Ref Host, string Name, IReadOnlyList<string> Changes);

/// <summary>The preview, and what applying did (§5.7): the servers looked at, and each one that changes. The same for both.</summary>
public sealed record AgentDefaultsPreview(AgentPlatform Platform, int Servers, IReadOnlyList<AgentDefaultsChange> Changes, bool Applied);
