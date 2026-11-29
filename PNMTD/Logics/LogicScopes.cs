using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// The sensors a trigger covers (docs/logic-plan.md §4.1), as the notification rules' scopes do: <b>specific sensors</b> always count;
/// <b>all sensors of hosts</b> and <b>everything</b> (from <see cref="LogicScope.ImportanceAtLeast"/> up when that is set) count unless
/// the sensor is excluded. Exclusions only stop the broad parts, as a rule's exclusions only stop its scopes. The importance is the
/// sensor's, else its host's. <see cref="LogicScope.ImportanceAtLeast"/> without <see cref="LogicScope.Everything"/> covers nothing by
/// itself: it narrows <i>everything</i>.
/// </summary>
public static class LogicScopes
{
    public static bool Covers(LogicScope scope, Guid sensorId, Guid hostId, Importance importance)
    {
        if (scope.SensorIds.Contains(sensorId))
        {
            return true;
        }
        if (scope.ExcludeSensorIds.Contains(sensorId))
        {
            return false;
        }
        return scope.HostIds.Contains(hostId) || (scope.Everything && importance >= (scope.ImportanceAtLeast ?? Importance.Low));
    }

    /// <summary>Whether the scope names any sensor at all (an empty scope matches nothing).</summary>
    public static bool IsEmpty(LogicScope scope) => scope.SensorIds.Count == 0 && scope.HostIds.Count == 0 && !scope.Everything;

    /// <summary>The sensors the scope covers, in SQL.</summary>
    public static IQueryable<SensorEntity> Sensors(PnmtdDbContext db, LogicScope scope)
    {
        var ids = scope.SensorIds.ToList();
        var hosts = scope.HostIds.ToList();
        var excluded = scope.ExcludeSensorIds.ToList();
        var everything = scope.Everything;
        var minimum = scope.ImportanceAtLeast ?? Importance.Low;
        return db.Sensors.Where(s => ids.Contains(s.Id)
            || (!excluded.Contains(s.Id) && (hosts.Contains(s.ParentId) || (everything && (s.Importance ?? s.Parent.Importance) >= minimum))));
    }
}

/// <summary>
/// A definition as the engine reads it: an explicit JSON <c>null</c> for a list or a part (<c>"conditions": null</c>, a test's request)
/// reads as empty, so nothing downstream meets a null. The validator refuses such definitions at saving; the engine never throws on one.
/// </summary>
public static class LogicDefinitionShape
{
    public static LogicDefinition Complete(LogicDefinition? definition)
    {
        var d = definition ?? new LogicDefinition();
        var trigger = d.Trigger ?? new LogicTrigger();
        var scope = trigger.Scope ?? new LogicScope();
        return d with
        {
            Trigger = trigger with
            {
                Scope = scope with
                {
                    SensorIds = scope.SensorIds ?? [],
                    HostIds = scope.HostIds ?? [],
                    ExcludeSensorIds = scope.ExcludeSensorIds ?? [],
                },
            },
            Conditions = d.Conditions?.Where(c => c is not null).ToList() ?? [],
            Actions = d.Actions?.Where(a => a is not null).ToList() ?? [],
            EndActions = d.EndActions?.Where(a => a is not null).ToList() ?? [],
        };
    }

    /// <summary><see cref="LogicDefinitions.Read"/>, completed.</summary>
    public static LogicDefinition Read(string? json) => Complete(LogicDefinitions.Read(json));
}
