using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// A checklist's run calendar and its items' history (docs/checklists-plan.md §8.2), read from the runs as they are: a row per assignment
/// with a cell per occurrence, coloured by the run's state, and each item's answers over the runs, followed by its key across revisions.
/// Dates are PNMT's local ones: an occurrence's date, or the day a run when needed started.
/// </summary>
public sealed class ChecklistInsights(PnmtdDbContext db)
{
    /// <summary>A run's colour (§8.2): done green; late or with problems amber; missed red; skipped or cancelled grey; the rest outlined.</summary>
    public static ChecklistRunTone ToneOf(ChecklistRunState state, bool late) => state switch
    {
        ChecklistRunState.Done => late ? ChecklistRunTone.Attention : ChecklistRunTone.Done,
        ChecklistRunState.DoneWithProblems => ChecklistRunTone.Attention,
        ChecklistRunState.Missed => ChecklistRunTone.Missed,
        ChecklistRunState.Skipped or ChecklistRunState.Cancelled => ChecklistRunTone.Skipped,
        _ => ChecklistRunTone.Open,
    };

    /// <summary>The runs an item's history shows: those that opened and weren't skipped or cancelled.</summary>
    private static readonly ChecklistRunState[] Answered =
        [ChecklistRunState.Open, ChecklistRunState.InProgress, ChecklistRunState.Done, ChecklistRunState.DoneWithProblems, ChecklistRunState.Missed];

    /// <summary>
    /// The range asked for; without <c>to</c> to the end of this month, without <c>from</c> from the start of the month two before <c>to</c>'s
    /// (three months). 400 when it is backwards or longer than the limit.
    /// </summary>
    public static (DateOnly From, DateOnly To) Range(DateOnly? from, DateOnly? to)
    {
        var today = Clock.Today;
        var last = to ?? new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1);
        var first = from ?? new DateOnly(last.Year, last.Month, 1).AddMonths(-2);
        new ApiValidator()
            .Check(first <= last, "from", "From before to.")
            .Check(last.DayNumber - first.DayNumber < ChecklistInsightLimits.MaxDays, "to", $"At most {ChecklistInsightLimits.MaxDays} days.")
            .ThrowIfInvalid();
        return (first, last);
    }

    private sealed record RunRow(Guid Id, Guid RevisionId, Guid? AssignmentId, DateOnly? OccurrenceDate, string? OccurrenceKey, DateTime? OpensAt,
        DateTime? DueAt, ChecklistRunState State, bool Late, DateTime? StartedAt, DateTime? CompletedAt, string? CompletedByName, string? AssigneeName,
        DateTime CreatedAt)
    {
        /// <summary>The occurrence's date, or the local day a run when needed started.</summary>
        public DateOnly Date => OccurrenceDate ?? DateOnly.FromDateTime(Clock.ToLocal(StartedAt ?? CreatedAt));

        /// <summary>When it was answered, for the history's order: completed, started, opened, made.</summary>
        public DateTime At => CompletedAt ?? StartedAt ?? OpensAt ?? CreatedAt;
    }

    /// <summary>The checklist's runs within the range: by their occurrence's date, or the day they started.</summary>
    private async Task<List<RunRow>> RunsAsync(Guid checklist, DateOnly from, DateOnly to, ChecklistRunState[]? states, CancellationToken ct)
    {
        var start = Clock.ToUtc(from.ToDateTime(TimeOnly.MinValue));
        var end = Clock.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var query = db.ChecklistRuns.AsNoTracking().Where(r => r.ChecklistId == checklist
            && ((r.OccurrenceDate != null && r.OccurrenceDate >= from && r.OccurrenceDate <= to)
                || (r.OccurrenceDate == null && (r.StartedAt ?? r.CreatedAt) >= start && (r.StartedAt ?? r.CreatedAt) < end)));
        if (states is not null)
        {
            query = query.Where(r => states.Contains(r.State));
        }
        return await query
            .Select(r => new RunRow(r.Id, r.RevisionId, r.AssignmentId, r.OccurrenceDate, r.OccurrenceKey, r.OpensAt, r.DueAt, r.State, r.Late, r.StartedAt,
                r.CompletedAt, r.CompletedByName, r.AssigneeName, r.CreatedAt))
            .ToListAsync(ct);
    }

    private async Task<ChecklistEntity> ChecklistAsync(Guid id, CancellationToken ct) =>
        await db.Checklists.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw ApiException.NotFound("Checklist");

    // --- the calendar ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The calendar (§8.2): a row per assignment, <i>Morning</i> before <i>Evening</i> by the time their runs open, then the runs when needed;
    /// a disabled assignment only with runs in the range.
    /// </summary>
    public async Task<ChecklistCalendar> CalendarAsync(Guid id, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var checklist = await ChecklistAsync(id, ct);
        var (first, last) = Range(from, to);
        var runs = await RunsAsync(id, first, last, null, ct);
        var assignments = await db.ChecklistAssignments.AsNoTracking().Where(a => a.ChecklistId == id)
            .Select(a => new { a.Id, a.Name, a.Enabled, a.CreatedAt }).ToListAsync(ct);
        var problems = await ProblemsAsync(runs.Select(r => r.Id).ToList(), ct);
        ChecklistCalendarCell Cell(RunRow r) => new(r.Id, r.Date, r.OccurrenceKey, r.State, ToneOf(r.State, r.Late), r.Late, problems.GetValueOrDefault(r.Id),
            r.DueAt, r.CompletedAt, r.CompletedByName, r.AssigneeName);
        IReadOnlyList<ChecklistCalendarCell> Cells(IEnumerable<RunRow> rows) =>
            [.. rows.OrderBy(r => r.Date).ThenBy(r => r.OpensAt ?? r.StartedAt ?? r.CreatedAt).Select(Cell)];
        var byAssignment = runs.Where(r => r.AssignmentId is not null).ToLookup(r => r.AssignmentId!.Value);
        var known = assignments.Select(a => a.Id).ToHashSet();
        // The local time its runs open, the earliest: the morning's row comes first.
        TimeSpan? Opens(Guid assignment) => byAssignment[assignment].Select(r => r.OpensAt ?? r.DueAt).OfType<DateTime>()
            .Select(at => (TimeSpan?)Clock.ToLocal(at).TimeOfDay).Min();
        var rows = assignments
            .Where(a => a.Enabled || byAssignment[a.Id].Any())
            .OrderBy(a => Opens(a.Id) is null).ThenBy(a => Opens(a.Id)).ThenBy(a => a.CreatedAt).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a => new ChecklistCalendarRow(a.Id, a.Name, false, a.Enabled, Cells(byAssignment[a.Id])))
            .ToList();
        var whenNeeded = runs.Where(r => r.AssignmentId is not { } a || !known.Contains(a)).ToList();
        if (whenNeeded.Count > 0)
        {
            rows.Add(new ChecklistCalendarRow(null, "When needed", true, true, Cells(whenNeeded)));
        }
        return new ChecklistCalendar(id, checklist.Name, first, last, Clock.Today, rows);
    }

    private async Task<Dictionary<Guid, int>> ProblemsAsync(List<Guid> runs, CancellationToken ct) =>
        runs.Count == 0 ? [] : await db.ChecklistRunItems.AsNoTracking()
            .Where(i => runs.Contains(i.RunId) && i.Outcome == ChecklistItemOutcome.Problem)
            .GroupBy(i => i.RunId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    // --- each item's history -----------------------------------------------------------------------------------------------------

    private sealed record Revision(Guid Id, int Number, ChecklistContent Content);

    private async Task<List<Revision>> RevisionsAsync(Guid checklist, CancellationToken ct) =>
        [.. (await db.ChecklistRevisions.AsNoTracking().Where(r => r.ChecklistId == checklist).Select(r => new { r.Id, r.Number, r.Content }).ToListAsync(ct))
            .Select(r => new Revision(r.Id, r.Number, ChecklistContent.Read(r.Content))).OrderBy(r => r.Number)];

    /// <summary>One item's history, by its key: 404 for a key no revision of the checklist has.</summary>
    public async Task<ChecklistItemHistory> ItemAsync(Guid id, string key, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var checklist = await ChecklistAsync(id, ct);
        var (first, last) = Range(from, to);
        var revisions = await RevisionsAsync(id, ct);
        if (!revisions.Any(r => r.Content.Item(key) is not null))
        {
            throw ApiException.NotFound("Item");
        }
        return (await HistoriesAsync(checklist, revisions, [key], first, last, ct))[0];
    }

    /// <summary>Every item of the current revision, in its order, with its history.</summary>
    public async Task<ChecklistItemHistories> ItemsAsync(Guid id, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var checklist = await ChecklistAsync(id, ct);
        var (first, last) = Range(from, to);
        var revisions = await RevisionsAsync(id, ct);
        var current = revisions.FirstOrDefault(r => r.Id == checklist.CurrentRevisionId) ?? revisions.LastOrDefault();
        var keys = current?.Content.Items.Select(i => i.Key).ToList() ?? [];
        return new ChecklistItemHistories(id, first, last, keys.Count == 0 ? [] : await HistoriesAsync(checklist, revisions, keys, first, last, ct));
    }

    private async Task<IReadOnlyList<ChecklistItemHistory>> HistoriesAsync(ChecklistEntity checklist, List<Revision> revisions, IReadOnlyList<string> keys,
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        var byId = revisions.ToDictionary(r => r.Id);
        var current = revisions.FirstOrDefault(r => r.Id == checklist.CurrentRevisionId) ?? revisions.LastOrDefault();
        var runs = (await RunsAsync(checklist.Id, from, to, Answered, ct)).Where(r => byId.ContainsKey(r.RevisionId)).OrderBy(r => r.At).ThenBy(r => r.Id).ToList();
        var runIds = runs.Select(r => r.Id).ToList();
        var answers = runIds.Count == 0 ? []
            : (await db.ChecklistRunItems.AsNoTracking().Where(i => runIds.Contains(i.RunId) && keys.Contains(i.ItemKey))
                .Select(i => new { i.RunId, i.ItemKey, i.Outcome, i.Value, i.Comment, i.ByName }).ToListAsync(ct))
            .ToDictionary(i => (i.RunId, i.ItemKey));
        var assignmentIds = runs.Where(r => r.AssignmentId is not null).Select(r => r.AssignmentId!.Value).Distinct().ToList();
        var assignments = assignmentIds.Count == 0 ? []
            : await db.ChecklistAssignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var result = new List<ChecklistItemHistory>();
        foreach (var key in keys)
        {
            // Now, or as the last revision that had it left it.
            var now = current?.Content.Item(key) is { } here ? (Item: here, Content: current.Content, Removed: false)
                : revisions.LastOrDefault(r => r.Content.Item(key) is not null) is { } had ? (Item: had.Content.Item(key)!, Content: had.Content, Removed: true)
                : default;
            if (now.Item is null)
            {
                continue;
            }
            var points = new List<ChecklistItemPoint>();
            foreach (var run in runs)
            {
                var revision = byId[run.RevisionId];
                if (revision.Content.Item(key) is not { } asked)
                {
                    continue;
                }
                answers.TryGetValue((run.Id, key), out var answer);
                var value = asked.Kind == ChecklistItemKind.Value;
                points.Add(new ChecklistItemPoint(run.Id, run.At, run.Date, run.AssignmentId is { } a ? assignments.GetValueOrDefault(a) : null, revision.Number,
                    run.State, ToneOf(run.State, run.Late), answer?.Outcome, answer?.Value, value ? ChecklistRuns.Number(answer?.Value) : null,
                    ChecklistRuns.OutOfRange(asked, answer?.Value), answer?.Comment, answer?.ByName, asked.Text, value ? asked.Min : null, value ? asked.Max : null));
            }
            var shown = points.Skip(Math.Max(0, points.Count - ChecklistInsightLimits.MaxPoints)).ToList();
            var item = now.Item;
            var isValue = item.Kind == ChecklistItemKind.Value;
            result.Add(new ChecklistItemHistory(key, now.Content.Sections.FirstOrDefault(x => x.Key == item.SectionKey)?.Title, item.Text, item.Kind,
                isValue ? item.Unit : null, isValue ? item.Min : null, isValue ? item.Max : null, now.Removed, shown, points.Count));
        }
        return result;
    }
}
