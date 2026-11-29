using System.Text.Json.Serialization;
using PNMTD.Checklists;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// A checklist's run calendar and its items' history (docs/checklists-plan.md §8.2), on the checklist's Runs tab.

/// <summary>
/// How a run shows in the calendar, the item history and on boards (§8.2): <see cref="Done"/> green; <see cref="Attention"/> amber, late
/// or done with problems; <see cref="Missed"/> red; <see cref="Skipped"/> grey, skipped or cancelled; <see cref="Open"/> outlined,
/// waiting, open or in progress.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistRunTone>))]
public enum ChecklistRunTone { Done, Attention, Missed, Skipped, Open }

/// <summary>
/// One run in the calendar: its occurrence's date (or the day a run when needed started), its state and tone, and who and when for the
/// cell's title. <see cref="Problems"/> counts its items marked as a problem.
/// </summary>
public sealed record ChecklistCalendarCell(Guid RunId, DateOnly Date, string? OccurrenceKey, ChecklistRunState State, ChecklistRunTone Tone, bool Late,
    int Problems, DateTime? DueAt, DateTime? CompletedAt, string? CompletedByName, string? AssigneeName);

/// <summary>
/// A row of the calendar: an assignment's occurrences (<i>Morning</i>, <i>Evening</i>), or with no assignment the runs when needed, which
/// show as dots. A removed assignment's runs count as runs when needed.
/// </summary>
public sealed record ChecklistCalendarRow(Guid? AssignmentId, string Name, bool WhenNeeded, bool Enabled, IReadOnlyList<ChecklistCalendarCell> Cells);

/// <summary><c>GET /checklists/{id}/calendar</c>: the rows from <see cref="From"/> to <see cref="To"/>, both included, in PNMT's time zone.</summary>
public sealed record ChecklistCalendar(Guid ChecklistId, string Name, DateOnly From, DateOnly To, DateOnly Today, IReadOnlyList<ChecklistCalendarRow> Rows);

/// <summary>
/// One run's answer to an item (§8.2): the outcome (none: not filled in), the value as entered and as a number, whether it is out of the
/// range the run's revision had, the comment, who and when. <see cref="Text"/>, <see cref="Min"/> and <see cref="Max"/> are the run's
/// revision's, so a reworded item or a changed range shows as it was asked.
/// </summary>
public sealed record ChecklistItemPoint(Guid RunId, DateTime At, DateOnly? Date, string? Assignment, int Revision, ChecklistRunState State,
    ChecklistRunTone Tone, ChecklistItemOutcome? Outcome, string? Value, decimal? Number, bool OutOfRange, string? Comment, string? ByName, string Text,
    decimal? Min, decimal? Max);

/// <summary>
/// An item's history (§4.2, §8.2), followed by its key across revisions: its text, kind, unit and range now (or in the last revision that
/// had it, <see cref="Removed"/>), and its answers in time order, the oldest first. <see cref="Total"/> counts the runs with the item in the
/// range; at most the newest <see cref="ChecklistInsightLimits.MaxPoints"/> come.
/// </summary>
public sealed record ChecklistItemHistory(string Key, string? Section, string Text, ChecklistItemKind Kind, string? Unit, decimal? Min, decimal? Max,
    bool Removed,
    IReadOnlyList<ChecklistItemPoint> Points, int Total);

/// <summary><c>GET /checklists/{id}/items/history</c>: every item of the current revision in display order, each with its history.</summary>
public sealed record ChecklistItemHistories(Guid ChecklistId, DateOnly From, DateOnly To, IReadOnlyList<ChecklistItemHistory> Items);

/// <summary>The calendar's and the history's limits.</summary>
public static class ChecklistInsightLimits
{
    /// <summary>The longest range a calendar or a history covers.</summary>
    public const int MaxDays = 400;

    /// <summary>The most answers an item's history gives: the newest.</summary>
    public const int MaxPoints = 200;
}
