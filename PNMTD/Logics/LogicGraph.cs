using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Logics;

/// <summary>A logic as the graph sees it: its id, name, whether it is on, and its definition.</summary>
public sealed record LogicNode(Guid Id, string Name, bool Enabled, LogicDefinition Definition);

/// <summary>What a scope asks of a sensor (§4.1): its host and its effective importance (its own, else its host's).</summary>
public sealed record LogicSensorInfo(Guid HostId, Importance Importance);

/// <summary>
/// The logics as a graph (docs/logic-plan.md §7.4): an arrow from A to B when A writes code <i>c</i> to sensor <i>S</i> with <i>pass through</i>
/// (an action of <i>Then</i> or of <i>When it's over</i>), B's trigger covers <i>S</i>, and <i>c</i> is one of B's codes (its list, or its kind).
/// The message filter, the change and the conditions are left out: they only show at run time, so the graph errs on the safe side.
/// <para>Saving refuses a logic that would close a circle (<see cref="CycleThrough"/>); the editor shows the neighbours (<see cref="Next"/>,
/// <see cref="Previous"/>).</para>
/// </summary>
public sealed class LogicGraph
{
    private readonly IReadOnlyList<LogicNode> nodes;
    private readonly Dictionary<Guid, List<LogicNode>> next = [];
    private readonly Dictionary<Guid, List<LogicNode>> previous = [];

    /// <param name="nodes">The logics, each once.</param>
    /// <param name="sensors">The sensors the logics write to with pass through (<see cref="SensorsAsync"/>); one missing is covered only where a
    /// scope names it directly.</param>
    public LogicGraph(IEnumerable<LogicNode> nodes, IReadOnlyDictionary<Guid, LogicSensorInfo> sensors)
    {
        this.nodes = nodes.DistinctBy(n => n.Id).ToList();
        foreach (var a in this.nodes)
        {
            next[a.Id] = [];
            previous.TryAdd(a.Id, []);
        }
        foreach (var a in this.nodes)
        {
            var writes = Writes(a.Definition).ToList();
            if (writes.Count == 0)
            {
                continue;
            }
            foreach (var b in this.nodes)
            {
                if (writes.Any(w => Reacts(b.Definition, w.SensorId, w.Code, sensors.GetValueOrDefault(w.SensorId))))
                {
                    next[a.Id].Add(b);
                    previous[b.Id].Add(a);
                }
            }
        }
    }

    public IReadOnlyList<LogicNode> Nodes => nodes;

    /// <summary>The logics that react to the events this one writes with pass through, itself included when it does.</summary>
    public IReadOnlyList<LogicNode> Next(Guid id) => next.GetValueOrDefault(id) ?? [];

    /// <summary>The logics whose events with pass through this one reacts to.</summary>
    public IReadOnlyList<LogicNode> Previous(Guid id) => previous.GetValueOrDefault(id) ?? [];

    /// <summary>
    /// The shortest circle through the logic, from it back to it (<c>[A, B, A]</c>; <c>[A, A]</c> when it reacts to its own events), or null.
    /// </summary>
    public IReadOnlyList<LogicNode>? CycleThrough(Guid id)
    {
        if (!next.ContainsKey(id))
        {
            return null;
        }
        var start = nodes.First(n => n.Id == id);
        var parent = new Dictionary<Guid, LogicNode>();
        var queue = new Queue<LogicNode>();
        var seen = new HashSet<Guid>();
        foreach (var n in Next(id))
        {
            if (n.Id == id)
            {
                return [start, start];
            }
            if (seen.Add(n.Id))
            {
                parent[n.Id] = start;
                queue.Enqueue(n);
            }
        }
        while (queue.TryDequeue(out var current))
        {
            foreach (var n in Next(current.Id))
            {
                if (n.Id == id)
                {
                    var path = new List<LogicNode> { start };
                    for (var at = current; at.Id != id; at = parent[at.Id])
                    {
                        path.Insert(1, at);
                    }
                    path.Add(start);
                    return path;
                }
                if (seen.Add(n.Id))
                {
                    parent[n.Id] = current;
                    queue.Enqueue(n);
                }
            }
        }
        return null;
    }

    /// <summary>"Would loop: Internet combined → Internet down → Internet combined".</summary>
    public static string Describe(IReadOnlyList<LogicNode> cycle) => "Would loop: " + string.Join(" → ", cycle.Select(n => n.Name));

    /// <summary>The events a definition writes with pass through: the sensor and the code, of <i>Then</i> and of <i>When it's over</i>.</summary>
    public static IEnumerable<(Guid SensorId, int Code)> Writes(LogicDefinition definition) =>
        (definition.Actions ?? []).Concat(definition.EndActions ?? [])
            .Where(a => a is { Kind: LogicActionKind.SensorEvent, PassThrough: true, SensorId: not null, Code: not null })
            .Select(a => (a.SensorId!.Value, a.Code!.Value));

    /// <summary>Whether a logic's trigger takes code <paramref name="code"/> on the sensor: its scope covers it, and the code is one of its codes.</summary>
    public static bool Reacts(LogicDefinition definition, Guid sensorId, int code, LogicSensorInfo? sensor)
    {
        var trigger = definition.Trigger ?? new LogicTrigger();
        var scope = trigger.Scope ?? new LogicScope();
        var covered = sensor is null ? scope.SensorIds.Contains(sensorId) : Covers(scope, sensorId, sensor.HostId, sensor.Importance);
        return covered && LogicCodes.Matches(trigger, code);
    }

    /// <summary>
    /// Whether a scope covers the sensor (§4.1), as the notification rules' scopes do and the logic task reads it: the sensors named always;
    /// the hosts' sensors and everything (from an importance up: the sensor's own, else its host's) unless the sensor is excluded.
    /// </summary>
    public static bool Covers(LogicScope scope, Guid sensorId, Guid hostId, Importance importance) =>
        LogicScopes.Covers(scope, sensorId, hostId, importance);

    /// <summary>The host and effective importance of every sensor the definitions write to with pass through.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LogicSensorInfo>> SensorsAsync(PnmtdDbContext db, IEnumerable<LogicDefinition> definitions,
        CancellationToken ct)
    {
        var ids = definitions.SelectMany(Writes).Select(w => w.SensorId).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, LogicSensorInfo>();
        }
        return await db.Sensors.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.ParentId, Importance = s.Importance ?? s.Parent.Importance })
            .ToDictionaryAsync(s => s.Id, s => new LogicSensorInfo(s.ParentId, s.Importance), ct);
    }
}
