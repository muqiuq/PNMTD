using System.Text.Json.Serialization;
using PNMTD.Checklists;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Checklists and their runs when needed (docs/checklists-plan.md §4, §5, §12). Assignments, the scheduler, Today, the shift log and
// the settings have contracts of their own.

/// <summary>What a checklist links to (§4.4): exactly one page, host, location or responsibility.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistLinkKind>))]
public enum ChecklistLinkKind { Page, Host, Location, Responsibility }

/// <summary>A person a checklist or a run names; <see cref="Active"/> false for a deactivated user.</summary>
public sealed record ChecklistPerson(Guid Id, string Name, bool Active);

/// <summary>A checklist by name, as runs and panels name it.</summary>
public sealed record ChecklistBrief(Guid Id, string Name, string? Color, bool Archived);

/// <summary>A KB page an item names as its help page (§4.4); <see cref="Exists"/> false once it was deleted.</summary>
public sealed record ChecklistPageRef(Guid Id, int? Number, string Title, bool Exists, bool Archived);

/// <summary>The last run of a checklist: its state, and when it was completed or else started.</summary>
public sealed record ChecklistLastRun(Guid Id, ChecklistRunState State, bool Late, DateTime At, string? ByName);

/// <summary>An item as the checklist's revision has it (§4.1).</summary>
public sealed record ChecklistItemView(string Key, string Text, string? Help, ChecklistPageRef? HelpPage, ChecklistItemKind Kind, bool Required,
    bool NotApplicableAllowed, string? Unit, decimal? Min, decimal? Max, ChecklistPhoto Photo);

public sealed record ChecklistSectionView(string Key, string Title, string? Help, IReadOnlyList<ChecklistItemView> Items);

/// <summary>A link (§4.4), named as the object's page names it; <see cref="Detail"/> is a location's path, a host's location or a page's KB number.</summary>
public sealed record ChecklistLinkView(Guid Id, ChecklistLinkKind Kind, Guid TargetId, string Name, string? Detail, int? Number, string? Color, bool Exists,
    bool Archived);

/// <summary>A row of the <i>Checklists</i> tab (§8.1).</summary>
public sealed record ChecklistListItem(Guid Id, string Name, string? Summary, string? Color, ChecklistPerson? Owner, DateTime? ArchivedAt, int RevisionNumber,
    int Sections, int Items, int Assignments, int Links, int Runs, ChecklistLastRun? LastRun, DateTime UpdatedAt, string? UpdatedByName);

/// <summary>
/// A checklist in full (§4.1, §8.2): its fields, the current revision's sections and items, its links. <see cref="RevisionNumber"/> is
/// what a change sends back as <c>revision</c> (409 <c>edit_conflict</c> when someone saved in between).
/// </summary>
public sealed record ChecklistDetail(Guid Id, string Name, string? Summary, string Description, ChecklistPerson? Owner, string? Color, DateTime? ArchivedAt,
    int RevisionNumber, IReadOnlyList<ChecklistSectionView> Sections, IReadOnlyList<ChecklistLinkView> Links, int Runs, int OpenRuns,
    ChecklistLastRun? LastRun, DateTime CreatedAt, string? CreatedByName, DateTime UpdatedAt, string? UpdatedByName);

/// <summary>
/// An item as the editor sends it (§4.1). A null <see cref="Key"/> is a new item; a key is one the checklist had before, so an item
/// keeps its history (§4.2). Unit and range only for Value items.
/// </summary>
public sealed record ChecklistItemRequest(string? Key, string? Text, string? Help, Guid? HelpPageId, ChecklistItemKind? Kind, bool? Required,
    bool? NotApplicableAllowed, string? Unit, decimal? Min, decimal? Max, ChecklistPhoto? Photo);

/// <summary>A section as the editor sends it, with its items in order; a null <see cref="Key"/> is a new section.</summary>
public sealed record ChecklistSectionRequest(string? Key, string? Title, string? Help, IReadOnlyList<ChecklistItemRequest>? Items);

/// <summary>
/// The whole checklist, to create or change (§4.1, §4.3): 1–30 sections, at most 200 items. <see cref="Revision"/>, on a change, is the
/// revision the edit started from: 409 <c>edit_conflict</c> when it isn't the current one, none checked when null. 422
/// <c>looks_like_credential</c> for a description that looks like it holds a password, unless acknowledged.
/// </summary>
public sealed record ChecklistRequest(string? Name, string? Summary, string? Description, Guid? OwnerId, string? Color,
    IReadOnlyList<ChecklistSectionRequest>? Sections, int? Revision = null, bool AcknowledgeCredentials = false);

/// <summary>A copy's name; by default the checklist's with "(copy)".</summary>
public sealed record ChecklistDuplicateRequest(string? Name);

/// <summary>A page whose task lists become the checklist (§4.3); the name is the page's title by default.</summary>
public sealed record ChecklistImportRequest(Guid? PageId, string? Name);

public sealed record ChecklistArchiveRequest(bool Archived = true);

public sealed record ChecklistLinkTarget(ChecklistLinkKind? Kind, Guid? Id);

/// <summary>Every link at once (§4.4): at most 50, each once.</summary>
public sealed record ChecklistLinksRequest(IReadOnlyList<ChecklistLinkTarget>? Links);

/// <summary>A checklist in a panel (§4.4): linked to the object, or naming the page as an item's help page.</summary>
public sealed record ChecklistLinkedItem(Guid Id, string Name, string? Summary, string? Color, bool Linked, bool HelpPage, ChecklistLastRun? LastRun);

/// <summary>A page's, host's, location's or responsibility's checklists, and what the reader may do with them there.</summary>
public sealed record ChecklistLinked(IReadOnlyList<ChecklistLinkedItem> Items, bool CanStart, bool CanImport,
    IReadOnlyList<ChecklistLinkedAssignment> Assignments);

/// <summary>An assignment that goes to a responsibility (§4.4, §6.1), for its page: the checklist, the assignment and its schedule in words.</summary>
public sealed record ChecklistLinkedAssignment(Guid Id, Guid ChecklistId, string ChecklistName, string? Color, string Name, string ScheduleText, bool Enabled);

[JsonConverter(typeof(JsonStringEnumConverter<ChecklistChangeKind>))]
public enum ChecklistChangeKind
{
    SectionAdded, SectionRemoved, SectionRenamed, SectionMoved, SectionHelpChanged, ItemAdded, ItemRemoved, ItemReworded, ItemMoved, ItemChanged,
}

/// <summary>One thing a revision changed (§4.2): "Added Tape label to Backups", "Moved UPS on battery to Server room".</summary>
public sealed record ChecklistRevisionChange(ChecklistChangeKind Kind, string Text);

/// <summary>A revision (§4.2) and what it changed from the one before; the first lists nothing.</summary>
public sealed record ChecklistRevisionItem(int Number, DateTime CreatedAt, string? CreatedByName, int Sections, int Items, int Runs, bool Current,
    IReadOnlyList<ChecklistRevisionChange> Changes);

/// <summary>A responsibility a checklist can link (§4.4).</summary>
public sealed record ChecklistResponsibilityOption(Guid Id, string Name, string? Color);

// --- runs (§5) -----------------------------------------------------------------------------------------------------------------

/// <summary>Started when needed (§5.1), from a host's or a location's page.</summary>
public sealed record ChecklistRunStartRequest(Guid? HostId, Guid? LocationId);

/// <summary>
/// One item of a run, the whole of it (§5.2): the outcome, a Value item's number or a Text item's answer, and the one-line comment.
/// A Value or Text item without an outcome is done once it has a value; a value out of the range is a problem. Not applicable needs
/// the item to allow it and a reason (the comment); a problem needs a comment, but for a value out of range, whose note completing asks
/// for. All three null clears the item.
/// </summary>
public sealed record ChecklistRunItemRequest(ChecklistItemOutcome? Outcome, string? Value, string? Comment);

/// <summary>Completing (§5.2): the handover note for whoever is next and a note, each at most 2,000 characters.</summary>
public sealed record ChecklistRunCompleteRequest(string? HandoverNote, string? Note);

/// <summary>Why a run is cancelled or reopened: 1–500 characters.</summary>
public sealed record ChecklistRunReasonRequest(string? Reason);

public sealed record ChecklistNamed(Guid Id, string Name);

/// <summary>How an item was filled in: by whom and when, its photo; <see cref="OutOfRange"/> for a value outside the item's range.</summary>
public sealed record ChecklistRunEntry(ChecklistItemOutcome? Outcome, string? Value, string? Comment, bool OutOfRange, Guid? ByUserId, string? ByName,
    DateTime At, FileItem? Photo);

/// <summary>A Value item's value in the checklist's last completed run before this one (§5.2).</summary>
public sealed record ChecklistLastValue(string Value, DateTime At, Guid RunId);

public sealed record ChecklistRunItemView(string Key, string Text, string? Help, ChecklistPageRef? HelpPage, ChecklistItemKind Kind, bool Required,
    bool NotApplicableAllowed, string? Unit, decimal? Min, decimal? Max, ChecklistPhoto Photo, ChecklistRunEntry? Entry, ChecklistLastValue? LastValue);

public sealed record ChecklistRunSectionView(string Key, string Title, string? Help, IReadOnlyList<ChecklistRunItemView> Items);

/// <summary>
/// How far a run is (§5.2): items filled in of all, the required ones still open (they block completing), the problems, those without a
/// note, and the required photos missing.
/// </summary>
public sealed record ChecklistRunProgress(int Filled, int Total, int RequiredOpen, int Problems, int ProblemsWithoutNote, int PhotosMissing);

/// <summary>A photo or file of the run (§5.4), served only through it; <see cref="ItemKey"/> for an item's photo.</summary>
public sealed record ChecklistRunFile(FileItem File, string? ItemKey, DateTime AddedAt, string? AddedByName);

/// <summary>What the reader may do with the run: fill and complete it (Run, or its assignee), cancel, reopen and delete it.</summary>
public sealed record ChecklistRunMay(bool Fill, bool Cancel, bool Reopen, bool Delete);

/// <summary>
/// A run in full (§5.2, §5.3): the checklist's revision it was started with, its items as filled in, the times and people. Readable with
/// Checklists: View or by its assignee (§10.1).
/// </summary>
public sealed record ChecklistRunDetail(Guid Id, ChecklistBrief Checklist, int RevisionNumber, int CurrentRevisionNumber, ChecklistNamed? Assignment,
    DateOnly Day, DateOnly? OccurrenceDate, string? OccurrenceKey, DateTime? OpensAt, DateTime? DueAt, DateTime? WindowEndsAt, Guid? AssigneeUserId,
    string? AssigneeName, string? AssigneeAs, ChecklistRunState State, DateTime? StartedAt, string? StartedByName, DateTime? CompletedAt,
    string? CompletedByName, bool Late, string? HandoverNote, string? Note, ChecklistNamed? Host, ChecklistNamed? Location, string? Reason,
    DateTime? ReopenedAt, string? ReopenedByName, string? ReopenReason, IReadOnlyList<ChecklistRunSectionView> Sections, IReadOnlyList<ChecklistRunFile> Files,
    ChecklistRunProgress Progress, IReadOnlyList<string> People, ChecklistRunMay May, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>
/// The <i>Runs</i> tab's filters (§8.1): checklist, assignment, person (assigned, started, completed or ticked), states, days (local,
/// the occurrence's or the day it was started), and runs with problems. Sort: <c>-day</c> (the default), <c>day</c>, <c>checklist</c>,
/// <c>state</c>, <c>completed</c>, <c>duration</c>.
/// </summary>
public sealed class ChecklistRunsQuery : PageQuery
{
    public Guid? Checklist { get; set; }

    public Guid? Assignment { get; set; }

    public Guid? Person { get; set; }

    public List<ChecklistRunState>? State { get; set; }

    public DateOnly? From { get; set; }

    public DateOnly? To { get; set; }

    public bool Problems { get; set; }
}

/// <summary>A row of the <i>Runs</i> tab (§8.1); <see cref="Day"/> is the occurrence's, or the local day it was made.</summary>
public sealed record ChecklistRunRow(Guid Id, ChecklistBrief Checklist, ChecklistNamed? Assignment, DateOnly Day, string? OccurrenceKey, DateTime? DueAt,
    string? AssigneeName, DateTime? StartedAt, string? StartedByName, DateTime? CompletedAt, string? CompletedByName, int? DurationSeconds,
    ChecklistRunState State, bool Late, int Filled, int Total, int Problems, string? HostName, string? LocationName, DateTime CreatedAt);
