using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// Ending a run (docs/logic-plan.md §4.4): closed by the sensor's next event that no longer matches, expired after Logic:MaxOpenHours,
/// <i>End now</i>, or the safety net for a logic or sensor that is gone. The run is claimed first, in one statement that only takes a
/// waiting or open run, so the task and <i>End now</i> never end it twice; a waiting one ends <i>before the wait</i>, with nothing to
/// undo. With end actions, its <see cref="LogicRunEntity.DueAt"/> stays set until they are done, so a restart finishes them
/// (<see cref="FinishAsync"/>) rather than losing or repeating them.
/// </summary>
public static class LogicEnding
{
    /// <summary>
    /// Ends <paramref name="run"/> (tracked by <paramref name="db"/>): false when it was no longer waiting or open. <paramref name="closing"/>
    /// is the event that closed it, for the end actions' texts; null takes the sensor's newest.
    /// </summary>
    public static async Task<bool> EndAsync(PnmtdDbContext db, ILogicActionRunner runner, LogicRunEntity run, LogicEvent? closing, bool endActions,
        string? detail, DateTime now, CancellationToken ct)
    {
        var waiting = run.State == LogicRunState.Waiting;
        var state = waiting ? LogicRunState.EndedBeforeWait : LogicRunState.Ended;
        var withEnd = endActions && !waiting;
        DateTime? due = withEnd ? now : null;
        var by = closing?.EventId;
        var line = detail is null ? null : LogicTexts.Cut(detail, LogicSteps.MaxDetail);
        var claimed = await db.LogicRuns.Where(r => r.Id == run.Id && (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, state).SetProperty(r => r.EndedAt, now).SetProperty(r => r.EndedByEventId, by)
                .SetProperty(r => r.Detail, line).SetProperty(r => r.DueAt, due), ct);
        await db.Entry(run).ReloadAsync(ct);
        if (claimed == 0)
        {
            return false;
        }
        await LogicSteps.ChangedAsync(db, run, ct);
        if (withEnd)
        {
            await FinishAsync(db, runner, run, closing, now, ct);
        }
        return true;
    }

    /// <summary>The end actions of an ended run whose <see cref="LogicRunEntity.DueAt"/> is still set: the missing ones, then done.</summary>
    public static async Task FinishAsync(PnmtdDbContext db, ILogicActionRunner runner, LogicRunEntity run, LogicEvent? closing, DateTime now,
        CancellationToken ct)
    {
        var definition = LogicDefinitionShape.Read(run.Definition);
        var e = closing ?? await ClosingAsync(db, run, ct);
        await LogicSteps.RunEndAsync(db, runner, run, definition, LogicEvents.Context(run, e, null, now), ct);
        run.DueAt = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The event that closed a run, read again after a restart; without one (expiry, <i>End now</i>), the sensor's newest.</summary>
    private static async Task<LogicEvent> ClosingAsync(PnmtdDbContext db, LogicRunEntity run, CancellationToken ct)
    {
        if (run.EndedByEventId is { } id
            && await db.Events.AsNoTracking().Include(e => e.Sensor).ThenInclude(s => s.Parent).FirstOrDefaultAsync(e => e.Id == id, ct) is { } closing)
        {
            var before = await PreviousEvent.OfAsync(db, closing.SensorId, closing.Sensor.Type, closing.Id, closing.Created, ct);
            return LogicEvents.Of(closing.Id, closing.Sensor, closing.Sensor.Parent, closing.Code, closing.Message, closing.Created, before?.Code,
                await LogicEvents.NamesPeopleAsync(db, closing.Sensor, ct));
        }
        return await LogicEvents.OfRunAsync(db, run, newest: true, ct);
    }
}
