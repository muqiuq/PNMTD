using Microsoft.EntityFrameworkCore;
using PNMTD.Agents;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// The <see cref="LogicEvent"/> a run is about (docs/logic-plan.md §7.2), with the names its texts need and the importance (the sensor's,
/// else its host's).
/// <para>
/// <b>Whose messages name people</b> (<see cref="LogicEvent.MessageNamesPeople"/>, §4.6), decided as the rest of PNMT does: the servers'
/// sensors (<see cref="AgentPlatformInfo.SensorTypes"/>: Windows and Linux) and the routers' (MIKROTIK) always, because their condition
/// shows the open alarm of their login warnings, which names the account and where it came from ("jdoe logged in from 10.1.2.3 via
/// RDP"; <i>Monitoring: Details</i> elsewhere); an ADVANCED sensor when it is marked so (<see cref="AdvancedSensorEntity.NamesPeople"/>,
/// whose messages already come without the values, as the boards' <i>Sensor message</i> shows them). No other sensor: a Simple sensor's,
/// a mail rule's or a check's message is what its writer chose to send, and boards show it as sent (docs/board-messages-plan.md §9.3).
/// </para>
/// </summary>
public static class LogicEvents
{
    public static bool NamesPeople(SensorType type, bool advancedNamesPeople) =>
        AgentPlatformInfo.IsAgentType(type) || type == SensorType.MIKROTIK || (type == SensorType.ADVANCED && advancedNamesPeople);

    public static async Task<bool> NamesPeopleAsync(PnmtdDbContext db, SensorEntity sensor, CancellationToken ct) =>
        NamesPeople(sensor.Type, sensor.Type == SensorType.ADVANCED
            && await db.AdvancedSensors.AsNoTracking().AnyAsync(a => a.SensorId == sensor.Id && a.NamesPeople, ct));

    public static LogicEvent Of(Guid? eventId, SensorEntity sensor, HostEntity host, int code, string? message, DateTime created, int? previousCode,
        bool namesPeople) =>
        new(eventId, sensor.Id, sensor.Name, host.Id, host.Name, code, message, created, previousCode, sensor.Importance ?? host.Importance, namesPeople);

    /// <summary>
    /// A run's event for what comes after it opened (its escalation; its end without a closing event: expiry, <i>End now</i>): with
    /// <paramref name="newest"/> the sensor's newest event, so <c>{state}</c> says what it is now; else, or without one, the run's copy. A
    /// sensor or host deleted since keeps the run's names as "(deleted)".
    /// </summary>
    public static async Task<LogicEvent> OfRunAsync(PnmtdDbContext db, LogicRunEntity run, bool newest, CancellationToken ct)
    {
        var sensor = await db.Sensors.AsNoTracking().Include(s => s.Parent).FirstOrDefaultAsync(s => s.Id == run.SensorId, ct);
        if (sensor is null)
        {
            return new LogicEvent(run.EventId, run.SensorId, LogicRunItems.Deleted, run.HostId, LogicRunItems.Deleted, run.EventCode, run.EventMessage,
                run.EventCreated, null, Importance.Normal, false);
        }
        var namesPeople = await NamesPeopleAsync(db, sensor, ct);
        if (newest && await db.Events.AsNoTracking().Where(e => e.SensorId == run.SensorId).OrderByDescending(e => e.Created).FirstOrDefaultAsync(ct) is { } last
            && last.Id != run.EventId)
        {
            var before = await PreviousEvent.OfAsync(db, sensor.Id, sensor.Type, last.Id, last.Created, ct);
            return Of(last.Id, sensor, sensor.Parent, last.Code, last.Message, last.Created, before?.Code, namesPeople);
        }
        var previous = run.EventId is { } id ? await PreviousEvent.OfAsync(db, sensor.Id, sensor.Type, id, run.EventCreated, ct) : null;
        return Of(run.EventId, sensor, sensor.Parent, run.EventCode, run.EventMessage, run.EventCreated, previous?.Code, namesPeople);
    }

    public static LogicActionContext Context(LogicRunEntity run, LogicEvent e, int? count, DateTime now) =>
        new(run.LogicId, run.LogicName, run.Id, e, run.StartedAt, run.Test, run.Chain, count, now);
}
