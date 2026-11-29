using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// <i>End now</i> on an open or waiting run (docs/logic-plan.md §4.4, §8.4). An open run ends <i>ended</i>: with its end actions (the
/// board messages withdrawn, <i>resolved</i> to the same people, as the run's copy of the definition says), or without them. A waiting run
/// has sent nothing, so it ends <i>before the wait</i>, with nothing to undo either way. The controller's <c>[Audit]</c> records it, with
/// the run as its target.
/// </summary>
public sealed class LogicRunControl(IDbContextFactory<PnmtdDbContext> dbs, ILogicActionRunner runner)
{
    /// <summary>404 for a run that doesn't exist, 409 <c>not_open</c> for one that isn't waiting or open.</summary>
    public async Task<LogicRunItem> EndAsync(Guid runId, bool endActions, LogicActor actor, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var run = await db.LogicRuns.FirstOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == run.SensorId).Select(s => s.Parent.Name + " / " + s.Name).FirstOrDefaultAsync(ct)
            ?? LogicRunItems.Deleted;
        AuditLog.Target(AuditTarget.Of(AuditTargets.LogicRun, run.Id, $"{run.LogicName}: {sensor}", run.LogicId));
        if (run.Test || run.State is not (LogicRunState.Waiting or LogicRunState.Open))
        {
            throw ApiException.Conflict("not_open", "The run is not waiting or open any more.");
        }
        var waiting = run.State == LogicRunState.Waiting;
        var with = endActions && !waiting;
        var why = waiting ? $"Ended by {actor.Name} before the wait was over: nothing was sent."
            : with ? $"Ended by {actor.Name}, with its end actions." : $"Ended by {actor.Name}, without its end actions.";
        if (!await LogicEnding.EndAsync(db, runner, run, null, with, why, LogicSteps.Micro(Clock.UtcNow), ct))
        {
            throw ApiException.Conflict("not_open", "The run is not waiting or open any more.");
        }
        AuditLog.Summary($"Logic run of \"{run.LogicName}\" on {sensor} ended {(with ? "with" : "without")} its end actions");
        return await LogicRunItems.ToItemAsync(db, run, ct);
    }
}
