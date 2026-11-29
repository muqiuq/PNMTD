using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;
using static PNMTD.Tests.Logics.ApiLogicData;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The logic API (docs/logic-plan.md §8, §9, §13): the rights, saving with every check (field paths, references, each action's right, unique
/// names, Logic:MaxLogics, edit conflicts, cycles through pass through), the references rewritten, the list and the detail, the runs and their
/// CSV, switching, reordering, duplicating, deleting, the templates and where objects are used. Every logic these tests make goes again.
/// </summary>
[TestClass]
public sealed class ApiLogicsTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static HttpClient editor = null!;
    private static HttpClient viewer = null!;
    private static ApiLogicData data = null!;
    private static HostDetail host = null!;
    private static HostDetail other = null!;
    private static SensorDetail ups = null!;
    private static SensorDetail uplink = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp();
        admin = app.Client(Roles.Admin);
        editor = app.ClientWithRights("Logic:Edit");
        viewer = app.ClientWithRights("Logic:View");
        data = new ApiLogicData(app);
        host = await data.HostAsync(admin);
        other = await data.HostAsync(admin);
        ups = await SensorAsync(admin, host.Id);
        uplink = await SensorAsync(admin, host.Id);
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await data.DeleteAsync();
        app.Dispose();
    }

    private static DateTime Second(DateTime t) => new(t.Ticks - (t.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    private static async Task<JsonElement> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(status, response.StatusCode, body);
        var problem = await response.ProblemAsync();
        Assert.AreEqual(code, problem.GetProperty("code").GetString(), body);
        return problem;
    }

    private static async Task<HashSet<string>> FieldsAsync(HttpResponseMessage response) =>
        (await RefusedAsync(response, HttpStatusCode.BadRequest, "validation_failed")).GetProperty("errors").EnumerateObject().Select(p => p.Name).ToHashSet();

    [TestMethod]
    public async Task ViewReadsEditSavesWithTheSaverAndNoFormerRoleHoldsTheArea()
    {
        var first = await data.CreateAsync(editor, Request(Definition([ups.Id], "471"), description: "  The UPS in the cellar.  "));
        var second = await data.CreateAsync(editor, Request(Definition([ups.Id])));
        Assert.IsTrue(second.Position > first.Position, "a new logic goes last");
        Assert.AreEqual("The UPS in the cellar.", first.Description);
        Assert.IsFalse(first.Enabled);
        StringAssert.StartsWith(first.CreatedByName, "rights-");
        Assert.AreEqual(first.CreatedByName, first.UpdatedByName);
        Assert.AreEqual(LogicMode.WhileItLasts, first.Mode);
        Assert.AreEqual("471", first.Definition.Trigger.Codes);

        var list = await (await viewer.GetAsync("/api/v1/logic")).ReadAsync<List<LogicListItem>>();
        Assert.IsTrue(list.Select(l => l.Id).ToList() is var ids && ids.IndexOf(first.Id) < ids.IndexOf(second.Id), "in the task's order");
        Assert.AreEqual(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/logic/{first.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id])))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.PutJsonAsync($"/api/v1/logic/{first.Id}/enabled", new LogicEnabledRequest(true))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.Client(Roles.User).GetAsync("/api/v1/logic")).StatusCode, "no former role holds the new area");
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/logic/{Guid.NewGuid()}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await editor.PutJsonAsync($"/api/v1/logic/{Guid.NewGuid()}", Request(Definition([ups.Id])))).StatusCode);
    }

    /// <summary>§4.3, §9.1: each action's own right, besides Logic: Edit; a missing one is 403 action_right naming the action and the right.</summary>
    [TestMethod]
    public async Task EachActionNeedsItsRightAndReachingPeopleNeedsLogicEditOnly()
    {
        var board = await data.BoardAsync();
        var checklist = await data.ChecklistAsync();
        var cases = new (LogicAction Action, string Right, string Label)[]
        {
            (new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [board], BoardKind = BoardMessageKind.Alert, Seconds = 60 }, "Boards:Message", "Boards: Message"),
            (new LogicAction { Kind = LogicActionKind.LoungeMessage, BoardKind = BoardMessageKind.Warning }, "Lounge:Use", "Lounge: Use"),
            (Writes(uplink.Id, 400, passThrough: false), "Monitoring:Edit", "Monitoring: Edit"),
            (new LogicAction { Kind = LogicActionKind.Acknowledge, Text = "Expected" }, "Monitoring:Acknowledge", "Monitoring: Acknowledge"),
            (new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = checklist, Who = new LogicWho() }, "Checklists:Edit", "Checklists: Edit"),
            (new LogicAction { Kind = LogicActionKind.RedmineTicket, ProjectId = 7, TrackerId = 1 }, "Redmine:Manage", "Redmine: Manage"),
        };
        foreach (var (action, right, label) in cases)
        {
            using var refused = await editor.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id], null, Push(), action)));
            var problem = await RefusedAsync(refused, HttpStatusCode.Forbidden, LogicErrors.ActionRight);
            StringAssert.Contains(problem.GetProperty("detail").GetString(), $"Then, action 2 ({LogicValidator.What(action.Kind)}) needs {label}");
            Assert.AreEqual(action.Kind.ToString(), problem.GetProperty("action").GetString());
            Assert.AreEqual("definition.actions[1]", problem.GetProperty("field").GetString());
            Assert.AreEqual(right, $"{problem.GetProperty("area").GetString()}:{problem.GetProperty("level").GetString()}");
            var allowed = app.ClientWithRights($"Logic:Edit,{right}");
            await data.CreateAsync(allowed, Request(Definition([ups.Id], null, Push(), action)));
        }
        var line = Definition([ups.Id], null, new LogicAction { Kind = LogicActionKind.LoungeMessage, BoardKind = BoardMessageKind.Information })
            with { EndActions = [new LogicAction { Kind = LogicActionKind.LoungeLine }] };
        await data.CreateAsync(app.ClientWithRights("Logic:Edit,Lounge:Use"), Request(line));
        // Reaching people is what logic is for: Logic: Edit only (§9.1).
        await data.CreateAsync(editor, Request(Definition([ups.Id], null, Push(), new LogicAction { Kind = LogicActionKind.Email, Who = new LogicWho() },
            new LogicAction { Kind = LogicActionKind.Address, Address = "https://chat.example/hooks/ops" })));
        // A save checks every action, so a change by someone without the right is refused too (D5).
        var saved = await data.CreateAsync(admin, Request(Definition([ups.Id], null, cases[0].Action)));
        using var change = await editor.PutJsonAsync($"/api/v1/logic/{saved.Id}", Request(saved.Definition, saved.Name + " renamed"));
        await RefusedAsync(change, HttpStatusCode.Forbidden, LogicErrors.ActionRight);
    }

    [TestMethod]
    public async Task EveryReferenceMustExistWithItsFieldPath()
    {
        var heartbeat = await SensorAsync(admin, host.Id, SensorType.HEARTBEAT);
        var archived = await data.ChecklistAsync(archived: true);
        var inactive = await data.UserAsync(active: false);
        var d = Definition([Guid.NewGuid()], null,
            new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [Guid.NewGuid()], BoardKind = BoardMessageKind.Alert, Seconds = 60 },
            Push(new LogicWho { Kind = LogicWhoKind.Responsibility, Id = Guid.NewGuid(), StandInGroupId = Guid.NewGuid() }),
            new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = archived, Who = new LogicWho { Kind = LogicWhoKind.Person, Id = Guid.NewGuid() } },
            Writes(heartbeat.Id, 400),
            Push(new LogicWho { StandInUserId = inactive }));
        d = d with
        {
            Trigger = d.Trigger with { Scope = d.Trigger.Scope with { HostIds = [Guid.NewGuid()] } },
            Conditions = [new LogicCondition { Kind = LogicConditionKind.Sensor, SensorId = Guid.NewGuid(), State = LogicSensorState.Ok }],
        };
        using var response = await editor.PostJsonAsync("/api/v1/logic", Request(d, "two\nlines"));
        var body = await response.Content.ReadAsStringAsync();
        var fields = await FieldsAsync(response);
        CollectionAssert.IsSubsetOf(new[]
        {
            "name", "definition.trigger.scope.sensorIds", "definition.trigger.scope.hostIds", "definition.conditions[0].sensorId", "definition.actions[0].boardIds",
            "definition.actions[1].who.id", "definition.actions[1].who.standInGroupId", "definition.actions[2].checklistId", "definition.actions[2].who.id",
            "definition.actions[3].sensorId", "definition.actions[4].who.standInUserId",
        }, fields.ToList(), body);
        StringAssert.Contains(body, "No such responsibility.");
        StringAssert.Contains(body, "is archived.");
        StringAssert.Contains(body, "Simple sensors only");
        StringAssert.Contains(body, "deactivated");
        // The field errors come before the rights: the editor sees what to fix first.
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);

        using var description = await editor.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id]), new string('n', 101), description: new string('d', 1001)));
        CollectionAssert.IsSubsetOf(new[] { "name", "description" }, (await FieldsAsync(description)).ToList());
        using var placeholder = await editor.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id], "4x1", Push() with { Title = "{sensr}" })));
        CollectionAssert.IsSubsetOf(new[] { "definition.trigger.codes", "definition.actions[0].title" }, (await FieldsAsync(placeholder)).ToList());
        using var mode = await editor.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id]) with { WaitMinutes = 5, EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] },
            mode: LogicMode.EachTime));
        CollectionAssert.IsSubsetOf(new[] { "definition.waitMinutes", "definition.endActions" }, (await FieldsAsync(mode)).ToList());
    }

    [TestMethod]
    public async Task NamesAreUniqueRegardlessOfCaseAndLogicMaxLogicsHolds()
    {
        var logic = await data.CreateAsync(editor, Request(Definition([ups.Id]), V1.Unique("UPS alarm")));
        using var twin = await editor.PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id]), "  " + logic.Name.ToUpperInvariant() + " "));
        await RefusedAsync(twin, HttpStatusCode.Conflict, LogicErrors.DuplicateName);
        var next = await data.CreateAsync(editor, Request(Definition([ups.Id])));
        using var rename = await editor.PutJsonAsync($"/api/v1/logic/{next.Id}", Request(next.Definition, logic.Name.ToLowerInvariant()));
        await RefusedAsync(rename, HttpStatusCode.Conflict, LogicErrors.DuplicateName);

        using var capped = new TestApp(settings: new Dictionary<string, string?> { ["Logic:MaxLogics"] = "1" });
        using var full = await capped.Client(Roles.Admin).PostJsonAsync("/api/v1/logic", Request(Definition([ups.Id])));
        StringAssert.Contains((await RefusedAsync(full, HttpStatusCode.Conflict, LogicErrors.TooManyLogics)).GetProperty("detail").GetString(), "at most 1");
        using var copy = await capped.Client(Roles.Admin).PostAsync($"/api/v1/logic/{logic.Id}/duplicate", null);
        await RefusedAsync(copy, HttpStatusCode.Conflict, LogicErrors.TooManyLogics);
    }

    [TestMethod]
    public async Task ASaveFromAnOlderLoadIsAnEditConflict()
    {
        var logic = await data.CreateAsync(editor, Request(Definition([ups.Id])));
        var saved = await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(logic.Definition, logic.Name + " 2", updatedAt: logic.UpdatedAt)))
            .ReadAsync<LogicDetail>();
        Assert.IsTrue(saved.UpdatedAt > logic.UpdatedAt);
        using var stale = await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(logic.Definition, logic.Name + " 3", updatedAt: logic.UpdatedAt));
        var problem = await RefusedAsync(stale, HttpStatusCode.Conflict, LogicErrors.EditConflict);
        StringAssert.Contains(problem.GetProperty("detail").GetString(), "in the meantime");
        Assert.AreEqual(saved.UpdatedByName, problem.GetProperty("by").GetString());
        var unchanged = await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(saved.Definition, saved.Name, updatedAt: saved.UpdatedAt)))
            .ReadAsync<LogicDetail>();
        Assert.AreEqual(saved.UpdatedAt, unchanged.UpdatedAt, "nothing changed, nothing touched");
        await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(saved.Definition, saved.Name + " 4"))).ReadAsync<LogicDetail>();
    }

    /// <summary>§7.4: a cycle through pass through is refused on create, change and switching on, with its logics in order.</summary>
    [TestMethod]
    public async Task ACycleThroughPassThroughIsRefusedNamingItsLogics()
    {
        // A host of its own: other logics of this class cover the sensors of theirs.
        var lone = await data.HostAsync(admin);
        var a1 = await SensorAsync(admin, lone.Id);
        var a2 = await SensorAsync(admin, lone.Id);
        var combined = await data.CreateAsync(admin, Request(Definition([a1.Id], null, Writes(a2.Id, 400)), V1.Unique("Internet combined"), enabled: true));
        var downName = V1.Unique("Internet down");
        using var loop = await admin.PostJsonAsync("/api/v1/logic", Request(Definition([a2.Id], "400", Writes(a1.Id, 470)), downName, enabled: true));
        var problem = await RefusedAsync(loop, HttpStatusCode.Conflict, LogicErrors.Cycle);
        StringAssert.StartsWith(problem.GetProperty("detail").GetString(), $"Would loop: {downName} → {combined.Name} → {downName}");
        CollectionAssert.AreEqual(new[] { downName, combined.Name, downName },
            problem.GetProperty("logics").EnumerateArray().Select(l => l.GetProperty("name").GetString()).ToArray());
        await data.CreateAsync(admin, Request(Definition([a2.Id], "401-499", Writes(a1.Id, 470)), downName, enabled: true));
        await data.CreateAsync(admin, Request(Definition([a2.Id], "400", Writes(a1.Id, 470, passThrough: false)), enabled: true));
        var off = await data.CreateAsync(admin, Request(Definition([a2.Id], "400", Writes(a1.Id, 470)), enabled: false));
        using var on = await admin.PutJsonAsync($"/api/v1/logic/{off.Id}/enabled", new LogicEnabledRequest(true));
        StringAssert.Contains((await RefusedAsync(on, HttpStatusCode.Conflict, LogicErrors.Cycle)).GetProperty("detail").GetString(), combined.Name);
        using var changeOn = await admin.PutJsonAsync($"/api/v1/logic/{off.Id}", Request(off.Definition, off.Name, enabled: true));
        await RefusedAsync(changeOn, HttpStatusCode.Conflict, LogicErrors.Cycle);
        Assert.IsFalse((await (await admin.GetAsync($"/api/v1/logic/{off.Id}")).ReadAsync<LogicDetail>()).Enabled);

        var echo = V1.Unique("Echo");
        using var self = await admin.PostJsonAsync("/api/v1/logic", Request(Definition([a1.Id], null, Writes(a1.Id, 400)), echo, enabled: true));
        StringAssert.StartsWith((await RefusedAsync(self, HttpStatusCode.Conflict, LogicErrors.Cycle)).GetProperty("detail").GetString(), $"Would loop: {echo} → {echo}");

        var s1 = await SensorAsync(admin, lone.Id);
        var s2 = await SensorAsync(admin, lone.Id);
        var s3 = await SensorAsync(admin, lone.Id);
        var x = await data.CreateAsync(admin, Request(Definition([s1.Id], null, Writes(s2.Id, 400)), V1.Unique("X"), enabled: true));
        var y = await data.CreateAsync(admin, Request(Definition([s2.Id], "400", Writes(s3.Id, 400)), V1.Unique("Y"), enabled: true));
        var z = await data.CreateAsync(admin, Request(Definition([s3.Id]), V1.Unique("Z"), enabled: true));
        using var close = await admin.PutJsonAsync($"/api/v1/logic/{z.Id}", Request(Definition([s3.Id], null, Writes(s1.Id, 470)), z.Name, enabled: true));
        StringAssert.StartsWith((await RefusedAsync(close, HttpStatusCode.Conflict, LogicErrors.Cycle)).GetProperty("detail").GetString(),
            $"Would loop: {z.Name} → {x.Name} → {y.Name} → {z.Name}");
        var detail = await (await admin.GetAsync($"/api/v1/logic/{y.Id}")).ReadAsync<LogicDetail>();
        CollectionAssert.AreEqual(new[] { x.Id }, detail.ReactsTo.Select(b => b.Id).ToArray());
        CollectionAssert.AreEqual(new[] { z.Id }, detail.ReactedBy.Select(b => b.Id).ToArray());
        var closer = await data.CreateAsync(admin, Request(Definition([s3.Id], null, Writes(s1.Id, 470)), V1.Unique("W")));
        using var switchOn = await admin.PutJsonAsync($"/api/v1/logic/{closer.Id}/enabled", new LogicEnabledRequest(true));
        StringAssert.StartsWith((await RefusedAsync(switchOn, HttpStatusCode.Conflict, LogicErrors.Cycle)).GetProperty("detail").GetString(),
            $"Would loop: {closer.Name} → {x.Name} → {y.Name} → {closer.Name}");
        // Off, the circle doesn't count: switching X off opens it.
        await (await admin.PutJsonAsync($"/api/v1/logic/{x.Id}/enabled", new LogicEnabledRequest(false))).ReadAsync<LogicDetail>();
        Assert.IsTrue((await (await admin.PutJsonAsync($"/api/v1/logic/{closer.Id}/enabled", new LogicEnabledRequest(true))).ReadAsync<LogicDetail>()).Enabled);
        foreach (var id in data.Logics.ToList())
        {
            using var _ = await admin.PutJsonAsync($"/api/v1/logic/{id}/enabled", new LogicEnabledRequest(false));
        }
    }

    [TestMethod]
    public async Task TheReferencesAreRewrittenOnEverySave()
    {
        var board = await data.BoardAsync();
        var group = await data.GroupAsync();
        var logic = await data.CreateAsync(admin, Request(Definition([ups.Id], null,
            new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [board], BoardKind = BoardMessageKind.Alert, Seconds = 60 })));
        async Task<List<(LogicReferenceKind, Guid)>> RefsAsync()
        {
            await using var db = app.NewDb();
            return (await db.LogicReferences.AsNoTracking().Where(r => r.LogicId == logic.Id).ToListAsync()).Select(r => (r.Kind, r.TargetId)).OrderBy(r => r.Kind).ToList();
        }
        CollectionAssert.AreEqual(new[] { (LogicReferenceKind.Sensor, ups.Id), (LogicReferenceKind.Board, board) }, await RefsAsync());
        var d = Definition([uplink.Id], null, Push(new LogicWho { Kind = LogicWhoKind.Group, Id = group, StandInUserId = TestUsers.User }));
        d = d with { Trigger = d.Trigger with { Scope = d.Trigger.Scope with { HostIds = [other.Id], ExcludeSensorIds = [ups.Id] } } };
        await (await admin.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(d, logic.Name))).ReadAsync<LogicDetail>();
        CollectionAssert.AreEquivalent(new[]
        {
            (LogicReferenceKind.Sensor, uplink.Id), (LogicReferenceKind.Sensor, ups.Id), (LogicReferenceKind.Host, other.Id), (LogicReferenceKind.Group, group),
            (LogicReferenceKind.User, TestUsers.User),
        }, await RefsAsync());
    }

    [TestMethod]
    public async Task TheListAndTheDetailNameReferencesCountRunsAndSayProblems()
    {
        var off = await data.BoardAsync(messages: false);
        var dark = await data.BoardAsync(enabled: false);
        var gone = await SensorAsync(admin, host.Id);
        var d = Definition([ups.Id, gone.Id], null,
            new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [off, dark], BoardKind = BoardMessageKind.Alert, Seconds = 60 },
            new LogicAction { Kind = LogicActionKind.Address, Address = "pushover://uQiRzpo4DXghDmr9QzzfQu27cmVRsG" });
        var logic = await data.CreateAsync(admin, Request(d));
        using (var deleted = await admin.DeleteAsync($"/api/v1/sensors/{gone.Id}"))
        {
            Assert.IsTrue(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        }
        var now = Second(DateTime.UtcNow);
        var open = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Open, now.AddMinutes(-10));
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Throttled, now.AddMinutes(-30));
        await data.RunAsync(logic.Id, uplink.Id, host.Id, LogicRunState.Done, now.AddHours(-2));
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddHours(-30));
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddMinutes(-1), test: true);

        var row = (await (await viewer.GetAsync("/api/v1/logic")).ReadAsync<List<LogicListItem>>()).Single(l => l.Id == logic.Id);
        Assert.AreEqual((1, 3), (row.OpenNow, row.Runs24h), "open now and the last 24 hours, tests aside");
        Assert.AreEqual((open, LogicRunState.Open, now.AddMinutes(-10)), (row.LastRun!.Id, row.LastRun.State, row.LastRun.At));
        var names = row.Names.ToDictionary(n => n.Id);
        Assert.AreEqual((ups.Name, host.Name, true), (names[ups.Id].Name, names[ups.Id].Detail, names[ups.Id].Exists));
        Assert.AreEqual((LogicRunItems.Deleted, false), (names[gone.Id].Name, names[gone.Id].Exists));
        Assert.AreEqual(LogicQueries.MessagesOff, names[off].Detail);
        Assert.AreEqual(LogicQueries.SwitchedOff, names[dark].Detail);
        Assert.AreEqual(4, row.Problems.Count, string.Join(" | ", row.Problems));
        Assert.IsTrue(row.Problems.Any(p => p == "Uses a sensor that was deleted."));
        Assert.IsTrue(row.Problems.Any(p => p.Contains("doesn't show messages", StringComparison.Ordinal)));
        Assert.IsTrue(row.Problems.Any(p => p.EndsWith("is switched off.", StringComparison.Ordinal)));
        Assert.IsTrue(row.Problems.Any(p => p.StartsWith("Throttled in the last hour", StringComparison.Ordinal)));
        Assert.AreEqual("pushover://…", row.Definition.Actions[1].Address, "masked without Logic: Edit");
        Assert.AreEqual("pushover://uQiRzpo4DXghDmr9QzzfQu27cmVRsG",
            (await (await editor.GetAsync($"/api/v1/logic/{logic.Id}")).ReadAsync<LogicDetail>()).Definition.Actions[1].Address);
        var detail = await (await viewer.GetAsync($"/api/v1/logic/{logic.Id}")).ReadAsync<LogicDetail>();
        Assert.AreEqual("pushover://…", detail.Definition.Actions[1].Address);
        Assert.AreEqual((row.OpenNow, row.Runs24h, row.Problems.Count), (detail.OpenNow, detail.Runs24h, detail.Problems.Count));
        Assert.AreEqual(0, detail.ReactsTo.Count + detail.ReactedBy.Count);

        // Neighbours through pass through, off ones too (§7.4, §8.2), on a host of their own.
        var lone = await data.HostAsync(admin);
        var s1 = await SensorAsync(admin, lone.Id);
        var s2 = await SensorAsync(admin, lone.Id);
        var writer = await data.CreateAsync(admin, Request(Definition([s1.Id], null, Writes(s2.Id, 400))));
        var reader = await data.CreateAsync(admin, Request(Definition([s2.Id], "400-499")));
        var w = await (await viewer.GetAsync($"/api/v1/logic/{writer.Id}")).ReadAsync<LogicDetail>();
        var r = await (await viewer.GetAsync($"/api/v1/logic/{reader.Id}")).ReadAsync<LogicDetail>();
        CollectionAssert.AreEqual(new[] { reader.Id }, w.ReactedBy.Select(b => b.Id).ToArray());
        Assert.AreEqual(0, w.ReactsTo.Count);
        CollectionAssert.AreEqual(new[] { writer.Id }, r.ReactsTo.Select(b => b.Id).ToArray());
        Assert.IsFalse(r.ReactsTo[0].Enabled);
    }

    [TestMethod]
    public async Task TheRunsAreFilteredPagedAndExportedAsCsv()
    {
        var logic = await data.CreateAsync(admin, Request(Definition([ups.Id, uplink.Id])));
        var now = Second(DateTime.UtcNow);
        var steps = new[] { new LogicStepResult { Index = 0, Kind = LogicActionKind.Pushover, Outcome = LogicStepOutcome.Done, Detail = "the fallback: Anna is off today", At = now } };
        var newest = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddMinutes(-5), message: "=cmd, \"quoted\"", steps: steps);
        var middle = await data.RunAsync(logic.Id, uplink.Id, host.Id, LogicRunState.NotMet, now.AddHours(-1));
        var oldest = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Ended, now.AddHours(-3));
        var test = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddMinutes(-2), test: true);

        async Task<Paged<LogicRunItem>> RunsAsync(string query) => await (await viewer.GetAsync($"/api/v1/logic/runs?logicId={logic.Id}{query}")).ReadAsync<Paged<LogicRunItem>>();
        CollectionAssert.AreEqual(new[] { newest, middle, oldest }, (await RunsAsync("")).Items.Select(r => r.Id).ToArray(), "newest first, no tests");
        CollectionAssert.AreEqual(new[] { test, newest, middle, oldest }, (await RunsAsync("&tests=true")).Items.Select(r => r.Id).ToArray());
        CollectionAssert.AreEqual(new[] { middle }, (await RunsAsync($"&sensorId={uplink.Id}")).Items.Select(r => r.Id).ToArray());
        CollectionAssert.AreEqual(new[] { middle, oldest }, (await RunsAsync("&states=NotMet&states=Ended")).Items.Select(r => r.Id).ToArray());
        var from = Uri.EscapeDataString(now.AddHours(-2).ToString("O"));
        var to = Uri.EscapeDataString(now.AddMinutes(-5).ToString("O"));
        CollectionAssert.AreEqual(new[] { middle }, (await RunsAsync($"&from={from}&to={to}")).Items.Select(r => r.Id).ToArray(), "from inclusive, to exclusive");
        var page = await RunsAsync("&pageSize=2&page=2");
        Assert.AreEqual((3, 2, 2), (page.TotalCount, page.Page, page.PageSize));
        CollectionAssert.AreEqual(new[] { oldest }, page.Items.Select(r => r.Id).ToArray());

        var one = await (await viewer.GetAsync($"/api/v1/logic/runs/{newest}")).ReadAsync<LogicRunItem>();
        Assert.AreEqual((logic.Name, ups.Name, host.Name, 471), (one.LogicName, one.SensorName, one.HostName, one.EventCode));
        Assert.AreEqual("the fallback: Anna is off today", one.Steps.Single().Detail);
        CollectionAssert.AreEqual(new[] { logic.Id }, one.Chain.Select(c => c.Id).ToArray());
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/logic/runs/{Guid.NewGuid()}")).StatusCode);

        using var csv = await viewer.GetAsync($"/api/v1/logic/runs/export.csv?logicId={logic.Id}");
        Assert.AreEqual(HttpStatusCode.OK, csv.StatusCode);
        Assert.AreEqual("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var lines = (await csv.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries).SelectMany(l => l.Split('\n'))
            .Where(l => l.Length > 0).ToList();
        StringAssert.StartsWith(lines[0], "Started,Logic,Host,Sensor,Code,Message,State,Detail");
        Assert.AreEqual(4, lines.Count, string.Join("\n", lines));
        StringAssert.Contains(lines[1], "\"'=cmd, \"\"quoted\"\"\"", "a formula is defused and quotes doubled");
        StringAssert.Contains(lines[1], "a Pushover: Done (the fallback: Anna is off today)");
        StringAssert.Contains(lines[3], "Ended");
    }

    [TestMethod]
    public async Task SwitchingOffEndsTheOpenRunsWithoutTheirEndActions()
    {
        var logic = await data.CreateAsync(admin, Request(Definition([ups.Id, uplink.Id]) with { EndActions = [Push(new LogicWho { Kind = LogicWhoKind.Same })] },
            enabled: true));
        var now = Second(DateTime.UtcNow);
        var open = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Open, now.AddMinutes(-20));
        var waiting = await data.RunAsync(logic.Id, uplink.Id, host.Id, LogicRunState.Waiting, now.AddMinutes(-2));
        var done = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddHours(-2));
        var off = await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}/enabled", new LogicEnabledRequest(false))).ReadAsync<LogicDetail>();
        Assert.IsFalse(off.Enabled);
        Assert.AreEqual(0, off.OpenNow);
        await using var db = app.NewDb();
        var runs = await db.LogicRuns.AsNoTracking().Where(r => r.LogicId == logic.Id).ToDictionaryAsync(r => r.Id);
        foreach (var id in new[] { open, waiting })
        {
            Assert.AreEqual((LogicRunState.Ended, LogicService.SwitchedOff, (DateTime?)null), (runs[id].State, runs[id].Detail, runs[id].DueAt));
            Assert.IsNotNull(runs[id].EndedAt);
            Assert.AreEqual("[]", runs[id].EndSteps.Replace(" ", ""), "no end actions");
        }
        Assert.AreEqual(LogicRunState.Done, runs[done].State);
        var entry = await db.AuditLog.AsNoTracking().Where(e => e.TargetId == logic.Id.ToString() && e.EventType == AuditEvents.LogicSwitched).SingleAsync();
        Assert.AreEqual(AuditCategory.Logic, entry.Category);
        StringAssert.Contains(entry.Detail, "switched off, 2 open runs ended");
        // Off already: nothing changes, the entry says so.
        var again = await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}/enabled", new LogicEnabledRequest(false))).ReadAsync<LogicDetail>();
        Assert.AreEqual(off.UpdatedAt, again.UpdatedAt);
    }

    [TestMethod]
    public async Task ReorderTakesEveryLogicOnce()
    {
        await data.CreateAsync(editor, Request(Definition([ups.Id])));
        await data.CreateAsync(editor, Request(Definition([ups.Id])));
        var ids = (await (await viewer.GetAsync("/api/v1/logic")).ReadAsync<List<LogicListItem>>()).Select(l => l.Id).ToList();
        var reversed = Enumerable.Reverse(ids).ToList();
        using (var order = await editor.PutJsonAsync("/api/v1/logic/order", new LogicOrderRequest(reversed)))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, order.StatusCode, await order.Content.ReadAsStringAsync());
        }
        var list = await (await viewer.GetAsync("/api/v1/logic")).ReadAsync<List<LogicListItem>>();
        CollectionAssert.AreEqual(reversed, list.Select(l => l.Id).ToList());
        CollectionAssert.AreEqual(Enumerable.Range(0, reversed.Count).ToList(), list.Select(l => l.Position).ToList());
        using var missing = await editor.PutJsonAsync("/api/v1/logic/order", new LogicOrderRequest(reversed.Skip(1).ToList()));
        CollectionAssert.Contains((await FieldsAsync(missing)).ToList(), "ids");
        using var twice = await editor.PutJsonAsync("/api/v1/logic/order", new LogicOrderRequest([.. reversed, reversed[0]]));
        await FieldsAsync(twice);
        using var unknown = await editor.PutJsonAsync("/api/v1/logic/order", new LogicOrderRequest([.. reversed.Skip(1), Guid.NewGuid()]));
        await FieldsAsync(unknown);
        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AsNoTracking().AnyAsync(e => e.EventType == AuditEvents.LogicsReordered && e.Detail!.StartsWith("Logics reordered: ")));
    }

    [TestMethod]
    public async Task ADuplicateIsAnOffCopyWithAFreeNameAndDeletingTakesTheRuns()
    {
        var board = await data.BoardAsync();
        var name = V1.Unique("UPS alarm");
        var logic = await data.CreateAsync(admin, Request(Definition([ups.Id], "471",
            new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [board], BoardKind = BoardMessageKind.Alert, Seconds = 60 }), name, enabled: true,
            description: "The cellar."));
        async Task<LogicDetail> CopyAsync(HttpClient client)
        {
            using var response = await client.PostAsync($"/api/v1/logic/{logic.Id}/duplicate", null);
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
            var copy = await response.ReadAsync<LogicDetail>();
            data.Logics.Add(copy.Id);
            return copy;
        }
        var copy = await CopyAsync(admin);
        Assert.AreEqual((name + " (copy)", false, "The cellar.", "471"), (copy.Name, copy.Enabled, copy.Description, copy.Definition.Trigger.Codes));
        CollectionAssert.AreEquivalent(logic.Names.Select(n => n.Id).ToList(), copy.Names.Select(n => n.Id).ToList());
        Assert.AreEqual(name + " (copy 2)", (await CopyAsync(admin)).Name);
        using (var refused = await editor.PostAsync($"/api/v1/logic/{logic.Id}/duplicate", null))
        {
            await RefusedAsync(refused, HttpStatusCode.Forbidden, LogicErrors.ActionRight);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await editor.PostAsync($"/api/v1/logic/{Guid.NewGuid()}/duplicate", null)).StatusCode);

        var now = Second(DateTime.UtcNow);
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Open, now.AddMinutes(-3));
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, now.AddHours(-1));
        using (var deleted = await editor.DeleteAsync($"/api/v1/logic/{logic.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode, await deleted.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/logic/{logic.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await editor.DeleteAsync($"/api/v1/logic/{logic.Id}")).StatusCode);
        await using var db = app.NewDb();
        Assert.AreEqual(0, await db.LogicRuns.CountAsync(r => r.LogicId == logic.Id), "the runs go with it");
        Assert.AreEqual(0, await db.LogicReferences.CountAsync(r => r.LogicId == logic.Id));
        Assert.AreEqual(1, await db.LogicReferences.CountAsync(r => r.LogicId == copy.Id && r.Kind == LogicReferenceKind.Board), "the copy's stay");
        var entries = await db.AuditLog.AsNoTracking().Where(e => e.Subjects.Contains(logic.Id)).OrderBy(e => e.CreatedAt).ToListAsync();
        CollectionAssert.IsSubsetOf(new[] { AuditEvents.LogicCreated, AuditEvents.LogicDuplicated, AuditEvents.LogicDeleted }, entries.Select(e => e.EventType).ToList());
        Assert.IsTrue(entries.All(e => e.Category == AuditCategory.Logic));
        var done = entries.Where(e => e.Outcome == AuditOutcome.Succeeded).ToList();
        StringAssert.Contains(done.Single(e => e.EventType == AuditEvents.LogicDeleted).Detail, "deleted with 2 runs, 1 of them open");
        StringAssert.Contains(done.First(e => e.EventType == AuditEvents.LogicDuplicated).Detail, $"as a copy of {name}, off");
    }

    /// <summary>§8.1: the templates, their blanks filled with this test's objects, save.</summary>
    [TestMethod]
    public async Task EveryTemplateWithItsBlanksFilledSaves()
    {
        var templates = await (await viewer.GetAsync("/api/v1/logic/templates")).ReadAsync<List<LogicTemplate>>();
        CollectionAssert.AreEqual(LogicTemplates.All.Select(t => t.Key).ToList(), templates.Select(t => t.Key).ToList());
        var sensors = new[] { ups.Id, uplink.Id };
        var next = 0;
        var objects = new Dictionary<LogicReferenceKind, Guid>
        {
            [LogicReferenceKind.Host] = host.Id, [LogicReferenceKind.Board] = await data.BoardAsync(), [LogicReferenceKind.Group] = await data.GroupAsync(),
            [LogicReferenceKind.Responsibility] = await data.ResponsibilityAsync(), [LogicReferenceKind.Checklist] = await data.ChecklistAsync(),
            [LogicReferenceKind.User] = TestUsers.User,
        };
        foreach (var t in templates)
        {
            var d = Fill(t.Definition, kind => kind == LogicReferenceKind.Sensor ? sensors[next++ % 2] : objects[kind]);
            var saved = await data.CreateAsync(admin, Request(d, V1.Unique(t.Name[..Math.Min(30, t.Name.Length)]), mode: t.Mode));
            Assert.IsTrue(saved.Names.All(n => n.Exists), t.Key);
        }
        using var blank = await admin.PostJsonAsync("/api/v1/logic", Request(templates[0].Definition, mode: templates[0].Mode));
        CollectionAssert.IsSubsetOf(new[] { "definition.trigger.scope.sensorIds", "definition.actions[0].boardIds" }, (await FieldsAsync(blank)).ToList());
    }

    [TestMethod]
    public async Task UsedByNamesTheLogicsAndTheOpenRuns()
    {
        var board = await data.BoardAsync();
        var d = Definition([ups.Id], null, new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [board], BoardKind = BoardMessageKind.Alert, Seconds = 60 });
        d = d with { Trigger = d.Trigger with { Scope = d.Trigger.Scope with { HostIds = [other.Id] } } };
        var logic = await data.CreateAsync(admin, Request(d));
        var run = await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Open, Second(DateTime.UtcNow).AddMinutes(-7));
        await data.RunAsync(logic.Id, ups.Id, host.Id, LogicRunState.Done, Second(DateTime.UtcNow).AddHours(-1));
        async Task<LogicUsedBy> UsedByAsync(string kind, Guid id) =>
            await (await viewer.GetAsync($"/api/v1/logic/used-by?kind={kind}&id={id}")).ReadAsync<LogicUsedBy>();
        var sensor = await UsedByAsync("Sensor", ups.Id);
        CollectionAssert.Contains(sensor.Logics.Select(l => l.Id).ToList(), logic.Id);
        var chip = sensor.Open.Single(o => o.LogicId == logic.Id);
        Assert.AreEqual((run, logic.Name, ups.Id), (chip.RunId, chip.LogicName, chip.SensorId));
        var ofHost = await UsedByAsync("Host", host.Id);
        Assert.IsFalse(ofHost.Logics.Any(l => l.Id == logic.Id), "the host itself isn't named");
        Assert.AreEqual(run, ofHost.Open.Single(o => o.LogicId == logic.Id).RunId, "an open run on one of its sensors");
        var named = await UsedByAsync("Host", other.Id);
        Assert.AreEqual((true, 0), (named.Logics.Any(l => l.Id == logic.Id), named.Open.Count(o => o.LogicId == logic.Id)));
        CollectionAssert.AreEqual(new[] { logic.Id }, (await UsedByAsync("Board", board)).Logics.Select(l => l.Id).ToArray());
        Assert.AreEqual(0, (await UsedByAsync("Checklist", Guid.NewGuid())).Logics.Count);
    }

    [TestMethod]
    public async Task EachChangeIsInTheAuditWithTheLogicAsItsTarget()
    {
        var logic = await data.CreateAsync(editor, Request(Definition([ups.Id]), V1.Unique("Audited")));
        await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}", Request(Definition([ups.Id], "471"), logic.Name + " 2"))).ReadAsync<LogicDetail>();
        await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}/enabled", new LogicEnabledRequest(true))).ReadAsync<LogicDetail>();
        await (await editor.PutJsonAsync($"/api/v1/logic/{logic.Id}/enabled", new LogicEnabledRequest(false))).ReadAsync<LogicDetail>();
        await using var db = app.NewDb();
        var entries = await db.AuditLog.AsNoTracking().Where(e => e.TargetId == logic.Id.ToString()).OrderBy(e => e.CreatedAt).ToListAsync();
        CollectionAssert.AreEqual(new[] { AuditEvents.LogicCreated, AuditEvents.LogicChanged, AuditEvents.LogicSwitched, AuditEvents.LogicSwitched },
            entries.Select(e => e.EventType).ToArray());
        Assert.IsTrue(entries.All(e => e.Category == AuditCategory.Logic && e.TargetType == AuditTargets.Logic));
        StringAssert.Contains(entries[0].Detail, "created, off: while it lasts on not OK: a Pushover");
        StringAssert.Contains(entries[1].Detail, $"renamed {logic.Name} 2; now: while it lasts on 471");
        StringAssert.Contains(entries[2].Detail, "switched on");
        StringAssert.Contains(entries[1].Changes, "Definition", "the definition's change, from the audited entity");
    }
}
