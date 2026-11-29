using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// The runs by day (docs/checklists-plan.md §8.1, §8.3, §8.4): <i>Today</i> (one's own, everyone's with <i>View</i>, what one may start
/// with <i>Run</i>), the shift log, the handover a run shows first, and the availability plan's day marks and <i>Status</i> column.
/// </summary>
public sealed class ChecklistDays(PnmtdDbContext db, AvailabilityPlan plan)
{
    public const int MaxLogDays = 92;

    // --- Today (§8.1) and the dashboard line (§8.4) --------------------------------------------------------------------------

    /// <summary>Signed in: one's own runs of today; with View every run of today; <paramref name="mine"/>: one's own only.</summary>
    public async Task<ChecklistToday> TodayAsync(ClaimsPrincipal user, bool mine, CancellationToken ct)
    {
        var me = user.UserId();
        var today = Clock.Today;
        var snapshot = await plan.DayAsync(today, ct);
        var (start, end) = Day(today);
        var query = db.ChecklistRuns.AsNoTracking()
            .Where(r => r.OccurrenceDate == today || (r.OccurrenceDate == null && r.CreatedAt >= start && r.CreatedAt < end));
        var view = user.Has(Area.Checklists, Level.View);
        var mineQuery = me is { } id ? ChecklistAccess.Mine(db, query, id) : query.Where(_ => false);
        var runs = await RunsAsync(mine || !view ? mineQuery : query, me, ct);
        var own = runs.Where(r => r.Mine).ToList();
        ChecklistHandover? handover = null;
        if (own.FirstOrDefault(r => r.State is ChecklistRunState.Open or ChecklistRunState.InProgress or ChecklistRunState.Waiting) is { } next)
        {
            var run = await db.ChecklistRuns.AsNoTracking().SingleAsync(r => r.Id == next.Id, ct);
            handover = await HandoverAsync(db, run, ct);
        }
        var canStart = user.Has(Area.Checklists, Level.Run);
        IReadOnlyList<ChecklistStartable>? startable = null;
        if (canStart && !mine)
        {
            startable = await db.Checklists.AsNoTracking().Where(c => c.ArchivedAt == null && c.CurrentRevisionId != null).OrderBy(c => c.Name)
                .Select(c => new ChecklistStartable(c.Id, c.Name, c.Summary, c.Color)).ToListAsync(ct);
        }
        return new ChecklistToday(today, snapshot.Hours(today), snapshot.Closed(today), own, view && !mine ? runs : null, startable, handover, canStart);
    }

    private static (DateTime Start, DateTime End) Day(DateOnly day) =>
        (Clock.ToUtc(day.ToDateTime(TimeOnly.MinValue)), Clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue)));

    /// <summary>The rows of <i>Today</i> and the log: names, progress and problems, in time order.</summary>
    private async Task<List<ChecklistDayRun>> RunsAsync(IQueryable<ChecklistRunEntity> query, Guid? me, CancellationToken ct)
    {
        var runs = await query.OrderBy(r => r.OpensAt ?? r.StartedAt ?? r.CreatedAt).Take(2000).ToListAsync(ct);
        if (runs.Count == 0)
        {
            return [];
        }
        var ids = runs.Select(r => r.Id).ToList();
        var checklistIds = runs.Select(r => r.ChecklistId).Distinct().ToList();
        var checklists = await db.Checklists.AsNoTracking().Where(c => checklistIds.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.Color })
            .ToDictionaryAsync(c => c.Id, ct);
        var assignmentIds = runs.Where(r => r.AssignmentId != null).Select(r => r.AssignmentId!.Value).Distinct().ToList();
        var assignments = await db.ChecklistAssignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var revisionIds = runs.Select(r => r.RevisionId).Distinct().ToList();
        var contents = (await db.ChecklistRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).Select(r => new { r.Id, r.Content }).ToListAsync(ct))
            .ToDictionary(r => r.Id, r => ChecklistContent.Read(r.Content));
        var items = (await db.ChecklistRunItems.AsNoTracking().Where(i => ids.Contains(i.RunId) && i.Outcome != null).ToListAsync(ct)).ToLookup(i => i.RunId);
        var groups = await ChecklistAccess.GroupsAsync(db, me, ct);
        return runs.Select(r =>
        {
            var content = contents.GetValueOrDefault(r.RevisionId) ?? ChecklistContent.Empty;
            var entries = items[r.Id].Where(i => content.Item(i.ItemKey) is not null).ToDictionary(i => i.ItemKey, StringComparer.Ordinal);
            var problems = entries.Values.Where(i => i.Outcome == ChecklistItemOutcome.Problem)
                .Select(i => new ChecklistProblemItem(i.ItemKey, content.Item(i.ItemKey)!.Text, i.Comment, i.Value)).ToList();
            var mine = ChecklistAccess.IsMine(r, me, groups);
            var checklist = checklists.GetValueOrDefault(r.ChecklistId);
            return new ChecklistDayRun(r.Id, r.ChecklistId, checklist?.Name ?? "?", checklist?.Color, r.AssignmentId,
                r.AssignmentId is { } a ? assignments.GetValueOrDefault(a) : null, r.OccurrenceDate ?? DateOnly.FromDateTime(Clock.ToLocal(r.CreatedAt)), r.OpensAt,
                r.DueAt, r.WindowEndsAt, r.State, r.Late, r.AssigneeName, r.AssigneeAs, mine, r.StartedAt, r.StartedByName, r.CompletedAt, r.CompletedByName,
                entries.Count, content.Items.Count, problems, r.HandoverNote, r.Note, r.Reason);
        }).ToList();
    }

    /// <summary>
    /// What needs the reader in Cookie's per-person summary (§8.4): their open runs of today, overdue or due when, and the handover note
    /// waiting for the next of them. At most three lines, each with its run.
    /// </summary>
    public static async Task<IReadOnlyList<(string Text, Guid RunId)>> NeedsYouAsync(PnmtdDbContext db, Guid me, CancellationToken ct)
    {
        var today = Clock.Today;
        var now = Clock.UtcNow;
        var open = await ChecklistAccess.Mine(db, db.ChecklistRuns.AsNoTracking()
                .Where(r => r.OccurrenceDate == today && (r.State == ChecklistRunState.Open || r.State == ChecklistRunState.InProgress)), me)
            .OrderBy(r => r.DueAt).Take(3).ToListAsync(ct);
        if (open.Count == 0)
        {
            return [];
        }
        var ids = open.Select(r => r.ChecklistId).Distinct().ToList();
        var names = await db.Checklists.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        string Time(DateTime utc) => Clock.ToLocal(utc).ToString("HH:mm", CultureInfo.InvariantCulture);
        var lines = open.Select(r => (r.DueAt is { } due && due <= now
            ? $"Your {names.GetValueOrDefault(r.ChecklistId, "checklist")} is overdue since {Time(due)}"
            : $"Your {names.GetValueOrDefault(r.ChecklistId, "checklist")} is due{(r.DueAt is { } d ? $" at {Time(d)}" : " today")}", r.Id)).ToList();
        var handover = await HandoverAsync(db, open[0], ct);
        if (handover?.Note is { Length: > 0 } note)
        {
            var text = note.ReplaceLineEndings(" ");
            lines.Add(($"Handover from {handover.ChecklistName}{(handover.CompletedByName is { } by ? $" ({by})" : "")}: {(text.Length <= 140 ? text : text[..139] + "…")}",
                open[0].Id));
        }
        return lines.Take(3).ToList();
    }

    // --- the handover (§8.3) -------------------------------------------------------------------------------------------------

    /// <summary>The handover a run shows first: View, or the run's assignee (§10.1).</summary>
    public async Task<ChecklistHandover?> HandoverAsync(Guid runId, ClaimsPrincipal user, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        await ChecklistAccess.RequireSeeAsync(db, user, run, ct);
        return await HandoverAsync(db, run, ct);
    }

    /// <summary>
    /// The last completed run of the run's chain before it (§8.3): of the assignment it continues from; for the day's responsible, of any
    /// day's-responsible assignment, so the evening's note comes first in the next working day's morning; otherwise of its own
    /// assignment. Nothing for a run when needed.
    /// </summary>
    public static async Task<ChecklistHandover?> HandoverAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
    {
        if (run.AssignmentId is not { } assignmentId)
        {
            return null;
        }
        var a = await db.ChecklistAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == assignmentId, ct);
        if (a is null)
        {
            return null;
        }
        var before = run.OpensAt ?? run.CreatedAt;
        var completed = db.ChecklistRuns.AsNoTracking().Where(r => r.Id != run.Id && r.CompletedAt != null
            && (r.State == ChecklistRunState.Done || r.State == ChecklistRunState.DoneWithProblems) && r.OpensAt < before);
        IQueryable<ChecklistRunEntity> chain = a.ContinuesFromId is { } from ? completed.Where(r => r.AssignmentId == from)
            : a.Assignee == ChecklistAssignee.DayResponsible
                ? completed.Where(r => db.ChecklistAssignments.Any(x => x.Id == r.AssignmentId && x.Assignee == ChecklistAssignee.DayResponsible))
                : completed.Where(r => r.AssignmentId == assignmentId);
        var previous = await chain.OrderByDescending(r => r.OpensAt).FirstOrDefaultAsync(ct);
        if (previous is null)
        {
            return null;
        }
        var checklist = await db.Checklists.AsNoTracking().Where(c => c.Id == previous.ChecklistId).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? "?";
        var assignment = previous.AssignmentId is { } pa
            ? await db.ChecklistAssignments.AsNoTracking().Where(x => x.Id == pa).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        var problems = await db.ChecklistRunItems.AsNoTracking().CountAsync(i => i.RunId == previous.Id && i.Outcome == ChecklistItemOutcome.Problem, ct);
        return new ChecklistHandover(previous.Id, checklist, assignment, previous.OccurrenceDate, previous.CompletedAt, previous.CompletedByName,
            previous.HandoverNote, problems);
    }

    // --- the shift log (§8.3) ------------------------------------------------------------------------------------------------

    /// <summary>A day per row, newest first, from <paramref name="from"/> to <paramref name="to"/> (by default the last 7 days, at most 92).</summary>
    public async Task<ChecklistLog> LogAsync(DateOnly? from, DateOnly? to, Guid? checklistId, Guid? userId, Guid? me, CancellationToken ct)
    {
        var last = to ?? Clock.Today;
        var first = from ?? last.AddDays(-6);
        if (first > last)
        {
            throw ApiException.Invalid("from", "From before to.");
        }
        if (last.DayNumber - first.DayNumber + 1 > MaxLogDays)
        {
            throw ApiException.Invalid("to", $"At most {MaxLogDays} days.");
        }
        var snapshot = await plan.ReadAsync(first, last, ct);
        var (start, _) = Day(first);
        var (_, end) = Day(last);
        var query = db.ChecklistRuns.AsNoTracking().Where(r => r.State != ChecklistRunState.Waiting)
            .Where(r => (r.OccurrenceDate >= first && r.OccurrenceDate <= last) || (r.OccurrenceDate == null && r.CreatedAt >= start && r.CreatedAt < end));
        if (checklistId is { } c)
        {
            query = query.Where(r => r.ChecklistId == c);
        }
        if (userId is { } u)
        {
            query = query.Where(r => r.AssigneeUserId == u || r.StartedBy == u || r.CompletedBy == u);
        }
        var runs = await RunsAsync(query, me, ct);
        var names = await db.Users.AsNoTracking().Select(x => new { x.Id, x.DisplayName }).ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);
        var days = new List<ChecklistLogDay>();
        for (var day = last; day >= first; day = day.AddDays(-1))
        {
            var responsible = snapshot.ResponsibleOn(day);
            var who = responsible.UserIds.Count == 0 ? null : string.Join(", ", responsible.UserIds.Select(x => names.GetValueOrDefault(x) ?? "?"));
            days.Add(new ChecklistLogDay(day, day.DayOfWeek.ToString(), snapshot.Closed(day), snapshot.HolidayOn(day)?.Name,
                who is null ? null : responsible.As == "responsible" ? who : $"{who} ({responsible.As})", runs.Where(r => r.Date == day).ToList()));
        }
        return new ChecklistLog(first, last, days);
    }

    /// <summary>The log as CSV (§8.3): a run per line, with the day's responsible.</summary>
    public static string LogCsv(ChecklistLog log)
    {
        var csv = new StringBuilder();
        csv.AppendLine("Date,Weekday,Responsible,Checklist,Assignment,For,Opens,Due,Started,Started by,Completed,Completed by,State,Late,Problems,Handover note,Note,Reason");
        string Time(DateTime? utc) => utc is { } t ? Clock.ToLocal(t).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        foreach (var day in log.Days)
        {
            foreach (var r in day.Runs)
            {
                csv.AppendLine(string.Join(",", new[]
                {
                    day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), day.Weekday, day.Responsible, r.ChecklistName, r.AssignmentName, r.AssigneeName,
                    Time(r.OpensAt), Time(r.DueAt), Time(r.StartedAt), r.StartedByName, Time(r.CompletedAt), r.CompletedByName, ChecklistRuns.Words(r.State),
                    r.Late ? "late" : "", string.Join("; ", r.Problems.Select(p => p.Comment is { Length: > 0 } c ? $"{p.Text}: {c}" : p.Text)), r.HandoverNote, r.Note,
                    r.Reason,
                }.Select(Api.V1.AuditLogController.Csv)));
            }
        }
        return csv.ToString();
    }

    // --- the availability plan (§8.3) ----------------------------------------------------------------------------------------

    /// <summary>Whoever sees the plan (Availability: View, or in it) or the checklists (View).</summary>
    public async Task<bool> MaySeePlanAsync(ClaimsPrincipal user, CancellationToken ct) =>
        user.Has(Area.Availability, Level.View) || user.Has(Area.Checklists, Level.View)
        || (user.UserId() is { } id && await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.InPlan && u.IsActive && u.ShortCode != null, ct));

    /// <summary>The day marks (§8.3): the runs of day's-responsible assignments, per day, in time order.</summary>
    public async Task<IReadOnlyList<ChecklistPlanDay>> PlanMarksAsync(DateOnly? from, DateOnly? to, ClaimsPrincipal user, CancellationToken ct)
    {
        var first = from ?? Clock.Today.AddDays(-7);
        var last = to ?? Clock.Today.AddDays(62);
        if (first > last || last.DayNumber - first.DayNumber + 1 > AvailabilityPlan.MaxRange)
        {
            throw ApiException.Invalid("to", $"From before to, at most {AvailabilityPlan.MaxRange} days.");
        }
        if (!await MaySeePlanAsync(user, ct))
        {
            return [];
        }
        var marks = await (from r in db.ChecklistRuns.AsNoTracking()
                join a in db.ChecklistAssignments.AsNoTracking() on r.AssignmentId equals a.Id
                join c in db.Checklists.AsNoTracking() on r.ChecklistId equals c.Id
                where a.Assignee == ChecklistAssignee.DayResponsible && r.OccurrenceDate >= first && r.OccurrenceDate <= last && r.State != ChecklistRunState.Waiting
                      && r.State != ChecklistRunState.Skipped
                orderby r.OpensAt
                select new { r.Id, Date = r.OccurrenceDate!.Value, Checklist = c.Name, Assignment = a.Name, c.Color, r.State, r.Late, r.AssigneeName })
            .ToListAsync(ct);
        return marks.GroupBy(m => m.Date).OrderBy(g => g.Key)
            .Select(g => new ChecklistPlanDay(g.Key, g.Select(m => new ChecklistPlanMark(m.Id, m.Checklist, m.Assignment, m.Color, m.State, m.Late,
                m.State == ChecklistRunState.DoneWithProblems, m.AssigneeName)).ToList())).ToList();
    }

    /// <summary>
    /// The <i>Status</i> column <i>Checklists done</i> (§8.3): per person in the plan, their days as the responsible this year up to today (as
    /// planned, on open days), and their day's-responsible runs done, late, missed and still open.
    /// </summary>
    public async Task<ChecklistPlanStatus> PlanStatusAsync(int? year, ClaimsPrincipal user, CancellationToken ct)
    {
        var today = Clock.Today;
        var y = year ?? today.Year;
        if (y < 2000 || y > today.Year + 1)
        {
            throw ApiException.BadRequest($"A year from 2000 to {today.Year + 1}.");
        }
        if (!await MaySeePlanAsync(user, ct))
        {
            return new ChecklistPlanStatus(y, []);
        }
        var first = new DateOnly(y, 1, 1);
        var last = new DateOnly(y, 12, 31) < today ? new DateOnly(y, 12, 31) : today;
        if (last < first)
        {
            return new ChecklistPlanStatus(y, []);
        }
        var snapshot = await plan.ReadAsync(first, last, ct);
        var runs = await (from r in db.ChecklistRuns.AsNoTracking()
                join a in db.ChecklistAssignments.AsNoTracking() on r.AssignmentId equals a.Id
                where a.Assignee == ChecklistAssignee.DayResponsible && r.OccurrenceDate >= first && r.OccurrenceDate <= last && r.AssigneeUserId != null
                select new { User = r.AssigneeUserId!.Value, r.State, r.Late })
            .ToListAsync(ct);
        var rows = snapshot.People.Select(p =>
        {
            var days = 0;
            for (var day = first; day <= last; day = day.AddDays(1))
            {
                if (!snapshot.Closed(day) && snapshot.Row(day)?.ResponsibleId == p.Id)
                {
                    days++;
                }
            }
            var own = runs.Where(r => r.User == p.Id).ToList();
            var done = own.Count(r => r.State is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems && !r.Late);
            var late = own.Count(r => r.State is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems && r.Late);
            var missed = own.Count(r => r.State == ChecklistRunState.Missed);
            var open = own.Count(r => r.State is ChecklistRunState.Open or ChecklistRunState.InProgress);
            return new ChecklistPlanStatusRow(p.Id, p.DisplayName, p.ShortCode, days, done, late, missed, open);
        }).ToList();
        return new ChecklistPlanStatus(y, rows);
    }
}
