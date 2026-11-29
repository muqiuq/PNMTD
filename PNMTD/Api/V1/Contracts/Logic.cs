using System.Text.Json.Serialization;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Logic (docs/logic-plan.md §13): logics, their runs, the test, who an action reaches today, the templates, and where objects are used.
// A logic's definition is PNMTD.Logics.LogicDefinition itself, so the web UI's types come from it.

/// <summary>Create or change a logic (§4). <see cref="UpdatedAt"/>: the one the editor loaded, for 409 <c>edit_conflict</c>; null on create.</summary>
public sealed record LogicRequest(string Name, string? Description, bool Enabled, LogicMode Mode, LogicDefinition Definition, DateTime? UpdatedAt = null);

public sealed record LogicEnabledRequest(bool Enabled);

/// <summary>Every logic's id, in the new order (§8.1).</summary>
public sealed record LogicOrderRequest(IReadOnlyList<Guid> Ids);

/// <summary>A logic by name, as chains, runs and <i>Used by</i> name it.</summary>
public sealed record LogicBrief(Guid Id, string Name, bool Enabled);

/// <summary>
/// The name of an object a definition refers to, for the sentence and the editor (§8.1): <see cref="Exists"/> false once deleted.
/// <see cref="Detail"/>: a sensor's host, a board's <i>messages off</i>.
/// </summary>
public sealed record LogicRefName(LogicReferenceKind Kind, Guid Id, string Name, bool Exists, string? Detail);

/// <summary>A logic's last run: its state and when it started.</summary>
public sealed record LogicLastRun(Guid Id, LogicRunState State, DateTime At);

/// <summary>
/// A row of the list (§8.1). The web UI builds the sentence from <see cref="Definition"/> and <see cref="Names"/>. <see cref="Problems"/>:
/// one line each for a missing reference, a throttled logic, a board with messages off.
/// </summary>
public sealed record LogicListItem(
    Guid Id,
    string Name,
    string? Description,
    bool Enabled,
    int Position,
    LogicMode Mode,
    LogicDefinition Definition,
    IReadOnlyList<LogicRefName> Names,
    int OpenNow,
    LogicLastRun? LastRun,
    int Runs24h,
    IReadOnlyList<string> Problems,
    DateTime UpdatedAt,
    string? UpdatedByName);

/// <summary>
/// One logic, for the editor (§8.2): the row's fields, who made it, and its neighbours through <i>pass through</i> (§7.4):
/// <see cref="ReactsTo"/> the logics whose events this one reacts to, <see cref="ReactedBy"/> the logics that react to this one's events.
/// </summary>
public sealed record LogicDetail(
    Guid Id,
    string Name,
    string? Description,
    bool Enabled,
    int Position,
    LogicMode Mode,
    LogicDefinition Definition,
    IReadOnlyList<LogicRefName> Names,
    int OpenNow,
    LogicLastRun? LastRun,
    int Runs24h,
    IReadOnlyList<string> Problems,
    DateTime CreatedAt,
    string? CreatedByName,
    DateTime UpdatedAt,
    string? UpdatedByName,
    IReadOnlyList<LogicBrief> ReactsTo,
    IReadOnlyList<LogicBrief> ReactedBy);

/// <summary>A run (§7.2, §8.4), with its sensor's and host's names and its chain by name.</summary>
public sealed record LogicRunItem(
    Guid Id,
    Guid LogicId,
    string LogicName,
    Guid SensorId,
    string SensorName,
    Guid HostId,
    string HostName,
    Guid? EventId,
    int EventCode,
    string? EventMessage,
    DateTime EventCreated,
    LogicRunState State,
    string? Detail,
    bool Test,
    DateTime StartedAt,
    DateTime? DueAt,
    DateTime? EndedAt,
    int Matches,
    int EscalationStep,
    IReadOnlyList<LogicBrief> Chain,
    IReadOnlyList<LogicStepResult> Steps,
    IReadOnlyList<LogicStepResult> EndSteps);

/// <summary>The runs' filter (§8.4): a logic, a sensor, states, a time span; newest first.</summary>
public sealed class LogicRunQuery : PageQuery
{
    public Guid? LogicId { get; set; }

    public Guid? SensorId { get; set; }

    public IReadOnlyList<LogicRunState>? States { get; set; }

    public DateTime? From { get; set; }

    public DateTime? To { get; set; }

    /// <summary>Test runs too; off by default.</summary>
    public bool Tests { get; set; }
}

/// <summary><i>End now</i> (§8.4): with or without the run's end actions.</summary>
public sealed record LogicRunEndRequest(bool EndActions);

/// <summary>A sample event for the test (§8.3): a sensor, a code, a message.</summary>
public sealed record LogicTestSample(Guid SensorId, int Code, string? Message);

/// <summary>
/// The test (§8.3), of a saved or unsaved definition (<see cref="LogicId"/> for a saved one: its name, and its own open runs and counts),
/// with an event (<see cref="EventId"/>) or a <see cref="Sample"/>. <see cref="Send"/>: for real, with "[Test] " (needs Logic: Edit).
/// </summary>
public sealed record LogicTestRequest(
    string? Name,
    LogicMode Mode,
    LogicDefinition Definition,
    Guid? LogicId,
    Guid? EventId,
    LogicTestSample? Sample,
    bool Send);

/// <summary>One part of the dry run (§8.3): a gate, a part of the trigger, a condition, with whether it held and why.</summary>
public sealed record LogicTestCheck(string Part, bool Ok, string Detail);

/// <summary>
/// The test's answer (§8.3): whether the logic would act on the event, each check, and each action and end action as it would be now.
/// <see cref="RunId"/>: the run a test sent for real made.
/// </summary>
public sealed record LogicTestResult(
    bool Matches,
    IReadOnlyList<LogicTestCheck> Checks,
    IReadOnlyList<LogicStepPreview> Actions,
    IReadOnlyList<LogicStepPreview> EndActions,
    Guid? RunId);

/// <summary>The events the test offers (§8.3): those of the trigger's sensors in the last 7 days, newest first.</summary>
public sealed record LogicTestEventsRequest(LogicScope Scope, int Limit = 50);

public sealed record LogicTestEventItem(Guid EventId, Guid SensorId, string SensorName, string HostName, int Code, string? Message, DateTime Created);

/// <summary>Who an action would reach now (§8.2): the who, and the channel it reaches them on.</summary>
public sealed record LogicWhoRequest(LogicWho Who, LogicActionKind Channel);

/// <summary>A person in a step of the chain: available or not, and why not ("off today", "no Pushover key").</summary>
public sealed record LogicWhoPerson(Guid Id, string Name, bool Available, string? Why);

/// <summary>A step of the chain (§5.1): as what (responsible, fallback, global fallback, deputy, member, stand-in), its people, and whether it is the one reached now.</summary>
public sealed record LogicWhoStep(string As, IReadOnlyList<LogicWhoPerson> People, bool Reached);

/// <summary>
/// Today's chain for a who (§8.2): its steps in order, those after the first only with <i>fallbacks</i> on. <see cref="Now"/> says whom the
/// action reaches now, <see cref="IfNot"/> what happens when they aren't there.
/// </summary>
public sealed record LogicWhoPreview(IReadOnlyList<LogicWhoStep> Steps, string Now, string? IfNot);

/// <summary>A template (§8.1): a use case of §3 to start from, with blanks (empty ids) to fill.</summary>
public sealed record LogicTemplate(string Key, string Name, string Description, LogicMode Mode, LogicDefinition Definition);

/// <summary>An open run, as a chip on a sensor's or host's page (§8.5).</summary>
public sealed record LogicOpenRun(Guid RunId, Guid LogicId, string LogicName, Guid SensorId, DateTime Since);

/// <summary>
/// Who reads the lounge (§4.7), for the editor's warning: the active users (everyone signed in reads it), how many of them lack
/// <i>Monitoring: View</i>, and why the lounge takes no posts now (closed), or null.
/// </summary>
public sealed record LogicLoungeAudience(int Users, int WithoutMonitoringView, string? Closed);

/// <summary>A choice for the editor's pickers (§8.2): its id, name and a hint (a responsibility's responsible, a checklist's or host's state).</summary>
public sealed record LogicPickerItem(Guid Id, string Name, string? Hint);

/// <summary>A board for the editor: whether it can take a message now (on, with messages on).</summary>
public sealed record LogicPickerBoard(Guid Id, string Name, bool Enabled, bool ShowsMessages);

/// <summary>
/// What the editor picks from (§8.2), readable with <i>Logic: View</i>, so an editor without the other areas' rights can still choose
/// people, boards and checklists: the users and groups (as notification rules list them, with their channels), the responsibilities,
/// the boards, the checklists that aren't archived, the hosts, and the board messages' longest duration and PNMT's time zone.
/// </summary>
public sealed record LogicPickers(
    NotificationPeople People,
    IReadOnlyList<LogicPickerItem> Responsibilities,
    IReadOnlyList<LogicPickerBoard> Boards,
    IReadOnlyList<LogicPickerItem> Checklists,
    IReadOnlyList<LogicPickerItem> Hosts,
    int MessageMaxSeconds,
    string TimeZone);

/// <summary>
/// The page's header (§8.1): the logic task and the notification task as <i>System health</i> shows them, and the <i>Logic</i> sensor's last
/// code and message (none before the first logic made it).
/// </summary>
public sealed record LogicStatus(TaskStatus? Task, TaskStatus? NotificationTask, Guid? SensorId, int? SensorCode, string? SensorMessage);

/// <summary>Where an object is used (§8.5): the logics that name it, and their open runs on it (sensors and hosts).</summary>
public sealed record LogicUsedBy(IReadOnlyList<LogicBrief> Logics, IReadOnlyList<LogicOpenRun> Open);
