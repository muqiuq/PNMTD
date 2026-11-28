using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;
using PNMTD.Lib.Agent;

namespace PNMTD.Models.Db;

// Rollouts (docs/fix-run1-plan.md §8.4; migration FixRun1Rollouts): many servers updated in waves, their agents or their Linux packages,
// never both in one rollout. The rollout, one row per server, the rollout's log, and the presets of each kind.

/// <summary>What a rollout does (§8.4), chosen when it is created and never changed: the agents to the version PNMT offers, or apt's upgrade.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutKind>))]
public enum RolloutKind { AgentUpdate, OsUpdate }

/// <summary>
/// A rollout's state (§8.4.2): scheduled (it starts at its time), running, paused (the running servers finish, none starts; by a person, or by
/// itself after a failure or a changed version, waiting for a person), stopped (as paused, and ended), done.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutState>))]
public enum RolloutState { Scheduled, Running, Paused, Stopped, Done }

/// <summary>
/// A server's state in its rollout (§8.4.2). On the way: waiting; the lists (OS updates: <c>apt-get update</c> first); requested; downloading,
/// installing (agent updates, as the agent reports them); running (OS updates, the run's log live); stable (the checks for N minutes);
/// checking (an assigned diagnostics set runs); rebooting. The ends: done; skipped (why); offline; refused (why); rolled back; failed (why).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RolloutTargetState>))]
public enum RolloutTargetState { Waiting, Lists, Requested, Downloading, Installing, Running, Stable, Checking, Rebooting, Done, Skipped, Offline, Refused, RolledBack, Failed }

[JsonConverter(typeof(JsonStringEnumConverter<RolloutLogKind>))]
public enum RolloutLogKind { Info, Server, Problem, Person }

/// <summary>
/// A rollout (§8.4.2): its kind and name, its options (<c>RolloutOptions</c> as JSON, fixed once created) and which servers (<c>RolloutServers</c>),
/// its state, the version per platform it pinned at the start (agent updates) or the mode (OS updates), the counts, who started it and when.
/// <see cref="NeedsPerson"/>: it paused or stopped by itself (a failure, a changed version) and waits for someone, which the system sensor
/// <i>Rollouts</i> reports (935, 435); a person's action ends that. Its state is changed with compare-and-set updates, so the worker and a
/// person's Pause never overwrite each other.
/// </summary>
[Table("rollouts")]
[NotAudited("a rollout's progress; starting, pausing, resuming and stopping it are entries of their own")]
public class RolloutEntity
{
    [Key]
    public Guid Id { get; set; }

    public RolloutKind Kind { get; set; }

    [MaxLength(200)]
    public string Name { get; set; } = "";

    [Column(TypeName = "jsonb")]
    public string Options { get; set; } = "{}";

    [Column(TypeName = "jsonb")]
    public string Servers { get; set; } = "{}";

    public RolloutState State { get; set; }

    public DateTime StateAt { get; set; }

    /// <summary>When it starts (<see cref="RolloutState.Scheduled"/> until then); null: at once.</summary>
    public DateTime? StartAt { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? EndedAt { get; set; }

    /// <summary>Failures count from here (the start, or the last resume) toward <c>Stop after</c>.</summary>
    public DateTime? ResumedAt { get; set; }

    /// <summary>Agent updates: the versions pinned at the start (§8.4.1); a change of PNMT's offer pauses the rollout.</summary>
    [MaxLength(50)]
    public string? WindowsVersion { get; set; }

    [MaxLength(50)]
    public string? LinuxVersion { get; set; }

    /// <summary>OS updates (§8.4.4): every server in the same mode.</summary>
    public OsUpgradeMode? Mode { get; set; }

    public int Total { get; set; }

    public int DoneCount { get; set; }

    public int FailedCount { get; set; }

    public int SkippedCount { get; set; }

    public bool NeedsPerson { get; set; }

    /// <summary>Why it paused or stopped by itself: "after 1 failure: srv-db1 rolled back".</summary>
    [MaxLength(1000)]
    public string? Reason { get; set; }

    public Guid? CreatedById { get; set; }

    [MaxLength(200)]
    public string CreatedByName { get; set; } = "";

    public DateTime CreatedAt { get; set; }

    /// <summary>Ended, as far as starting servers goes.</summary>
    [NotMapped]
    public bool Ended => State is RolloutState.Stopped or RolloutState.Done;
}

/// <summary>
/// A server in a rollout (§8.4.2): its wave and position, its state and since when, the times it was requested, came back, was stable and
/// rebooted, and why it ended so. Agent updates add the from and to version and the request (<see cref="AgentRemoteUpdateEntity"/>); OS
/// updates the runs (the lists first, then the upgrade), the removals the preview showed with their hash, and the packages' count. What the
/// checks compare: the sensor's state before, and on OS updates the services that ran before. <see cref="QuietUntil"/>: no notifications for
/// the server's own sensor from <see cref="StartedAt"/> until then (§8.4.1, <i>Quiet while updating</i>). Goes with its server and its rollout.
/// </summary>
[Table("rollout_targets")]
[NotAudited("a rollout's progress")]
public class RolloutTargetEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid RolloutId { get; set; }

    public Guid SensorId { get; set; }

    /// <summary>"web-01 / Linux", as it was named when the rollout was created.</summary>
    [MaxLength(400)]
    public string Name { get; set; } = "";

    public AgentPlatform Platform { get; set; }

    /// <summary>From 1; the first is the canary's when there is one. Skipped servers are in wave 0.</summary>
    public int Wave { get; set; }

    public int Position { get; set; }

    public RolloutTargetState State { get; set; }

    public DateTime StateAt { get; set; }

    /// <summary>Why it was skipped, refused or failed; while waiting, what it waits for.</summary>
    [MaxLength(1000)]
    public string? Reason { get; set; }

    /// <summary>Counts toward <c>Stop after</c>: refused, rolled back, failed; not a removals change, nor skipped or offline.</summary>
    public bool Failure { get; set; }

    /// <summary>Retried once (§8.4.1, <i>Retry</i>).</summary>
    public bool Retried { get; set; }

    /// <summary>Offline at its turn: it waits (as the <c>Offline servers</c> option says) from then.</summary>
    public DateTime? OfflineSince { get; set; }

    public DateTime? StartedAt { get; set; }

    /// <summary>Back: the agent on its new version, or the run ended.</summary>
    public DateTime? BackAt { get; set; }

    /// <summary>The stable period runs from here: <see cref="BackAt"/>, or the boot after the reboot.</summary>
    public DateTime? StableFrom { get; set; }

    public DateTime? StableAt { get; set; }

    public DateTime? RebootRequestedAt { get; set; }

    /// <summary>The time the server chose for its reboot, and as the server says it ("today 04:00").</summary>
    public DateTime? RebootAt { get; set; }

    [MaxLength(100)]
    public string? RebootText { get; set; }

    public DateTime? RebootedAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public DateTime? QuietUntil { get; set; }

    /// <summary>The newest event's code when its update started: <i>State</i> checks the server isn't worse after it.</summary>
    public int? StateBefore { get; set; }

    [MaxLength(50)]
    public string? FromVersion { get; set; }

    [MaxLength(50)]
    public string? ToVersion { get; set; }

    /// <summary>The agent update's request (<see cref="AgentRemoteUpdateEntity.Id"/>).</summary>
    public Guid? UpdateId { get; set; }

    /// <summary>OS updates: <c>apt-get update</c> first, then the upgrade (<see cref="OsUpdateRunEntity"/>).</summary>
    public Guid? ListsRunId { get; set; }

    public Guid? RunId { get; set; }

    public OsUpdateState? Outcome { get; set; }

    /// <summary>The pending packages at the preview.</summary>
    public int? Packages { get; set; }

    /// <summary>A full upgrade's removals at the preview and their hash, which the run repeats.</summary>
    public List<string> Removals { get; set; } = [];

    [MaxLength(64)]
    public string? RemovalsHash { get; set; }

    /// <summary>The services that ran when its upgrade started (<i>Services</i> check).</summary>
    public List<string> ServicesBefore { get; set; } = [];

    /// <summary>The diagnostics runs of the <i>Diagnostics</i> check.</summary>
    public List<Guid> DiagnosticRuns { get; set; } = [];

    public DateTime? DiagnosticsStartedAt { get; set; }

    /// <summary>The checks after its reboot: the next stable period ends it.</summary>
    public bool Rebooted { get; set; }

    [NotMapped]
    public bool Ended => State is RolloutTargetState.Done or RolloutTargetState.Skipped or RolloutTargetState.Offline or RolloutTargetState.Refused
        or RolloutTargetState.RolledBack or RolloutTargetState.Failed;

    /// <summary>Started and not ended: the worker follows it.</summary>
    [NotMapped]
    public bool Active => State is not RolloutTargetState.Waiting && !Ended;
}

/// <summary>A rollout's log (§8.4.3, <i>Timeline</i>): started; wave 2 started; srv-db1 rolled back: "…"; paused after 1 failure; resumed by ….</summary>
[Table("rollout_log")]
[NotAudited("a rollout's log")]
public class RolloutLogEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid RolloutId { get; set; }

    public DateTime At { get; set; }

    public RolloutLogKind Kind { get; set; }

    [MaxLength(2000)]
    public string Message { get; set; } = "";

    public Guid? SensorId { get; set; }
}

/// <summary>
/// A rollout's options saved under a name, per kind (§8.4.1, <i>Presets</i>): "Night, canary 1, waves of 5". Each kind's <i>Default</i>
/// (<see cref="IsDefault"/>) exists from the migration on and can't be deleted; the agent updates' is what a single server's <i>Update</i>
/// button uses (§8.3). Changed with the kind's right; each change is an audit entry of its own.
/// </summary>
[Table("rollout_presets")]
[NotAudited("changing a preset is an entry of its own (RolloutPresetChanged)")]
public class RolloutPresetEntity
{
    [Key]
    public Guid Id { get; set; }

    public RolloutKind Kind { get; set; }

    [MaxLength(200)]
    public string Name { get; set; } = "";

    [Column(TypeName = "jsonb")]
    public string Options { get; set; } = "{}";

    public bool IsDefault { get; set; }

    public DateTime ChangedAt { get; set; }

    [MaxLength(200)]
    public string? ChangedByName { get; set; }
}
