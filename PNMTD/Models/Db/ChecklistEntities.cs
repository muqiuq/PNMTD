using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace PNMTD.Models.Db;

// Checklists (docs/checklists-plan.md §11): a checklist and its revisions, its links, its assignments (who fills it and when),
// its runs (each fill-out) and each run's items, and the settings. "The day's responsible" is the availability plan's
// (PNMTD.Availability), not a responsibility of the Responsibilities page.

/// <summary>A checklist (§4.1): the template, set up once and filled out often. Its sections and items are in its revisions.</summary>
[Table("checklists")]
[Audited]
public class ChecklistEntity
{
    [Key]
    public Guid Id { get; set; }

    /// <summary>1–100 characters, as entered.</summary>
    [MaxLength(100)]
    public string Name { get; set; } = "";

    /// <summary>The name compared regardless of case: unique.</summary>
    [MaxLength(100)]
    [AuditIgnore]
    public string NormalizedName { get; set; } = "";

    /// <summary>One line.</summary>
    [MaxLength(300)]
    public string? Summary { get; set; }

    /// <summary>Markdown, as a knowledge base page's text.</summary>
    [AuditText]
    public string Description { get; set; } = "";

    /// <summary>The description without its Markdown, for the search.</summary>
    [AuditIgnore]
    public string PlainText { get; set; } = "";

    /// <summary>The person told about a run's problems (§7.1, §7.3); a deleted user's place becomes empty.</summary>
    public Guid? OwnerId { get; set; }

    /// <summary><c>#rrggbb</c>, lower-case, or null.</summary>
    [MaxLength(7)]
    public string? Color { get; set; }

    /// <summary>Archived (§4.3): hidden from Start, its assignments stopped, its runs kept.</summary>
    public DateTime? ArchivedAt { get; set; }

    /// <summary>The revision new runs use (§4.2).</summary>
    [AuditIgnore]
    public Guid? CurrentRevisionId { get; set; }

    /// <summary>The current revision's number, 1 for the first.</summary>
    public int RevisionNumber { get; set; }

    [AuditIgnore]
    public DateTime CreatedAt { get; set; }

    [AuditIgnore]
    public Guid? CreatedBy { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? CreatedByName { get; set; }

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }

    [AuditIgnore]
    public Guid? UpdatedBy { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? UpdatedByName { get; set; }
}

/// <summary>
/// One saved state of a checklist's sections and items (§4.2). Never changed: a run keeps the revision it was started with.
/// <see cref="Content"/> is <c>PNMTD.Checklists.ChecklistContent</c> as JSON: sections (key, title, help) and items (key, section key,
/// text, help, help page, kind Check/Value/Text, required, N/A allowed, unit, min, max, photo None/Optional/Required). Keys stay
/// the same across revisions, so an item's history can be followed.
/// </summary>
[Table("checklist_revisions")]
[NotAudited("a revision is written by ChecklistChanged, which the audit log records with the revision's number")]
public class ChecklistRevisionEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid ChecklistId { get; set; }

    public int Number { get; set; }

    [Column(TypeName = "jsonb")]
    public string Content { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    [MaxLength(200)]
    public string? CreatedByName { get; set; }
}

/// <summary>A checklist's link to exactly one KB page, host, location or responsibility (§4.4); goes with either side.</summary>
[Table("checklist_links")]
[NotAudited("each link and unlink is ChecklistLinked or ChecklistUnlinked, naming the object")]
public class ChecklistLinkEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid ChecklistId { get; set; }

    public Guid? PageId { get; set; }

    public Guid? HostId { get; set; }

    public Guid? LocationId { get; set; }

    public Guid? ResponsibilityId { get; set; }

    public DateTime CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    [MaxLength(200)]
    public string? CreatedByName { get; set; }
}

/// <summary>Who fills an assignment's runs (§6.1).</summary>
public enum ChecklistAssignee
{
    /// <summary>The availability plan's responsible of the day, then its chain (<c>AvailabilityPlan.ChainOn</c>).</summary>
    DayResponsible = 0,
    /// <summary>A responsibility's responsible, then its escalation order; <see cref="ChecklistAssignmentEntity.AssigneeId"/> is the responsibility.</summary>
    Responsibility = 1,
    /// <summary>A user; <see cref="ChecklistAssignmentEntity.AssigneeId"/> is the user.</summary>
    Person = 2,
    /// <summary>Any member of a group who works that day; <see cref="ChecklistAssignmentEntity.AssigneeId"/> is the group.</summary>
    Group = 3,
    /// <summary>Anyone with Checklists: Run.</summary>
    Anyone = 4,
}

/// <summary>The level of an assignment's sensor (§7.2): none, or its codes as warnings (9xx) or failures (4xx).</summary>
public enum ChecklistAlertLevel { Off = 0, Warning = 1, Failure = 2 }

/// <summary>
/// Who fills a checklist and when (§6): the day's responsible at the start of the working day, a person every Monday, or nobody
/// in particular when needed. <see cref="Schedule"/> is <c>PNMTD.Checklists.ChecklistSchedule</c> as JSON: kind (WorkdayStart,
/// WorkdayEnd, AtTime, Weekly, Monthly, WhenNeeded), offset minutes, time, weekdays, day of the month (1–28, -1 for the last, 0
/// for the first working day).
/// </summary>
[Table("checklist_assignments")]
[Audited]
public class ChecklistAssignmentEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid ChecklistId { get; set; }

    /// <summary>*Morning*, *Evening*: 1–60 characters, unique per checklist.</summary>
    [MaxLength(60)]
    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public ChecklistAssignee Assignee { get; set; }

    /// <summary>The responsibility, person or group, by <see cref="Assignee"/>; null for the day's responsible and anyone.</summary>
    public Guid? AssigneeId { get; set; }

    /// <summary>The stand-in when the chain has nobody (§6.1): a user or a group, at most one of them.</summary>
    public Guid? StandInUserId { get; set; }

    public Guid? StandInGroupId { get; set; }

    [Column(TypeName = "jsonb")]
    public string Schedule { get; set; } = "{}";

    /// <summary>Minutes after opening (60 by default); null: the end of the working day.</summary>
    public int? DueAfterMinutes { get; set; }

    /// <summary>The reminder this many minutes before the deadline (15 by default); null: none.</summary>
    public int? RemindBeforeMinutes { get; set; }

    /// <summary>The next one in the chain this many minutes after the deadline (30 by default); null: no escalation.</summary>
    public int? EscalateAfterMinutes { get; set; }

    /// <summary>Also on days the availability plan has closed (§6.2).</summary>
    public bool AlsoOnClosedDays { get; set; }

    /// <summary>The assignment whose last handover note this one's runs show first (§8.3); null: the default rule.</summary>
    public Guid? ContinuesFromId { get; set; }

    public ChecklistAlertLevel AlertLevel { get; set; } = ChecklistAlertLevel.Warning;

    /// <summary>The host of the assignment's sensor (§7.2); null: the host of PNMT's system sensors.</summary>
    public Guid? SensorHostId { get; set; }

    /// <summary>The assignment's sensor (SensorType.CHECKLIST), made and kept by it; null while it has none.</summary>
    [AuditIgnore]
    public Guid? SensorId { get; set; }

    /// <summary>
    /// What the sensor was last told (§7.2): its code and the run it is about, so an acknowledgement stays until the next state.
    /// Migration ChecklistsAssignments.
    /// </summary>
    [MaxLength(80)]
    [AuditIgnore]
    public string? SensorKey { get; set; }

    [AuditIgnore]
    public DateTime CreatedAt { get; set; }

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A run's state (§5.3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistRunState>))]
public enum ChecklistRunState
{
    Waiting = 0,
    Open = 1,
    InProgress = 2,
    Done = 3,
    DoneWithProblems = 4,
    Missed = 5,
    Skipped = 6,
    Cancelled = 7,
}

/// <summary>
/// One fill-out of a checklist (§5): for an occurrence of an assignment, or started when needed (no assignment). The run is the
/// record of who ticked what and when; its items are <see cref="ChecklistRunItemEntity"/>.
/// </summary>
[Table("checklist_runs")]
[NotAudited("a run is its own record of who ticked what and when; completing, reopening, cancelling and deleting it are audit entries")]
public class ChecklistRunEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid ChecklistId { get; set; }

    /// <summary>The revision it was started with (§4.2).</summary>
    public Guid RevisionId { get; set; }

    /// <summary>Null for a run started when needed.</summary>
    public Guid? AssignmentId { get; set; }

    /// <summary>The occurrence's local date (§6.3); with the assignment, unique.</summary>
    public DateOnly? OccurrenceDate { get; set; }

    /// <summary>The occurrence within its date, e.g. <c>2026-12-01</c> or <c>2026-12-01T13:00</c>; unique with the assignment.</summary>
    [MaxLength(40)]
    public string? OccurrenceKey { get; set; }

    public DateTime? OpensAt { get; set; }

    public DateTime? DueAt { get; set; }

    public DateTime? WindowEndsAt { get; set; }

    /// <summary>Who it is for, resolved when it opens and at each reminder (§6.1); fixed once someone started it.</summary>
    public Guid? AssigneeUserId { get; set; }

    [MaxLength(200)]
    public string? AssigneeName { get; set; }

    /// <summary>
    /// A group the run is for (§6.1): an assignment to a group, the global fallback group of the day's responsible, a stand-in group.
    /// Each member who works that day is its assignee. Migration ChecklistsAssignments.
    /// </summary>
    public Guid? AssigneeGroupId { get; set; }

    /// <summary>As what: responsible, fallback, global fallback, deputy, stand-in, member; null for a person or anyone.</summary>
    [MaxLength(40)]
    public string? AssigneeAs { get; set; }

    public ChecklistRunState State { get; set; }

    public DateTime? StartedAt { get; set; }

    public Guid? StartedBy { get; set; }

    [MaxLength(200)]
    public string? StartedByName { get; set; }

    public DateTime? CompletedAt { get; set; }

    public Guid? CompletedBy { get; set; }

    [MaxLength(200)]
    public string? CompletedByName { get; set; }

    /// <summary>Completed after its deadline (§5.2).</summary>
    public bool Late { get; set; }

    /// <summary>For whoever is next (§8.3): at most 2,000 characters.</summary>
    [MaxLength(2000)]
    public string? HandoverNote { get; set; }

    [MaxLength(2000)]
    public string? Note { get; set; }

    /// <summary>Started from a host's or a location's page (§5.1).</summary>
    public Guid? HostId { get; set; }

    public Guid? LocationId { get; set; }

    /// <summary>Why it was skipped or cancelled.</summary>
    [MaxLength(500)]
    public string? Reason { get; set; }

    public DateTime? ReopenedAt { get; set; }

    [MaxLength(200)]
    public string? ReopenedByName { get; set; }

    [MaxLength(500)]
    public string? ReopenReason { get; set; }

    /// <summary>The reminders and escalation steps sent (§7.1), so none is sent twice: 0 none, 1 the reminder, 2 the deadline, 3+ escalations.</summary>
    public int RemindersSent { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>An item's outcome in a run (§5.2).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistItemOutcome>))]
public enum ChecklistItemOutcome { Done = 0, NotApplicable = 1, Problem = 2 }

/// <summary>One item of a run, as filled in (§5.2): its outcome, value and one-line comment, who and when.</summary>
[Table("checklist_run_items")]
[NotAudited("the run records each tick with who and when")]
public class ChecklistRunItemEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    /// <summary>The item's key in the run's revision.</summary>
    [MaxLength(40)]
    public string ItemKey { get; set; } = "";

    /// <summary>Null: not filled in (or cleared again).</summary>
    public ChecklistItemOutcome? Outcome { get; set; }

    /// <summary>A Value item's number or a Text item's answer, as entered.</summary>
    [MaxLength(500)]
    public string? Value { get; set; }

    /// <summary>The one-line comment (decided, §16): at most 200 characters; a problem needs one, and N/A's reason is one.</summary>
    [MaxLength(200)]
    public string? Comment { get; set; }

    /// <summary>The item's photo (§5.4), one of the run's files; null without one. Migration ChecklistsCore.</summary>
    public Guid? PhotoFileId { get; set; }

    public Guid? ByUserId { get; set; }

    [MaxLength(200)]
    public string? ByName { get; set; }

    public DateTime At { get; set; }
}

/// <summary>
/// The checklists' settings (§8.1, §10.3): one row, inserted by the migration. <see cref="Settings"/> is
/// <c>PNMTD.Checklists.ChecklistSettings</c> as JSON: the defaults of new assignments (deadline, reminder, escalation, the sensor's
/// level and host).
/// </summary>
[Table("checklist_settings")]
[Audited]
public class ChecklistSettingsEntity
{
    [Key]
    public int Id { get; set; }

    [Column(TypeName = "jsonb")]
    public string Settings { get; set; } = "{}";

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }
}
