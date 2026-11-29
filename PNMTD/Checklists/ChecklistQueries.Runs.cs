using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Checklists;

/// <summary>
/// The <i>Runs</i> tab (docs/checklists-plan.md §8.1) and a checklist's runs (§8.2): every run, filtered by checklist, assignment,
/// person, state and days, from the run's own columns, sorted and paged in the database; and the same rows as CSV.
/// </summary>
public sealed partial class ChecklistQueries
{
    /// <summary>The CSV export's most rows.</summary>
    public const int MaxExport = 10_000;

    public async Task<Paged<ChecklistRunRow>> RunsAsync(ChecklistRunsQuery query, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(query);
        var runs = Sorted(Filtered(query), query.Sort);
        var total = await runs.CountAsync(ct);
        var rows = await RowsAsync(runs.Skip((page - 1) * size).Take(size), ct);
        return new Paged<ChecklistRunRow>(rows, page, size, total);
    }

    /// <summary>The rows as CSV (§8.1), at most <see cref="MaxExport"/>, local times.</summary>
    public async Task<string> RunsCsvAsync(ChecklistRunsQuery query, CancellationToken ct)
    {
        var rows = await RowsAsync(Sorted(Filtered(query), query.Sort).Take(MaxExport), ct);
        string Local(DateTime? at) => at is { } t ? Clock.ToLocal(Clock.AsUtc(t)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        var csv = new StringBuilder("Day,Checklist,Assignment,Occurrence,For,Due,Started,Started by,Completed,Completed by,Minutes,State,Late,Filled,Items,Problems,Host,Location\r\n");
        foreach (var r in rows)
        {
            csv.Append(string.Join(",", new[]
            {
                r.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.Checklist.Name, r.Assignment?.Name, r.OccurrenceKey, r.AssigneeName, Local(r.DueAt),
                Local(r.StartedAt), r.StartedByName, Local(r.CompletedAt), r.CompletedByName,
                r.DurationSeconds is { } s ? Math.Round(s / 60.0, 1).ToString(CultureInfo.InvariantCulture) : "", ChecklistRuns.Words(r.State),
                r.Late ? "late" : "", r.Filled.ToString(CultureInfo.InvariantCulture), r.Total.ToString(CultureInfo.InvariantCulture),
                r.Problems.ToString(CultureInfo.InvariantCulture), r.HostName, r.LocationName,
            }.Select(Api.V1.AuditLogController.Csv)));
            csv.Append("\r\n");
        }
        return csv.ToString();
    }

    private IQueryable<ChecklistRunEntity> Filtered(ChecklistRunsQuery query)
    {
        var runs = db.ChecklistRuns.AsNoTracking();
        if (query.Checklist is { } checklist)
        {
            runs = runs.Where(r => r.ChecklistId == checklist);
        }
        if (query.Assignment is { } assignment)
        {
            runs = runs.Where(r => r.AssignmentId == assignment);
        }
        if (query.Person is { } person)
        {
            runs = runs.Where(r => r.AssigneeUserId == person || r.StartedBy == person || r.CompletedBy == person
                || db.ChecklistRunItems.Any(i => i.RunId == r.Id && i.ByUserId == person));
        }
        // Waiting runs are tomorrow's, made ahead (§6.3): only when asked for.
        if (query.State is { Count: > 0 } states)
        {
            runs = runs.Where(r => states.Contains(r.State));
        }
        else
        {
            runs = runs.Where(r => r.State != ChecklistRunState.Waiting);
        }
        if (query.From is { } from)
        {
            var at = Clock.ToUtc(from.ToDateTime(TimeOnly.MinValue));
            runs = runs.Where(r => r.OccurrenceDate != null ? r.OccurrenceDate >= from : r.CreatedAt >= at);
        }
        if (query.To is { } to)
        {
            var at = Clock.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
            runs = runs.Where(r => r.OccurrenceDate != null ? r.OccurrenceDate <= to : r.CreatedAt < at);
        }
        if (query.Problems)
        {
            runs = runs.Where(r => db.ChecklistRunItems.Any(i => i.RunId == r.Id && i.Outcome == ChecklistItemOutcome.Problem));
        }
        if (Text.Pattern(query.Search) is { } pattern)
        {
            runs = runs.Where(r => db.Checklists.Any(c => c.Id == r.ChecklistId && EF.Functions.ILike(c.Name, pattern, @"\"))
                || (r.AssigneeName != null && EF.Functions.ILike(r.AssigneeName, pattern, @"\"))
                || (r.HandoverNote != null && EF.Functions.ILike(r.HandoverNote, pattern, @"\")));
        }
        return runs;
    }

    private IQueryable<ChecklistRunEntity> Sorted(IQueryable<ChecklistRunEntity> runs, string? sort)
    {
        var (field, descending) = Paging.Sort(sort, "-day", "day", "checklist", "state", "completed", "duration");
        IOrderedQueryable<ChecklistRunEntity> ordered = (field, descending) switch
        {
            ("checklist", false) => runs.OrderBy(r => db.Checklists.Where(c => c.Id == r.ChecklistId).Select(c => c.NormalizedName).FirstOrDefault())
                .ThenByDescending(r => r.OpensAt ?? r.CreatedAt),
            ("checklist", true) => runs.OrderByDescending(r => db.Checklists.Where(c => c.Id == r.ChecklistId).Select(c => c.NormalizedName).FirstOrDefault())
                .ThenByDescending(r => r.OpensAt ?? r.CreatedAt),
            ("state", false) => runs.OrderBy(r => r.State).ThenByDescending(r => r.OpensAt ?? r.CreatedAt),
            ("state", true) => runs.OrderByDescending(r => r.State).ThenByDescending(r => r.OpensAt ?? r.CreatedAt),
            ("completed", false) => runs.OrderBy(r => r.CompletedAt == null).ThenBy(r => r.CompletedAt),
            ("completed", true) => runs.OrderBy(r => r.CompletedAt == null).ThenByDescending(r => r.CompletedAt),
            ("duration", false) => runs.OrderBy(r => r.CompletedAt == null || r.StartedAt == null).ThenBy(r => r.CompletedAt - r.StartedAt),
            ("duration", true) => runs.OrderBy(r => r.CompletedAt == null || r.StartedAt == null).ThenByDescending(r => r.CompletedAt - r.StartedAt),
            (_, false) => runs.OrderBy(r => r.OccurrenceDate ?? DateOnly.MinValue).ThenBy(r => r.OpensAt ?? r.CreatedAt),
            _ => runs.OrderByDescending(r => r.OpensAt ?? r.CreatedAt),
        };
        return ordered.ThenBy(r => r.Id);
    }

    private async Task<IReadOnlyList<ChecklistRunRow>> RowsAsync(IQueryable<ChecklistRunEntity> runs, CancellationToken ct)
    {
        // The page's ids in the query's order first: a join over a paged subquery needn't keep it.
        var ids = await runs.Select(r => r.Id).ToListAsync(ct);
        var order = ids.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        var rows = await (from r in db.ChecklistRuns.AsNoTracking()
                          where ids.Contains(r.Id)
                          join c in db.Checklists on r.ChecklistId equals c.Id
                          select new
                          {
                              Run = r, c.Name, c.Color, Archived = c.ArchivedAt != null,
                              Assignment = db.ChecklistAssignments.Where(a => a.Id == r.AssignmentId).Select(a => a.Name).FirstOrDefault(),
                              Host = db.Hosts.Where(h => h.Id == r.HostId).Select(h => h.Name).FirstOrDefault(),
                              Filled = db.ChecklistRunItems.Count(i => i.RunId == r.Id && i.Outcome != null),
                              Problems = db.ChecklistRunItems.Count(i => i.RunId == r.Id && i.Outcome == ChecklistItemOutcome.Problem),
                          }).ToListAsync(ct);
        var revisionIds = rows.Select(r => r.Run.RevisionId).Distinct().ToList();
        var totals = (await db.ChecklistRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).Select(r => new { r.Id, r.Content }).ToListAsync(ct))
            .ToDictionary(r => r.Id, r => ChecklistContent.Read(r.Content).Items.Count);
        var snapshot = rows.Any(r => r.Run.LocationId is not null) ? await tree.GetAsync(ct) : null;
        return rows.OrderBy(x => order[x.Run.Id]).Select(x =>
            {
                var r = x.Run;
                var duration = r.CompletedAt is { } done && r.StartedAt is { } started ? (int?)Math.Max(0, (int)(done - started).TotalSeconds) : null;
                var location = r.LocationId is { } l && snapshot is not null && snapshot.Contains(l) ? snapshot.Path(l) : null;
                return new ChecklistRunRow(r.Id, new ChecklistBrief(r.ChecklistId, x.Name, x.Color, x.Archived),
                    r.AssignmentId is { } a && x.Assignment is { } name ? new ChecklistNamed(a, name) : null, ChecklistRuns.DayOf(r), r.OccurrenceKey, r.DueAt,
                    r.AssigneeName, r.StartedAt, r.StartedByName, r.CompletedAt, r.CompletedByName, duration, r.State, r.Late, x.Filled,
                    totals.GetValueOrDefault(r.RevisionId), x.Problems, x.Host, location, r.CreatedAt);
            })
            .ToList();
    }
}
