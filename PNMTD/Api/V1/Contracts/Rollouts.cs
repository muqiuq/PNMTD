using System.Text.Json.Serialization;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Rollouts (docs/fix-run1-plan.md §8.4): many servers updated in waves, their agents or their Linux packages, never both in one rollout.

/// <summary>The order servers go in (§8.4.1): the least important first, by location, or as listed.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutOrder>))]
public enum RolloutOrder { LeastImportantFirst, ByLocation, AsListed }

/// <summary>
/// After the update (§8.4.1): never; at the server's next allowed time (PNMT asks, and the server counts as done for the waves while its
/// reboot waits); as soon as the server allows (PNMT asks, and the wave waits for the boot). PNMT can't force a reboot (§7).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutReboot>))]
public enum RolloutReboot { Never, NextAllowed, AsSoonAsAllowed }

/// <summary>
/// When failures reach <see cref="RolloutOptions.StopAfter"/> (§8.4.1, §14.2 "stop and pause after 1 failure"): the rollout pauses and waits for
/// a person (935), or it stops (435). Below that, a failure doesn't hold the others up.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutOnFailure>))]
public enum RolloutOnFailure { Pause, GoOn }

/// <summary>A server offline at its turn (§8.4.1): skipped, taken when it comes back until the rollout ends, or for at most N hours.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutOffline>))]
public enum RolloutOffline { Skip, WaitUntilEnd, WaitHours }

/// <summary>Which Linux servers an OS update rollout takes (§8.4.1): those with pending updates, with security updates, with high-risk findings.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutOsFilter>))]
public enum RolloutOsFilter { Pending, Security, HighRisk }

/// <summary>Only within these hours and days, in each server's local time (§8.4.1): <c>22:00</c> to <c>04:00</c> runs across midnight; the days are the window's first.</summary>
public sealed record RolloutWindow(string From, string To, IReadOnlyList<string> Days);

/// <summary>
/// A rollout's options (§8.4.1, §8.4.4; the defaults of §14.2): the order and waves, the window, the checks, the reboot, the problems, quiet
/// while updating, the reporting; for OS updates the mode, the lists first and whether servers whose upgrade removes packages are taken.
/// <see cref="Defaults"/> gives each kind's. Saved as a preset by name; fixed once the rollout is created.
/// </summary>
public sealed record RolloutOptions(
    RolloutOrder Order = RolloutOrder.LeastImportantFirst,
    int Canary = 1,
    int WaveSize = 5,
    bool WavePercent = false,
    int Concurrency = 2,
    int PauseMinutes = 10,
    RolloutWindow? Window = null,
    int BackMinutes = 5,
    int StableMinutes = 10,
    bool StateCheck = true,
    bool ServicesCheck = true,
    bool DiagnosticsCheck = false,
    RolloutReboot Reboot = RolloutReboot.Never,
    bool OnlyWhenNeeded = false,
    bool ChecksAfterReboot = true,
    bool WarningsFail = false,
    int StopAfter = 1,
    bool StopAfterPercent = false,
    RolloutOnFailure OnFailure = RolloutOnFailure.Pause,
    RolloutOffline Offline = RolloutOffline.WaitUntilEnd,
    int OfflineHours = 4,
    bool Retry = false,
    bool Quiet = true,
    int QuietMinutes = 30,
    bool Report = true,
    OsUpgradeMode Mode = OsUpgradeMode.Upgrade,
    bool ListsFirst = true,
    bool IncludeRemovals = false)
{
    /// <summary>§14.2: agent updates back within 5 min, no reboot, quiet 30 min; OS updates the run within 60 min, a reboot only when needed at the next allowed time, quiet 120 min.</summary>
    public static RolloutOptions Defaults(RolloutKind kind) => kind == RolloutKind.AgentUpdate
        ? new RolloutOptions()
        : new RolloutOptions(BackMinutes: 60, Reboot: RolloutReboot.NextAllowed, OnlyWhenNeeded: true, QuietMinutes: 120);
}

/// <summary>
/// Which servers (§8.4.1): the selection (<see cref="Ids"/>, in this order), or a filter: the platforms (agent updates; OS updates are Linux),
/// a location, the importances, the agent updates' <i>outdated only</i>, the OS updates' filter. <see cref="Excluded"/>: never taken.
/// </summary>
public sealed record RolloutServers(
    IReadOnlyList<Guid>? Ids = null,
    IReadOnlyList<AgentPlatform>? Platforms = null,
    Guid? LocationId = null,
    IReadOnlyList<Importance>? Importances = null,
    bool OutdatedOnly = true,
    RolloutOsFilter OsFilter = RolloutOsFilter.Pending,
    IReadOnlyList<Guid>? Excluded = null);

/// <summary>
/// A new rollout, or its preview (§8.4.3): the kind, a name (else one is made), which servers, the options (else the preset's, else the
/// kind's <i>Default</i>), and when it starts (null: now).
/// </summary>
public sealed record RolloutRequest(RolloutKind Kind, string? Name, RolloutServers? Servers, RolloutOptions? Options = null, Guid? PresetId = null,
    DateTime? StartAt = null);

/// <summary>
/// A server in the preview (§8.4.3): its place, whether it is connected, its zone (the window and the reboot go by it), agent updates from →
/// to, OS updates the pending packages (security among them) and what a full upgrade would remove; <see cref="Reason"/> why it is skipped.
/// </summary>
public sealed record RolloutPreviewServer(
    Guid SensorId,
    string Name,
    AgentPlatform Platform,
    string? Location,
    Importance Importance,
    bool Connected,
    string? TimeZone,
    string? From,
    string? To,
    int? Packages,
    int? Security,
    IReadOnlyList<string> Removals,
    string? RemovalsHash,
    string? Reason);

/// <summary>A wave as it will run: 0 is the canary.</summary>
public sealed record RolloutPreviewWave(int Number, string Label, IReadOnlyList<RolloutPreviewServer> Servers);

/// <summary>
/// Before a rollout starts (§8.4.3): the waves as they will run, the skipped servers and why, the estimated time (without waiting for a window or
/// for offline servers), the versions it pins or its mode, and the options it would run with.
/// </summary>
public sealed record RolloutPreview(
    RolloutKind Kind,
    string Name,
    string? WindowsVersion,
    string? LinuxVersion,
    OsUpgradeMode? Mode,
    IReadOnlyList<RolloutPreviewWave> Waves,
    IReadOnlyList<RolloutPreviewServer> Skipped,
    int EstimateMinutes,
    RolloutOptions Options,
    IReadOnlyList<string> Notes);

/// <summary>The servers by where they are: done, on the way, waiting, failed (refused, rolled back, failed), skipped (and offline).</summary>
public sealed record RolloutCounts(int Total, int Done, int Running, int Waiting, int Failed, int Skipped);

/// <summary>
/// A rollout in the list (§8.4.3): its kind, name and state, the version or the mode, the progress, who started it and when, the estimated
/// end; <see cref="NeedsPerson"/> and <see cref="Reason"/> when it paused or stopped by itself.
/// </summary>
public sealed record RolloutItem(
    Guid Id,
    RolloutKind Kind,
    string Name,
    RolloutState State,
    string? Version,
    OsUpgradeMode? Mode,
    RolloutCounts Counts,
    string CreatedByName,
    DateTime CreatedAt,
    DateTime? StartAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    DateTime? EstimatedEnd,
    bool NeedsPerson,
    string? Reason);

/// <summary>
/// A server's row (§8.4.3): its state and since when (<see cref="LeftSeconds"/>: of the stable period), agent updates from → to and the agent
/// log's last line, OS updates the run (its log on the server's page) with what it upgraded, installed and removed, <i>reboot needed</i> and
/// the services left on old libraries; the reboot; why it failed.
/// </summary>
public sealed record RolloutTargetView(
    Guid Id,
    Guid SensorId,
    string Name,
    AgentPlatform Platform,
    int Wave,
    int Position,
    RolloutTargetState State,
    DateTime StateAt,
    string? Reason,
    bool Failure,
    int? LeftSeconds,
    DateTime? StartedAt,
    DateTime? EndedAt,
    string? FromVersion,
    string? ToVersion,
    string? LastLog,
    Guid? RunId,
    OsUpdateState? Outcome,
    int? Packages,
    int? Upgraded,
    int? Installed,
    IReadOnlyList<string> Removed,
    bool RebootNeeded,
    IReadOnlyList<string> ServicesToRestart,
    string? Reboot);

public sealed record RolloutLogItem(DateTime At, RolloutLogKind Kind, string Message, Guid? SensorId);

/// <summary>
/// A rollout's page (§8.4.3): the header's item, its options and servers (read only once created), the versions it pinned, a row per server in
/// wave order, and the timeline, newest first. <see cref="CanAct"/>: the caller has the kind's right (Pause, Resume, Stop, Retry failed).
/// </summary>
public sealed record RolloutDetail(
    RolloutItem Rollout,
    RolloutOptions Options,
    RolloutServers Servers,
    string? WindowsVersion,
    string? LinuxVersion,
    IReadOnlyList<RolloutTargetView> Targets,
    IReadOnlyList<RolloutLogItem> Timeline,
    bool CanAct);

public sealed class RolloutQuery : PageQuery
{
    public RolloutKind? Kind { get; set; }

    public RolloutState? State { get; set; }
}

/// <summary>A server's rollout while it is updated (§8.4.3): <i>Updating (rollout "Night")</i> on its status strip.</summary>
public sealed record RolloutRef(Guid Id, string Name, RolloutKind Kind, RolloutTargetState State);

/// <summary>A preset (§8.4.1): a kind's options under a name; the <i>Default</i> can't be deleted.</summary>
public sealed record RolloutPresetItem(Guid Id, RolloutKind Kind, string Name, RolloutOptions Options, bool IsDefault, DateTime ChangedAt, string? ChangedByName);

public sealed record RolloutPresetRequest(RolloutKind Kind, string Name, RolloutOptions Options);
