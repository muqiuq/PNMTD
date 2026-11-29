using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The cycle check (docs/logic-plan.md §7.4), without a database: an arrow from A to B when A writes code c to sensor S with pass through and B's
/// trigger covers S with c among its codes; the shortest circle through a logic, named in order; and the scopes by sensor, host, importance
/// and exclusion.
/// </summary>
[TestClass]
public sealed class GraphTests
{
    private static readonly Guid HostA = Guid.NewGuid();
    private static readonly Guid HostB = Guid.NewGuid();
    private static readonly Guid Uplink = Guid.NewGuid();
    private static readonly Guid Internet = Guid.NewGuid();
    private static readonly Guid Wall = Guid.NewGuid();

    private static readonly Dictionary<Guid, LogicSensorInfo> Sensors = new()
    {
        [Uplink] = new LogicSensorInfo(HostA, Importance.Normal),
        [Internet] = new LogicSensorInfo(HostB, Importance.High),
        [Wall] = new LogicSensorInfo(HostB, Importance.Low),
    };

    private static LogicNode Node(string name, LogicScope scope, string? codes, params LogicAction[] actions) =>
        new(Guid.NewGuid(), name, true, LogicValidator.Normalize(new LogicDefinition
        {
            Trigger = new LogicTrigger { Scope = scope, Codes = codes, CodeKind = LogicCodeKind.NotOk },
            Actions = actions.Length == 0 ? [new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho() }] : actions,
        }));

    private static LogicScope On(params Guid[] sensors) => new() { SensorIds = sensors };

    private static LogicAction Writes(Guid sensor, int code, bool passThrough = true) =>
        new() { Kind = LogicActionKind.SensorEvent, SensorId = sensor, Code = code, PassThrough = passThrough };

    private static LogicGraph Graph(params LogicNode[] nodes) => new(nodes, Sensors);

    [TestMethod]
    public void TwoLogicsThatFeedEachOtherAreACircleNamedInOrder()
    {
        var combined = Node("Internet combined", On(Uplink), null, Writes(Internet, 400));
        var down = Node("Internet down", On(Internet), "400", Writes(Uplink, 470));
        var graph = Graph(combined, down);
        var cycle = graph.CycleThrough(combined.Id)!;
        CollectionAssert.AreEqual(new[] { combined.Id, down.Id, combined.Id }, cycle.Select(n => n.Id).ToArray());
        Assert.AreEqual("Would loop: Internet combined → Internet down → Internet combined", LogicGraph.Describe(cycle));
        Assert.AreEqual("Would loop: Internet down → Internet combined → Internet down", LogicGraph.Describe(graph.CycleThrough(down.Id)!));
        CollectionAssert.AreEqual(new[] { down.Id }, graph.Next(combined.Id).Select(n => n.Id).ToArray());
        CollectionAssert.AreEqual(new[] { down.Id }, graph.Previous(combined.Id).Select(n => n.Id).ToArray());
    }

    [TestMethod]
    public void ALogicThatWritesToASensorItCoversLoopsOnItself()
    {
        var self = Node("Echo", On(Uplink), null, Writes(Uplink, 400));
        var cycle = Graph(self).CycleThrough(self.Id)!;
        Assert.AreEqual("Would loop: Echo → Echo", LogicGraph.Describe(cycle));
        var calm = Node("Echo off", On(Uplink), null, Writes(Uplink, 400, passThrough: false));
        Assert.IsNull(Graph(calm).CycleThrough(calm.Id), "without pass through no logic sees the event");
        Assert.AreEqual(0, Graph(calm).Next(calm.Id).Count);
    }

    [TestMethod]
    public void CodesTheOtherDoesntTakeMakeNoArrow()
    {
        var combined = Node("Internet combined", On(Uplink), null, Writes(Internet, 400));
        var down = Node("Internet down", On(Internet), "401-499", Writes(Uplink, 470));
        Assert.IsNull(Graph(combined, down).CycleThrough(combined.Id));
        var ok = Node("Internet ok", On(Internet), null, Writes(Uplink, 470));
        Assert.IsNull(Graph(Node("Back", On(Uplink), null, Writes(Internet, 200)), ok).CycleThrough(ok.Id), "200 isn't not OK");
        var kind = Node("Internet failing", On(Internet), null, Writes(Uplink, 470)) with { };
        Assert.IsNotNull(Graph(combined, kind).CycleThrough(combined.Id), "the kind takes 400 when there is no list");
    }

    [TestMethod]
    public void AChainOfThreeThatDoesntCloseIsNoCircle()
    {
        var a = Node("A", On(Uplink), null, Writes(Internet, 400));
        var b = Node("B", On(Internet), "400", Writes(Wall, 450));
        var c = Node("C", On(Wall), null);
        var graph = Graph(a, b, c);
        Assert.IsNull(graph.CycleThrough(a.Id));
        Assert.IsNull(graph.CycleThrough(b.Id));
        Assert.IsNull(graph.CycleThrough(c.Id));
        CollectionAssert.AreEqual(new[] { b.Id }, graph.Next(a.Id).Select(n => n.Id).ToArray());
        CollectionAssert.AreEqual(new[] { c.Id }, graph.Next(b.Id).Select(n => n.Id).ToArray());
        CollectionAssert.AreEqual(new[] { b.Id }, graph.Previous(c.Id).Select(n => n.Id).ToArray());
        // C closes it when it writes back to what A covers: the circle through C is the three.
        var closer = c with { Definition = c.Definition with { Actions = [Writes(Uplink, 470)] } };
        Assert.AreEqual("Would loop: C → A → B → C", LogicGraph.Describe(Graph(a, b, closer).CycleThrough(closer.Id)!));
    }

    [TestMethod]
    public void ScopesCoverByHostImportanceAndExclusionAndEndActionsCount()
    {
        var writer = Node("Writer", On(Uplink), null, Writes(Internet, 400));
        Assert.AreEqual(1, Graph(writer, Node("Hosts", new LogicScope { HostIds = [HostB] }, null)).Next(writer.Id).Count, "the host's sensors");
        Assert.AreEqual(0, Graph(writer, Node("Excluded", new LogicScope { HostIds = [HostB], ExcludeSensorIds = [Internet] }, null)).Next(writer.Id).Count);
        Assert.AreEqual(1, Graph(writer, Node("High", new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, null)).Next(writer.Id).Count);
        var low = Node("To the wall", On(Uplink), null, Writes(Wall, 400));
        Assert.AreEqual(0, Graph(low, Node("High", new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, null)).Next(low.Id).Count,
            "a sensor below the importance");
        Assert.AreEqual(1, Graph(low, Node("All", new LogicScope { Everything = true }, null)).Next(low.Id).Count);

        var ender = new LogicNode(Guid.NewGuid(), "Ender", true, LogicValidator.Normalize(new LogicDefinition
        {
            Trigger = new LogicTrigger { Scope = On(Uplink) },
            Actions = [new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho() }],
            EndActions = [Writes(Internet, 950)],
        }));
        Assert.AreEqual(1, Graph(ender, Node("Warned", On(Internet), null)).Next(ender.Id).Count, "an end action writes too");

        Assert.IsTrue(LogicGraph.Covers(new LogicScope { SensorIds = [Internet], ExcludeSensorIds = [Internet] }, Internet, HostB, Importance.Low),
            "named directly, it stays, as a rule's link does");
        Assert.IsFalse(LogicGraph.Covers(new LogicScope { Everything = true, ExcludeSensorIds = [Internet] }, Internet, HostB, Importance.High));
        var unknown = Guid.NewGuid();
        var toUnknown = Node("Unknown", On(Uplink), null, Writes(unknown, 400));
        Assert.AreEqual(1, Graph(toUnknown, Node("Named", On(unknown), null)).Next(toUnknown.Id).Count, "a sensor not loaded is covered where named");
        Assert.AreEqual(0, Graph(toUnknown, Node("All", new LogicScope { Everything = true }, null)).Next(toUnknown.Id).Count);
    }
}
