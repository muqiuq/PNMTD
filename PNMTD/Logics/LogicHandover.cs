using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Logics;

/// <summary>
/// The hand-over (docs/logic-plan.md §6), the notification task's side: which events it passes to logic once it has decided every rule for
/// them, and the row it writes. Only events of sensors an enabled logic's scope covers (<see cref="LogicCatalog.CoversAsync"/>); never the
/// <i>Logic</i> sensor's own, never one a logic wrote without <i>pass through</i> (source <c>logic:…</c> and no
/// <c>logic_event_origins</c> row, §7.4), and never one handed over already.
/// </summary>
public static class LogicHandover
{
    /// <summary>The source of the events a logic writes: <c>logic:&lt;id&gt;</c>.</summary>
    public const string SourcePrefix = "logic:";

    public static bool IsLogicSensor(SensorEntity sensor) => sensor.Type == SensorType.SYSTEM && sensor.Parameters == SystemSensorKeys.Logic;

    /// <summary>
    /// The ids of <paramref name="events"/> (with their sensor and host loaded) to hand over. With no logic on, none, without a query.
    /// </summary>
    public static HashSet<Guid> Eligible(PnmtdDbContext db, LogicCatalog catalog, IReadOnlyCollection<EventEntity> events)
    {
        var eligible = new HashSet<Guid>();
        if (events.Count == 0 || !catalog.AnyAsync(CancellationToken.None).GetAwaiter().GetResult())
        {
            return eligible;
        }
        var written = events.Where(e => e.Source?.StartsWith(SourcePrefix, StringComparison.Ordinal) == true).Select(e => e.Id).ToList();
        var passed = written.Count == 0 ? [] : db.LogicEventOrigins.Where(o => written.Contains(o.EventId)).Select(o => o.EventId).ToHashSet();
        foreach (var e in events)
        {
            var sensor = e.Sensor;
            if (IsLogicSensor(sensor) || (e.Source?.StartsWith(SourcePrefix, StringComparison.Ordinal) == true && !passed.Contains(e.Id)))
            {
                continue;
            }
            if (catalog.CoversAsync(sensor.Id, sensor.ParentId, sensor.Importance ?? sensor.Parent.Importance, CancellationToken.None).GetAwaiter().GetResult())
            {
                eligible.Add(e.Id);
            }
        }
        if (eligible.Count > 0)
        {
            var ids = eligible.ToList();
            eligible.ExceptWith(db.LogicHandoffs.Where(h => ids.Contains(h.EventId)).Select(h => h.EventId).ToList());
        }
        return eligible;
    }

    /// <summary>The row: the event, and what the rules did (how many fired, how many deliveries went out).</summary>
    public static LogicHandoffEntity Row(EventEntity e, int rulesFired, int reached) => new()
    {
        EventId = e.Id,
        SensorId = e.SensorId,
        EventCode = e.Code,
        EventCreated = e.Created,
        HandedAt = Clock.UtcNow,
        RulesFired = (short)Math.Min(rulesFired, short.MaxValue),
        Reached = (short)Math.Min(reached, short.MaxValue),
    };
}
