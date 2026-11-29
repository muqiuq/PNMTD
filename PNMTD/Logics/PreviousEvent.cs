using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// The event before an event (docs/logic-plan.md §4.1), the one the notification task compares a rule with: so a logic and a rule never
/// disagree about whether something changed. Taken out of <c>NotificationTask</c>; both tasks and the test use it.
/// <list type="bullet">
/// <item>The sensor's newest other event created no later than this one. The bound makes it the same answer whenever it is asked: the
///   logic task asks later than the notification task, and the test asks about events of the last 7 days.</item>
/// <item>A timespan sensor (ONE/ALL_WITHIN_TIMESPAN) counts only its verdicts: the event before is its last verdict, and its other codes
///   are intermediates that neither rules nor logics act on (<see cref="IsTimespanIntermediate"/>).</item>
/// </list>
/// </summary>
public static class PreviousEvent
{
    private static readonly int[] Verdicts = PNMTStatusCodes.ONE_OR_ALL_WITHIN_CODES;

    public static bool IsTimespan(SensorType type) => type is SensorType.ONE_WITHIN_TIMESPAN or SensorType.ALL_WITHIN_TIMESPAN;

    /// <summary>A timespan sensor's code that isn't its kind's verdict: rules record it as no action, logics leave it alone.</summary>
    public static bool IsTimespanIntermediate(SensorType type, int code) => type switch
    {
        SensorType.ONE_WITHIN_TIMESPAN => code != PNMTStatusCodes.ONE_WITHIN_TIMESPAN_OK && code != PNMTStatusCodes.ONE_WITHIN_TIMESPAN_FAILED,
        SensorType.ALL_WITHIN_TIMESPAN => code != PNMTStatusCodes.ALL_WITHIN_TIMESPAN_OK && code != PNMTStatusCodes.ALL_WITHIN_TIMESPAN_FAILED,
        _ => false,
    };

    /// <summary>The event before <paramref name="eventId"/> of the sensor (created at <paramref name="created"/>), or null.</summary>
    public static EventEntity? Of(PnmtdDbContext db, Guid sensorId, SensorType type, Guid eventId, DateTime created) =>
        Query(db, sensorId, type, eventId, created).FirstOrDefault();

    public static Task<EventEntity?> OfAsync(PnmtdDbContext db, Guid sensorId, SensorType type, Guid eventId, DateTime created, CancellationToken ct) =>
        Query(db, sensorId, type, eventId, created).FirstOrDefaultAsync(ct);

    public static EventEntity? Of(PnmtdDbContext db, EventEntity e, SensorType type) => Of(db, e.SensorId, type, e.Id, e.Created);

    /// <summary>For a test's sample, which has no row: the sensor's newest event (or verdict) now.</summary>
    public static Task<EventEntity?> NewestAsync(PnmtdDbContext db, Guid sensorId, SensorType type, CancellationToken ct) =>
        Query(db, sensorId, type, Guid.Empty, DateTime.MaxValue).FirstOrDefaultAsync(ct);

    private static IQueryable<EventEntity> Query(PnmtdDbContext db, Guid sensorId, SensorType type, Guid eventId, DateTime created)
    {
        var events = db.Events.AsNoTracking().Where(e => e.SensorId == sensorId && e.Id != eventId);
        if (created != DateTime.MaxValue)
        {
            events = events.Where(e => e.Created <= created);
        }
        if (IsTimespan(type))
        {
            events = events.Where(e => Verdicts.Contains(e.Code));
        }
        return events.OrderByDescending(e => e.Created);
    }
}
