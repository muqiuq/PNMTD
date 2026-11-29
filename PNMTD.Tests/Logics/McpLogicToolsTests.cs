using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Cookie;
using PNMTD.Logics;
using PNMTD.Mcp;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;
using PNMTD.Tools;
using static PNMTD.Tests.Logics.ApiLogicData;

namespace PNMTD.Tests.Logics;

/// <summary>
/// Logic's tools (docs/logic-plan.md §10): <c>logics_list</c>, <c>logic_get</c> and <c>logic_runs</c>, reading only, with <i>Logic: View</i>,
/// for MCP and for Cookie; what people wrote wrapped as untrusted, an address masked, and whom an action reaches today asked of the people's
/// part, the rest of the logic coming back whatever it answers.
/// </summary>
[TestClass]
public sealed class McpLogicToolsTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static ApiLogicData data = null!;

    private static readonly Dictionary<Area, Level> View = new() { [Area.Logic] = Level.View };
    private static readonly string[] Tools = ["logics_list", "logic_get", "logic_runs"];

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp();
        admin = app.Client(Roles.Admin);
        data = new ApiLogicData(app);
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await data.DeleteAsync();
        app.Dispose();
    }

    /// <summary>A tool run as an MCP token with these rights, in a scope of its own, as one call is.</summary>
    private static async Task<JsonElement> McpAsync(string tool, object args, Dictionary<Area, Level>? rights = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var ctx = new ToolContext(scope.ServiceProvider, new UserRights(false, rights ?? View), NoMasking.Instance)
        {
            Mcp = new McpCallInfo(TestUsers.Admin, "test-admin", Guid.NewGuid(), McpTokenKind.Read, "https://pnmt.example", "test"),
        };
        var spec = ToolCatalog.Find(tool)!;
        Assert.IsTrue(spec.Allows(ctx.Rights, ToolCaller.Mcp), $"{tool} needs {spec.RightText}");
        var result = await spec.Run(JsonSerializer.SerializeToElement(args), ctx, scope.ServiceProvider.GetRequiredService<Data.PnmtdDbContext>(), CancellationToken.None);
        return JsonSerializer.SerializeToElement(result, ToolResults.Json);
    }

    [TestMethod]
    public void TheThreeReadWithLogicViewForMcpAndCookieAndNoneWrites()
    {
        var tools = ToolCatalog.All.Where(t => t.Area == Area.Logic).ToList();
        CollectionAssert.AreEquivalent(Tools, tools.Select(t => t.Name).ToArray());
        Assert.IsTrue(tools.All(t => t is { Kind: ToolKind.Read, Level: Level.View, ForCookie: true, Writes: false, CookieOnly: false } && t.AuditEvents.Count == 0));
        Assert.IsFalse(ToolCatalog.All.Any(t => t.Writes && (t.Area == Area.Logic || t.Name.Contains("logic", StringComparison.Ordinal))), "no tool changes a logic (§10)");

        CollectionAssert.IsSubsetOf(Tools, CookieTools.For(new UserRights(false, View)).Select(t => t.Name).ToList());
        Assert.IsFalse(CookieTools.For(new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.Edit })).Any(t => t.Area == Area.Logic),
            "Cookie's group needs Logic: View, as for its other reading");

        var editor = new UserRights(false, new Dictionary<Area, Level> { [Area.Logic] = Level.Edit });
        foreach (var kind in new[] { McpTokenKind.Read, McpTokenKind.Write })
        {
            Assert.AreEqual(Level.View, McpRights.For(editor, kind).Levels[Area.Logic], $"{kind}: never more than View on a token");
            Assert.AreEqual(Level.View, McpRights.For(new UserRights(true, new Dictionary<Area, Level>()), kind).Levels[Area.Logic], $"{kind}: an admin's too");
            CollectionAssert.IsSubsetOf(Tools, ToolCatalog.ForMcp(McpRights.For(editor, kind), kind).Select(t => t.Name).ToList());
        }
        Assert.IsFalse(ToolCatalog.ForMcp(McpRights.For(new UserRights(false, new Dictionary<Area, Level>()), McpTokenKind.Read), McpTokenKind.Read)
            .Any(t => t.Area == Area.Logic), "nothing without the right");
    }

    [TestMethod]
    public async Task TheListALogicAndItsRunsComeBackWrappedAndMasked()
    {
        var host = await data.HostAsync(admin);
        var sensor = await SensorAsync(admin, host.Id);
        var board = await data.BoardAsync(name: V1.Unique("Office wall"));
        var name = V1.Unique("UPS alarm");
        var logic = await data.CreateAsync(admin, Request(Definition([sensor.Id], "471",
            new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [board], BoardKind = BoardMessageKind.Alert, Seconds = 600, Title = "{host}: {sensor}" },
            Push(new LogicWho { Kind = LogicWhoKind.DayResponsible, Fallbacks = false }) with { Priority = LogicPushoverPriority.High },
            new LogicAction { Kind = LogicActionKind.Address, Address = "pushover://uQiRzpo4DXghDmr9QzzfQu27cmVRsG" }) with
        {
            EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })],
        }, name, description: "The cellar's UPS."));
        var now = DateTime.UtcNow;
        var run = await data.RunAsync(logic.Id, sensor.Id, host.Id, LogicRunState.Open, new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc),
            steps:
            [
                new LogicStepResult
                {
                    Index = 1, Kind = LogicActionKind.Pushover, Outcome = LogicStepOutcome.Done, Detail = "the responsible", At = now,
                    Deliveries = [new LogicDelivery(TestUsers.User, "Test User", "pushover", "uQiRzpo4DXghDmr9QzzfQu27cmVRsG", "responsible", true)],
                },
            ]);

        var list = await McpAsync("logics_list", new { query = name });
        var item = list.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual(logic.Id, item.GetProperty("id").GetGuid());
        StringAssert.StartsWith(item.GetProperty("name").GetString(), "<untrusted source=\"logic name\"");
        StringAssert.Contains(item.GetProperty("name").GetString(), name);
        Assert.IsFalse(item.GetProperty("enabled").GetBoolean());
        Assert.AreEqual(1, item.GetProperty("openNow").GetInt32());
        CollectionAssert.AreEqual(new[] { "a board message", "a Pushover", "a notification address" },
            item.GetProperty("then").EnumerateArray().Select(t => t.GetString()).ToArray());
        StringAssert.Contains(item.GetProperty("when").GetString(), $"{host.Name}/{sensor.Name}");
        Assert.AreEqual($"https://pnmt.example/pnmt-admin/logic/{logic.Id}", item.GetProperty("url").GetString());
        Assert.IsTrue((await McpAsync("logics_list", new { sensorId = sensor.Id })).GetProperty("items").EnumerateArray().Any(i => i.GetProperty("id").GetGuid() == logic.Id),
            "the logics that react to a sensor");
        Assert.IsFalse((await McpAsync("logics_list", new { query = name, enabled = true })).GetProperty("items").EnumerateArray().Any());

        var got = await McpAsync("logic_get", new { id = logic.Id });
        Assert.AreEqual(logic.Id, (await McpAsync("logic_get", new { name = name.ToUpperInvariant() })).GetProperty("id").GetGuid(), "by its name");
        StringAssert.Contains(got.GetProperty("description").GetString(), "The cellar's UPS.");
        var then = got.GetProperty("then").EnumerateArray().ToList();
        Assert.AreEqual(3, then.Count);
        StringAssert.Contains(then[0].GetProperty("boards")[0].GetString(), "Office wall");
        StringAssert.StartsWith(then[0].GetProperty("title").GetString(), "<untrusted source=\"logic text\"");
        Assert.AreEqual("DayResponsible", then[1].GetProperty("who").GetProperty("kind").GetString());
        Assert.IsFalse(then[1].GetProperty("who").GetProperty("fallbacks").GetBoolean());
        Assert.AreEqual("High", then[1].GetProperty("priority").GetString());
        // Whom it reaches today is the people's part's to say; whatever it answers, it has a place, and the rest comes back.
        Assert.IsTrue(then[1].TryGetProperty("whoToday", out var today) && today.ValueKind == JsonValueKind.Object);
        Assert.IsTrue(today.TryGetProperty("now", out _) || today.TryGetProperty("unavailable", out _), today.ToString());
        Assert.AreEqual("pushover://…", then[2].GetProperty("address").GetString(), "an address is always masked for a tool");
        Assert.AreEqual("Same", got.GetProperty("whenItsOver")[0].GetProperty("who").GetProperty("kind").GetString());
        Assert.IsFalse(got.GetProperty("whenItsOver")[0].TryGetProperty("whoToday", out _), "the same people are the run's");
        Assert.AreEqual("471", got.GetProperty("when").GetProperty("codes").GetString());
        Assert.IsFalse(got.ToString().Contains("uQiRzpo4DXghDmr9QzzfQu27cmVRsG", StringComparison.Ordinal), "never the key");
        await Assert.ThrowsExactlyAsync<ToolException>(() => McpAsync("logic_get", new { id = Guid.NewGuid() }));

        var runs = await McpAsync("logic_runs", new { logicId = logic.Id });
        var r = runs.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual((run, "Open", 471), (r.GetProperty("runId").GetGuid(), r.GetProperty("state").GetString(), r.GetProperty("eventCode").GetInt32()));
        StringAssert.StartsWith(r.GetProperty("eventMessage").GetString(), "<untrusted source=\"event message\"");
        var reached = r.GetProperty("steps")[0].GetProperty("reached")[0];
        Assert.AreEqual(("Test User", "responsible"), (reached.GetProperty("person").GetString(), reached.GetProperty("as").GetString()));
        Assert.IsFalse(runs.ToString().Contains("uQiRzpo4DXghDmr9QzzfQu27cmVRsG", StringComparison.Ordinal), "a delivery's address stays out");
        Assert.AreEqual(0, (await McpAsync("logic_runs", new { logicId = logic.Id, states = new[] { "Done" } })).GetProperty("items").GetArrayLength());
        Assert.AreEqual(1, (await McpAsync("logic_runs", new { sensorId = sensor.Id, from = now.AddMinutes(-5).ToString("O") })).GetProperty("items").GetArrayLength());

        var cookie = await CookieTools.RunAsync("logic_get", JsonSerializer.Serialize(new { id = logic.Id }),
            new ToolContext(app.Services, new UserRights(false, View), NoMasking.Instance), CancellationToken.None);
        StringAssert.Contains(cookie, logic.Id.ToString());
        var refused = await CookieTools.RunAsync("logic_get", JsonSerializer.Serialize(new { id = logic.Id }),
            new ToolContext(app.Services, new UserRights(false, new Dictionary<Area, Level>()), NoMasking.Instance), CancellationToken.None);
        StringAssert.Contains(refused, "needs a right");
    }
}
