using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Logics;

public sealed partial class LogicActionRunner
{
    /// <summary>
    /// An event on a Simple sensor (§4.3, U7) through <see cref="SensorEventWriter"/>, from <c>logic:&lt;logicId&gt;</c>, in one transaction:
    /// with <i>pass through</i> (never in a test) and a new row written, its origin with the run's chain (§7.4), so other logics may react to
    /// it; a repeat the writer folds into the last event is no new event and gets none. Skipped for a sensor gone; Failed for one that isn't
    /// Simple any more.
    /// </summary>
    private async Task<LogicStepResult> SensorEventAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        if (action.SensorId is not { } sensorId)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Event: no sensor chosen.");
        }
        if (action.Code is not { } code)
        {
            return Result(index, action, LogicStepOutcome.Failed, "Event: no code.");
        }
        await using var db = await dbs.CreateDbContextAsync(ct);
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == sensorId).Select(s => new { s.Name, s.Type, Host = s.Parent.Name }).SingleOrDefaultAsync(ct);
        if (sensor is null)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Event: the sensor was removed.");
        }
        if (sensor.Type != SensorType.SIMPLE)
        {
            return Result(index, action, LogicStepOutcome.Failed, $"Event: {sensor.Host} / {sensor.Name} isn't a Simple sensor.");
        }
        var message = Text(c, action, end, LogicTextTarget.SensorEvent, MaxEventMessage);
        if (c.Test)
        {
            message = LogicTexts.Cut(TestPrefix + message, MaxEventMessage);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var written = await SensorEventWriter.WriteAsync(db, sensorId, code, message.Length == 0 ? null : message, $"logic:{c.LogicId}", ct);
        // The writer adds a row for a new event; a repeat moves the last one's time.
        var fresh = db.Entry(written).State == EntityState.Added;
        var through = action.PassThrough && !c.Test && fresh;
        if (through)
        {
            db.LogicEventOrigins.Add(new LogicEventOriginEntity { EventId = written.Id, RunId = c.RunId, Chain = [.. c.Chain], CreatedAt = Clock.UtcNow });
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var how = !fresh ? ", a repeat: folded into the last event" : through ? ", passed through to logic" : "";
        return Result(index, action, LogicStepOutcome.Done, $"Event: {code} on {sensor.Host} / {sensor.Name}{how}") with { EventId = written.Id };
    }

    /// <summary>
    /// Acknowledges the triggering sensor (§4.3, U9; docs/fix-run1-plan.md §4), in the logic's name with the text as the note: a Simple,
    /// value check or heartbeat sensor set to be acknowledgeable (and a checklist's, as made) gets its acknowledgement code, "Acknowledged by
    /// Logic «name»: note"; a server's or router's open alarms end (<see cref="SensorAlarmService.AcknowledgeAsync"/>) and its condition is
    /// written. Skipped for a sensor that can't be acknowledged, is OK already or has no open alarm.
    /// </summary>
    private async Task<LogicStepResult> AcknowledgeAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var sensorId = c.Event.SensorId;
        await using var db = await dbs.CreateDbContextAsync(ct);
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == sensorId)
            .Select(s => new { s.Name, s.Type, s.Acknowledgeable, s.AcknowledgeCode, s.AcknowledgeMessage, Host = s.Parent.Name }).SingleOrDefaultAsync(ct);
        if (sensor is null)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Acknowledge: the sensor was removed.");
        }
        var name = $"{sensor.Host} / {sensor.Name}";
        var who = Named(c);
        var note = Note(c, action);
        if (sensor.Acknowledgeable && (sensor.Type.CanAcknowledge() || sensor.Type.AcknowledgeableAsMade()))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var last = await db.Events.Where(e => e.SensorId == sensorId).OrderByDescending(e => e.Created).Select(e => (int?)e.Code).FirstOrDefaultAsync(ct);
            if (last is not { } was || StatusCodeRules.IsSuccess(was))
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"Acknowledge: {name} is OK already, there is nothing to acknowledge.");
            }
            var message = $"{sensor.AcknowledgeMessage} by {who}" + (note is null ? "" : $": {note}");
            var written = await SensorEventWriter.WriteAsync(db, sensorId, sensor.AcknowledgeCode, message, "acknowledge:logic", ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(index, action, LogicStepOutcome.Done, $"Acknowledge: {name} with {sensor.AcknowledgeCode}, was {was}") with { EventId = written.Id };
        }
        if (alarms.Writes(sensor.Type))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var ended = await SensorAlarmService.AcknowledgeAsync(db, sensorId, null, null, who, note, ct);
            if (ended.Count == 0)
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"Acknowledge: {name} has no open alarm.");
            }
            await db.SaveChangesAsync(ct);
            await alarms.WriteConditionAsync(db, sensorId, new ConditionWrite(SensorAlarmService.AcknowledgedText(who, ended, note), "acknowledge:logic"), ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(index, action, LogicStepOutcome.Done, $"Acknowledge: {name}, {(ended.Count == 1 ? "its alarm" : $"{ended.Count} alarms")} ended");
        }
        return Result(index, action, LogicStepOutcome.Skipped, $"Acknowledge: {name} can't be acknowledged.");
    }

    /// <summary>The acknowledgement's note: the action's own text only (its default would repeat who acknowledged).</summary>
    private string? Note(LogicActionContext c, LogicAction action)
    {
        if (string.IsNullOrWhiteSpace(action.Text))
        {
            return null;
        }
        var note = LogicTexts.Render(action.Text, "", Values(c), LogicTextTarget.Note, MaxNote);
        return note.Length == 0 ? null : note;
    }
}
