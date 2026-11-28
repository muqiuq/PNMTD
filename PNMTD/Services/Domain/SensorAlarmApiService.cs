using Microsoft.EntityFrameworkCore;
using PNMTD.Agents;
using PNMTD.Alarms;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Services.Domain;

/// <summary>
/// A sensor's alarms in the API (docs/fix-run1-plan.md §5.6), servers' and routers' alike: the open ones and the last 50 that ended;
/// acknowledging one or all, in the person's name, with the condition written at once ("Acknowledged by Anna Muster (amuster): …",
/// then what still holds). Audited as <see cref="AuditEvents.SensorAlarmAcknowledged"/>.
/// </summary>
public sealed class SensorAlarmApiService(PnmtdDbContext db, SensorAlarmService alarms, IHttpContextAccessor accessor)
{
    public const int EndedShown = 50;

    public async Task<SensorAlarmsView> ListAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Sensors.AnyAsync(s => s.Id == id, ct))
        {
            throw ApiException.NotFound("Sensor");
        }
        var open = await db.SensorAlarms.AsNoTracking().Where(a => a.SensorId == id && a.EndedAt == null)
            .OrderByDescending(a => a.LastSeenAt).ThenByDescending(a => a.RaisedAt).ToListAsync(ct);
        var ended = await SensorAlarmService.EndedAsync(db, id, EndedShown, ct);
        return new SensorAlarmsView(id, open.Select(Item).ToList(), ended.Select(Item).ToList());
    }

    public static SensorAlarmItem Item(SensorAlarmEntity a) => new(a.Id, a.Kind, a.Level, a.Code, a.Message, Instants.Utc(a.RaisedAt), Instants.Utc(a.LastSeenAt),
        a.Count, a.EndedAt is { } ended ? Instants.Utc(ended) : null, a.EndedBy, a.AcknowledgedByName, a.Note);

    /// <summary>Acknowledges one open alarm, or every one (<paramref name="alarmId"/> null): 409 when nothing is open, or the alarm ended.</summary>
    public async Task<SensorAlarmsView> AcknowledgeAsync(Guid id, Guid? alarmId, SensorAlarmAcknowledgeRequest request, CancellationToken ct)
    {
        var note = Text.Trimmed(request.Note);
        new ApiValidator()
            .Check(request.Confirmed, "confirmed", "Confirm the acknowledgement: it ends the alarm, it doesn't fix its cause.")
            .Check(note is null || note.Length <= 500, "note", "At most 500 characters.")
            .ThrowIfInvalid();
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == id).Select(s => new { s.ParentId, Name = s.Parent.Name + " / " + s.Name }).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("Sensor");
        if (alarmId is { } one)
        {
            var alarm = await db.SensorAlarms.AsNoTracking().SingleOrDefaultAsync(a => a.Id == one && a.SensorId == id, ct) ?? throw ApiException.NotFound("Alarm");
            if (alarm.EndedAt is not null)
            {
                throw ApiException.Conflict("alarm_ended", alarm.EndedBy == SensorAlarmEntity.Acknowledged
                    ? $"This alarm was acknowledged already, by {alarm.AcknowledgedByName ?? "someone"}."
                    : "This alarm ended already: its condition was switched off.");
            }
        }
        var (userId, username, who) = await WhoAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ended = await SensorAlarmService.AcknowledgeAsync(db, id, alarmId, userId, who, note, ct);
        if (ended.Count == 0)
        {
            throw ApiException.Conflict("nothing_to_acknowledge", "No alarm is open: there is nothing to acknowledge.");
        }
        await db.SaveChangesAsync(ct);
        await alarms.WriteConditionAsync(db, id, new ConditionWrite(SensorAlarmService.AcknowledgedText(who, ended, note), $"acknowledge:{Cuts.Cut(username, 80)}"), ct);
        UdpViews.Audit(db, accessor, AuditEvents.SensorAlarmAcknowledged,
            $"{sensor.Name}: {(ended.Count == 1 ? $"{ended[0].Code} {ended[0].Message}" : $"{ended.Count} alarms ({string.Join("; ", ended.Take(5).Select(a => $"{a.Code} {a.Message}"))})")}"
            + (note is null ? "" : $"; note: {note}"),
            AuditTarget.Sensor(id, sensor.Name, sensor.ParentId));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await ListAsync(id, ct);
    }

    /// <summary>
    /// Who acknowledges (§4.2), by <see cref="Actor.Of(IHttpContextAccessor)"/> as a sensor's acknowledgement: the user's id, user name,
    /// and "Anna Muster (amuster)" with the display name from the session, else the user's row. Only a person signed in to PNMT: never
    /// MCP (§11).
    /// </summary>
    private async Task<(Guid? Id, string Username, string Who)> WhoAsync(CancellationToken ct)
    {
        var actor = Actor.Of(accessor);
        if (Mcp.McpPrincipal.IsMcp(accessor.HttpContext?.User) || actor.Username is not { } username)
        {
            throw ApiException.Forbidden("Only a person, signed in to PNMT, acknowledges an alarm.");
        }
        if (actor.DisplayName is null && actor.Id is { } userId
            && await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).SingleOrDefaultAsync(ct) is { } display
            && !string.IsNullOrWhiteSpace(display))
        {
            actor = actor with { DisplayName = display.Trim() };
        }
        return (actor.Id, username, Cuts.Cut(actor.Label ?? username, 300));
    }
}
