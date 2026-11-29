using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace PNMTD.Models.Db;

// Logic (docs/logic-plan.md §12): the logics (a when → only if → then each, its definition as JSON), what they refer to, the
// notification task's hand-overs, the runs, and the events a logic wrote with "pass through". The definition's model is
// PNMTD.Logics.LogicDefinition.

/// <summary>A logic (§4): a name, on or off, its place in the list, its mode and its definition.</summary>
[Table("logics")]
[Audited]
public class LogicEntity
{
    [Key]
    public Guid Id { get; set; }

    /// <summary>1–100 characters, one line, as entered.</summary>
    [MaxLength(100)]
    public string Name { get; set; } = "";

    /// <summary>The name compared regardless of case: unique.</summary>
    [MaxLength(100)]
    [AuditIgnore]
    public string NormalizedName { get; set; } = "";

    [MaxLength(1000)]
    public string? Description { get; set; }

    public bool Enabled { get; set; }

    /// <summary>The order the task runs logics in, and the page lists them (§8.1); reordering is audited on its own.</summary>
    [AuditIgnore]
    public int Position { get; set; }

    public LogicMode Mode { get; set; } = LogicMode.WhileItLasts;

    /// <summary><c>PNMTD.Logics.LogicDefinition</c> as JSON (§12), written by <c>LogicDefinitions.Write</c> only.</summary>
    [Column(TypeName = "jsonb")]
    [AuditText]
    public string Definition { get; set; } = "{}";

    [AuditIgnore]
    public DateTime CreatedAt { get; set; }

    [AuditIgnore]
    public Guid? CreatedById { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? CreatedByName { get; set; }

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }

    [AuditIgnore]
    public Guid? UpdatedById { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? UpdatedByName { get; set; }

    /// <summary>When a run of this logic last started (§8.1).</summary>
    [AuditIgnore]
    public DateTime? LastRunAt { get; set; }

    /// <summary>That run's state when it last changed.</summary>
    [AuditIgnore]
    public LogicRunState? LastOutcome { get; set; }
}

/// <summary>A logic's mode (§4.4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogicMode>))]
public enum LogicMode
{
    /// <summary>Per sensor: the first match opens it and runs the actions; the next event that no longer matches closes it and runs the end actions.</summary>
    WhileItLasts = 0,
    /// <summary>Every match runs the actions, with the cooldown.</summary>
    EachTime = 1,
}

/// <summary>An object a logic's definition names (§8.5): rewritten on every save, for <i>Used by</i> and deletion warnings.</summary>
[Table("logic_references")]
[NotAudited("derived from a logic's definition on every save")]
public class LogicReferenceEntity
{
    public Guid LogicId { get; set; }

    public LogicReferenceKind Kind { get; set; }

    public Guid TargetId { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicReferenceKind>))]
public enum LogicReferenceKind { Sensor = 0, Host = 1, Board = 2, User = 3, Group = 4, Responsibility = 5, Checklist = 6 }

/// <summary>
/// The notification task's hand-over of one event (§6): written with the event's last rule row, or once for an event no rule covers;
/// handled by the logic task. No foreign key to <c>events</c>: events are deleted at 2000 per sensor.
/// </summary>
[Table("logic_handoffs")]
[NotAudited("the notification task's hand-over queue to logic")]
public class LogicHandoffEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public Guid EventId { get; set; }

    public Guid SensorId { get; set; }

    public int EventCode { get; set; }

    public DateTime EventCreated { get; set; }

    public DateTime HandedAt { get; set; }

    /// <summary>How many notification rules fired for the event.</summary>
    public short RulesFired { get; set; }

    /// <summary>How many people or addresses they reached (deliveries that went out).</summary>
    public short Reached { get; set; }

    public DateTime? HandledAt { get; set; }

    public LogicHandoffOutcome? Outcome { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicHandoffOutcome>))]
public enum LogicHandoffOutcome { Handled = 0, TooOld = 1 }

/// <summary>
/// A run (§7.2): one match and what came of it. <see cref="Steps"/> and <see cref="EndSteps"/> are lists of
/// <c>PNMTD.Logics.LogicStepResult</c> as JSON; <see cref="Definition"/> is the logic's definition as the run started, so its end actions
/// are the ones it started with (§4.4).
/// </summary>
[Table("logic_runs")]
[NotAudited("logic runs: the log itself")]
public class LogicRunEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid LogicId { get; set; }

    [MaxLength(100)]
    public string LogicName { get; set; } = "";

    public Guid SensorId { get; set; }

    public Guid HostId { get; set; }

    /// <summary>The event; null for a test with a sample event.</summary>
    public Guid? EventId { get; set; }

    public int EventCode { get; set; }

    [MaxLength(500)]
    public string? EventMessage { get; set; }

    public DateTime EventCreated { get; set; }

    public LogicRunState State { get; set; }

    /// <summary>Why, in a line: the condition not met, why nobody was reached, the chain of a loop.</summary>
    [MaxLength(500)]
    public string? Detail { get; set; }

    /// <summary>A test sent for real (§8.3).</summary>
    public bool Test { get; set; }

    public DateTime StartedAt { get; set; }

    /// <summary>When the wait is over, or the next escalation step is due (§4.5).</summary>
    public DateTime? DueAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public Guid? EndedByEventId { get; set; }

    /// <summary>Matches while it was open (§4.4).</summary>
    public int Matches { get; set; }

    /// <summary>The escalation steps told so far (§4.5).</summary>
    public short EscalationStep { get; set; }

    /// <summary>The logics that led to this run, this one last (§7.4).</summary>
    public Guid[] Chain { get; set; } = [];

    [Column(TypeName = "jsonb")]
    public string Steps { get; set; } = "[]";

    [Column(TypeName = "jsonb")]
    public string EndSteps { get; set; } = "[]";

    [Column(TypeName = "jsonb")]
    public string Definition { get; set; } = "{}";
}

/// <summary>A run's state (§7.2).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogicRunState>))]
public enum LogicRunState
{
    /// <summary>Waiting for the wait to be over (§4.5).</summary>
    Waiting = 0,
    /// <summary>While it lasts: open for its sensor.</summary>
    Open = 1,
    /// <summary>Every action ran (each time).</summary>
    Done = 2,
    /// <summary>Closed, with its end actions.</summary>
    Ended = 3,
    EndedBeforeWait = 4,
    /// <summary>An action reached nobody.</summary>
    Nobody = 5,
    Failed = 6,
    /// <summary>A condition didn't hold.</summary>
    NotMet = 7,
    Cooldown = 8,
    /// <summary>The rate guard (§7.4).</summary>
    Throttled = 9,
    TooOld = 10,
    /// <summary>The logic is already in the event's chain (§7.4).</summary>
    Loop = 11,
    /// <summary>The chain is at Logic:MaxChainDepth (§7.4).</summary>
    TooDeep = 12,
}

/// <summary>An event a logic wrote with <i>pass through</i> (§7.4): the chain that led to it, written in the event's transaction.</summary>
[Table("logic_event_origins")]
[NotAudited("the chains of events logics wrote")]
public class LogicEventOriginEntity
{
    [Key]
    public Guid EventId { get; set; }

    public Guid RunId { get; set; }

    public Guid[] Chain { get; set; } = [];

    public DateTime CreatedAt { get; set; }
}
