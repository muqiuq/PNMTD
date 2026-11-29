using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Cookie;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>The conditions on a match: whether all hold, each with why, the first that didn't, and <c>{count}</c> (§4.6).</summary>
public sealed record LogicConditionsResult(bool Met, IReadOnlyList<LogicTestCheck> Checks, string? NotMet, int? Count);

/// <summary>
/// <i>Only if</i> (docs/logic-plan.md §4.2), checked when the match happens or when the wait is over; all must hold.
/// <list type="bullet">
/// <item><b>Time</b>: the availability plan's working hours and closed days (<see cref="WorkingCalendar"/>), or weekdays and a from–to in
///   PNMT's time zone through <see cref="Clock"/>, so a DST change moves nothing on the wall clock. A window whose end is before its start
///   runs over midnight: <i>Friday 22:00–06:00</i> holds on Saturday at 03:00. A start equal to the end is the whole day.</item>
/// <item><b>Another sensor</b>: its last event's state, by <see cref="StatusCodeRules"/>. No event yet is no state: <i>is</i> fails and
///   <i>isn't</i> holds. The triggering sensor's state is the event's own.</item>
/// <item><b>How often</b>: the logic's runs (not the events: repeats folded by the event writer don't count) within the time, this one
///   included, for this sensor or any of the logic's.</item>
/// <item><b>How many at once</b>: the trigger's enabled sensors whose last events are in the state; the triggering sensor by this event.</item>
/// </list>
/// <c>{count}</c> is the first <i>how often</i> or <i>how many</i>'s number.
/// </summary>
public static class LogicConditions
{
    public static async Task<LogicConditionsResult> CheckAsync(PnmtdDbContext db, WorkingCalendar calendar, LogicDefinition definition, Guid? logicId,
        LogicEvent e, DateTime now, Guid? excludeRunId, CancellationToken ct)
    {
        var checks = new List<LogicTestCheck>();
        string? notMet = null;
        int? count = null;
        for (var i = 0; i < definition.Conditions.Count; i++)
        {
            var c = definition.Conditions[i];
            var (ok, why, n) = c.Kind switch
            {
                LogicConditionKind.Time => NoCount(Time(c, calendar, now)),
                LogicConditionKind.Sensor => await SensorAsync(db, c, e, ct),
                LogicConditionKind.HowOften => await HowOftenAsync(db, c, logicId, e, now, excludeRunId, ct),
                LogicConditionKind.HowMany => await HowManyAsync(db, c, definition.Trigger.Scope, e, ct),
                _ => (false, $"Unknown condition {c.Kind}.", (int?)null),
            };
            var part = $"Condition {i + 1}: {Name(c.Kind)}";
            checks.Add(new LogicTestCheck(part, ok, why));
            count ??= n;
            if (!ok && notMet is null)
            {
                notMet = $"{part}: {why}";
            }
        }
        return new LogicConditionsResult(notMet is null, checks, notMet, count);
    }

    private static (bool, string, int?) NoCount((bool Ok, string Why) result) => (result.Ok, result.Why, null);

    public static string Name(LogicConditionKind kind) => kind switch
    {
        LogicConditionKind.Time => "time",
        LogicConditionKind.Sensor => "another sensor",
        LogicConditionKind.HowOften => "how often",
        LogicConditionKind.HowMany => "how many at once",
        _ => kind.ToString(),
    };

    /// <summary>A time condition at <paramref name="utc"/>, pure.</summary>
    public static (bool Ok, string Why) Time(LogicCondition c, WorkingCalendar calendar, DateTime utc)
    {
        var local = Clock.ToLocal(utc);
        var at = local.ToString("ddd HH:mm", CultureInfo.InvariantCulture);
        var day = DateOnly.FromDateTime(local);
        var working = calendar.PeriodsOn(day).Count > 0;
        switch (c.When)
        {
            case LogicTimeWhen.WorkingHours:
                return calendar.IsWorking(utc) ? (true, $"{at} is in working hours.") : (false, $"{at} is outside working hours.");
            case LogicTimeWhen.OutsideWorkingHours:
                return calendar.IsWorking(utc) ? (false, $"{at} is in working hours.") : (true, $"{at} is outside working hours.");
            case LogicTimeWhen.WorkingDay:
                return working ? (true, $"{Day(day)} is a working day.") : (false, $"{Day(day)} is a closed day.");
            case LogicTimeWhen.ClosedDay:
                return working ? (false, $"{Day(day)} is a working day.") : (true, $"{Day(day)} is a closed day.");
            case LogicTimeWhen.Window:
                return Window(c, local, at);
            default:
                return (false, "No time chosen.");
        }
    }

    private static string Day(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    private static (bool, string) Window(LogicCondition c, DateTime local, string at)
    {
        if (!TryTime(c.From ?? "00:00", out var from) || !TryTime(c.To ?? "24:00", out var to))
        {
            return (false, $"The window {c.From}–{c.To} can't be read.");
        }
        var days = c.Weekdays is { Count: > 0 } w ? w : Enum.GetValues<DayOfWeek>();
        var time = TimeOnly.FromDateTime(local);
        var window = $"{string.Join(", ", days.Select(d => d.ToString()[..3]))} {from:HH\\:mm}–{(to == TimeOnly.MaxValue ? "24:00" : to.ToString("HH\\:mm", CultureInfo.InvariantCulture))}";
        bool inside;
        if (from == to || (from == TimeOnly.MinValue && to == TimeOnly.MaxValue))
        {
            inside = days.Contains(local.DayOfWeek);
        }
        else if (from < to)
        {
            inside = days.Contains(local.DayOfWeek) && time >= from && time < to;
        }
        else
        {
            // Over midnight: the evening of a chosen day, or the morning after one.
            inside = (days.Contains(local.DayOfWeek) && time >= from) || (days.Contains(local.AddDays(-1).DayOfWeek) && time < to);
        }
        return inside ? (true, $"{at} is within {window}.") : (false, $"{at} is not within {window}.");
    }

    private static bool TryTime(string text, out TimeOnly time)
    {
        if (text == "24:00")
        {
            time = TimeOnly.MaxValue;
            return true;
        }
        return TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    /// <summary>Whether a code is in a state.</summary>
    public static bool InState(int code, LogicSensorState state) => state switch
    {
        LogicSensorState.Ok => StatusCodeRules.IsSuccess(code),
        LogicSensorState.Warning => StatusCodeRules.IsWarning(code),
        LogicSensorState.Failure => StatusCodeRules.IsFailure(code),
        _ => !StatusCodeRules.IsSuccess(code),
    };

    public static string StateName(LogicSensorState state) => state switch
    {
        LogicSensorState.Ok => "OK",
        LogicSensorState.Warning => "a warning",
        LogicSensorState.Failure => "a failure",
        _ => "not OK",
    };

    private static async Task<(bool, string, int?)> SensorAsync(PnmtdDbContext db, LogicCondition c, LogicEvent e, CancellationToken ct)
    {
        if (c.SensorId is not { } id)
        {
            return (false, "No sensor chosen.", null);
        }
        var state = c.State ?? LogicSensorState.Ok;
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == id).Select(s => new { s.Name, Host = s.Parent.Name }).FirstOrDefaultAsync(ct);
        if (sensor is null)
        {
            return (false, "The sensor no longer exists.", null);
        }
        var name = $"{sensor.Host} / {sensor.Name}";
        int? code = id == e.SensorId ? e.Code
            : await db.Events.AsNoTracking().Where(x => x.SensorId == id).OrderByDescending(x => x.Created).Select(x => (int?)x.Code).FirstOrDefaultAsync(ct);
        if (code is not { } last)
        {
            return c.Is ? (false, $"{name} has no events yet.", null) : (true, $"{name} has no events yet.", null);
        }
        var inState = InState(last, state);
        var ok = c.Is ? inState : !inState;
        return (ok, $"{name} is {LogicTexts.State(last)} ({last}): {(inState ? "" : "not ")}{StateName(state)}.", null);
    }

    private static async Task<(bool, string, int?)> HowOftenAsync(PnmtdDbContext db, LogicCondition c, Guid? logicId, LogicEvent e, DateTime now,
        Guid? excludeRunId, CancellationToken ct)
    {
        var wanted = Math.Max(1, c.Count ?? 1);
        var minutes = Math.Max(1, c.WithinMinutes ?? 60);
        var since = now.AddMinutes(-minutes);
        var before = 0;
        if (logicId is { } id)
        {
            var runs = db.LogicRuns.AsNoTracking().Where(r => r.LogicId == id && !r.Test && r.StartedAt >= since);
            if (c.PerSensor)
            {
                runs = runs.Where(r => r.SensorId == e.SensorId);
            }
            if (excludeRunId is { } exclude)
            {
                runs = runs.Where(r => r.Id != exclude);
            }
            before = await runs.CountAsync(ct);
        }
        var total = before + 1;
        var within = minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes} min";
        var whose = c.PerSensor ? "for this sensor" : "for the logic's sensors";
        return (total >= wanted, $"{total} of {wanted} times within {within} {whose}.", total);
    }

    private static async Task<(bool, string, int?)> HowManyAsync(PnmtdDbContext db, LogicCondition c, LogicScope scope, LogicEvent e, CancellationToken ct)
    {
        var wanted = Math.Max(1, c.AtLeast ?? 1);
        var state = c.State ?? LogicSensorState.NotOk;
        var ids = await LogicScopes.Sensors(db, scope).Where(s => s.Enabled && !s.Ignore && s.Parent.Enabled).Select(s => s.Id).ToListAsync(ct);
        if (!ids.Contains(e.SensorId))
        {
            ids.Add(e.SensorId);
        }
        var codes = await LastCodesAsync(db, ids.Where(id => id != e.SensorId).ToList(), ct);
        codes[e.SensorId] = e.Code;
        var n = codes.Values.Count(code => InState(code, state));
        return (n >= wanted, $"{n} of {ids.Count} sensors are {StateName(state)} (at least {wanted}).", n);
    }

    /// <summary>The last event's code of each sensor that has one.</summary>
    public static async Task<Dictionary<Guid, int>> LastCodesAsync(PnmtdDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var array = ids.ToArray();
        var rows = await db.Database.SqlQuery<LastCode>($"""
            SELECT DISTINCT ON (e."SensorId") e."SensorId", e."Code"
            FROM events e
            WHERE e."SensorId" = ANY({array})
            ORDER BY e."SensorId", e."Created" DESC
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.SensorId, r => r.Code);
    }

    private sealed class LastCode
    {
        public Guid SensorId { get; set; }

        public int Code { get; set; }
    }
}
