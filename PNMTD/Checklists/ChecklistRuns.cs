using System.Globalization;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// The rules of a run's items and states (docs/checklists-plan.md §5.2, §5.3), without the database: what counts as filled in, as a
/// problem, as blocking completion. The run service, its views, Today and the shift log share them.
/// </summary>
public static class ChecklistRuns
{
    /// <summary>Done or done with problems (§5.3).</summary>
    public static bool IsCompleted(ChecklistRunState state) => state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems;

    /// <summary>
    /// Completing it now is late (§5.2, §16 question 12): after its deadline, or once it was missed (<i>completed late</i>). Either way the
    /// run is done (or done with problems) and its sensor back to <c>CHECKLIST_DONE</c> (§7.2).
    /// </summary>
    public static bool IsLate(ChecklistRunEntity run, DateTime now) => run.State == ChecklistRunState.Missed || (run.DueAt is { } due && now > due);

    /// <summary>Items can be ticked and the run completed: open, in progress, or missed, which can still be completed late (§5.2).</summary>
    public static bool IsFillable(ChecklistRunState state) => state is ChecklistRunState.Open or ChecklistRunState.InProgress or ChecklistRunState.Missed;

    /// <summary>A Value item's number as entered: a point or a comma for the decimals, no thousands separators.</summary>
    public static decimal? Number(string? value) =>
        value is not null && decimal.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>A Value item's value outside its range, either end inclusive (§4.1).</summary>
    public static bool OutOfRange(ChecklistItem item, string? value) =>
        item.Kind == ChecklistItemKind.Value && Number(value) is { } n && ((item.Min is { } min && n < min) || (item.Max is { } max && n > max));

    /// <summary>A required item with no outcome yet blocks completion (§4.1).</summary>
    public static bool BlocksCompletion(ChecklistItem item, ChecklistRunItemEntity? entry) => item.Required && entry?.Outcome is null;

    /// <summary>A problem without its note: a value out of range saved before its note was written.</summary>
    public static bool ProblemWithoutNote(ChecklistRunItemEntity? entry) =>
        entry?.Outcome == ChecklistItemOutcome.Problem && string.IsNullOrWhiteSpace(entry.Comment);

    /// <summary>A required photo missing on an item that was done or found a problem (§5.4); not applicable needs none.</summary>
    public static bool PhotoMissing(ChecklistItem item, ChecklistRunItemEntity? entry) =>
        item.Photo == ChecklistPhoto.Required && entry?.Outcome is ChecklistItemOutcome.Done or ChecklistItemOutcome.Problem && entry.PhotoFileId is null;

    public static ChecklistRunProgress Progress(ChecklistContent content, IReadOnlyDictionary<string, ChecklistRunItemEntity> entries)
    {
        var filled = 0;
        var requiredOpen = 0;
        var problems = 0;
        var withoutNote = 0;
        var photos = 0;
        foreach (var item in content.Items)
        {
            var entry = entries.GetValueOrDefault(item.Key);
            filled += entry?.Outcome is null ? 0 : 1;
            requiredOpen += BlocksCompletion(item, entry) ? 1 : 0;
            problems += entry?.Outcome == ChecklistItemOutcome.Problem ? 1 : 0;
            withoutNote += ProblemWithoutNote(entry) ? 1 : 0;
            photos += PhotoMissing(item, entry) ? 1 : 0;
        }
        return new ChecklistRunProgress(filled, content.Items.Count, requiredOpen, problems, withoutNote, photos);
    }

    /// <summary>The run's day: its occurrence's, or the local day it was made (a run when needed).</summary>
    public static DateOnly DayOf(ChecklistRunEntity run) => run.OccurrenceDate ?? DateOnly.FromDateTime(Clock.ToLocal(Clock.AsUtc(run.CreatedAt)));

    /// <summary>"Morning check, 1 Dec 2026": how the audit log and the files overview name a run.</summary>
    public static string Title(string checklist, ChecklistRunEntity run) => $"{checklist}, {Clock.FormatDay(DayOf(run))}";

    /// <summary>"done", "done with problems", "in progress": a state in a sentence.</summary>
    public static string Words(ChecklistRunState state) => state switch
    {
        ChecklistRunState.InProgress => "in progress",
        ChecklistRunState.DoneWithProblems => "done with problems",
        _ => state.ToString().ToLowerInvariant(),
    };
}
