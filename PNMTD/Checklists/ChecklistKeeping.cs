using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Files;
using PNMTD.Lib.Helper;

namespace PNMTD.Checklists;

/// <summary>
/// How long runs are kept (docs/checklists-plan.md §10.3, §16 question 9): for good by default, a shift log being a record. With
/// <c>Checklists__KeepRunsYears</c> above 0, the scheduler's task deletes every night the runs whose day (the occurrence's, or the day a
/// run when needed was made) is more than that many years before today, archived checklists' too: their items and file uses go with them,
/// and the files nothing else uses are marked deleted (<see cref="FileUses.ReleaseAsync"/>), so FileCleanupTask takes them off the disk as
/// it does a deleted page's. In batches, each in a transaction; one audit entry for the night.
/// </summary>
public sealed class ChecklistKeeping(IDbContextFactory<PnmtdDbContext> dbs, IConfiguration configuration, ILogger<ChecklistKeeping> logger)
{
    /// <summary>Runs deleted per transaction.</summary>
    public const int Batch = 500;

    public static int KeepRunsYears(IConfiguration configuration) => Math.Max(0, configuration.GetValue("Checklists:KeepRunsYears", 0));

    /// <summary>The first day whose runs stay; null while they are kept for good.</summary>
    public DateOnly? KeptFrom() => KeepRunsYears(configuration) is > 0 and var years ? Clock.Today.AddYears(-years) : null;

    /// <summary>The runs older than the setting deleted, with their files released; how many runs and files.</summary>
    public async Task<(int Runs, int Files)> RunAsync(CancellationToken ct)
    {
        if (KeptFrom() is not { } from)
        {
            return (0, 0);
        }
        var start = Clock.ToUtc(from.ToDateTime(TimeOnly.MinValue));
        await using var db = await dbs.CreateDbContextAsync(ct);
        var (runs, files) = (0, 0);
        while (true)
        {
            var ids = await db.ChecklistRuns.AsNoTracking()
                .Where(r => r.OccurrenceDate != null ? r.OccurrenceDate < from : r.CreatedAt < start)
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0)
            {
                break;
            }
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var used = await db.FileUses.Where(u => u.ChecklistRunId != null && ids.Contains(u.ChecklistRunId.Value)).Select(u => u.FileId).Distinct()
                .ToListAsync(ct);
            // Their items and file uses go with them (on delete cascade).
            runs += await db.ChecklistRuns.Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(ct);
            files += await FileUses.ReleaseAsync(db, used, ct);
            await transaction.CommitAsync(ct);
            if (ids.Count < Batch)
            {
                break;
            }
        }
        if (runs > 0)
        {
            // PNMT's own deletes (docs/audit-redmine-zabbix-plan.md §3.6): one entry per night.
            AuditLog.Record(db, AuditEvents.ChecklistRunDeleted, $"Keeping (Checklists__KeepRunsYears={KeepRunsYears(configuration)}): {runs} run{(runs == 1 ? "" : "s")} "
                + $"before {Clock.FormatDay(from)} deleted, {files} file{(files == 1 ? "" : "s")} released", AuditWho.System);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Checklists: {Runs} runs before {From} deleted, {Files} files released (Checklists:KeepRunsYears)", runs, from, files);
        }
        return (runs, files);
    }
}
