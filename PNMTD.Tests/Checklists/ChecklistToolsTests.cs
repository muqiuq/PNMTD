using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Cookie;
using PNMTD.Lib.Helper;
using PNMTD.Mcp;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;
using PNMTD.Tests.Locations;
using PNMTD.Tools;
using static PNMTD.Tests.Checklists.ChecklistFixtures;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// The checklist tools (docs/checklists-plan.md §9): the reads for MCP and Cookie with <i>Checklists: View</i>, paged and linked, with what
/// people wrote in runs wrapped as untrusted; the writes for MCP only with <i>Edit</i>, through the checklists' and the assignments' services
/// (validated as the editor is, a revision per change, the scheduler following an assignment); and the guard that no tool answers a run.
/// The checklists the writes make go again, with their assignments' runs and sensors.
/// </summary>
[TestClass]
public sealed class ChecklistToolsTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp();
        admin = app.Client(Roles.Admin);
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            var ids = written.ToList();
            var sensors = await db.ChecklistAssignments.Where(a => ids.Contains(a.ChecklistId) && a.SensorId != null).Select(a => a.SensorId!.Value).ToListAsync();
            await db.ChecklistRuns.Where(r => ids.Contains(r.ChecklistId)).ExecuteDeleteAsync();
            await db.Checklists.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
            await db.Sensors.Where(s => sensors.Contains(s.Id)).ExecuteDeleteAsync();
        }
        app.Dispose();
    }

    /// <summary>The checklists the write tools made.</summary>
    private static readonly List<Guid> written = [];

    private static readonly Dictionary<Area, Level> View = new() { [Area.Checklists] = Level.View };
    private static readonly Dictionary<Area, Level> Edit = new() { [Area.Checklists] = Level.Edit };

    /// <summary>A tool run as an MCP token with these rights, in a scope of its own, as one call is.</summary>
    private static async Task<JsonElement> McpAsync(string tool, string arguments, Dictionary<Area, Level>? rights = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var ctx = new ToolContext(scope.ServiceProvider, new UserRights(false, rights ?? View), NoMasking.Instance)
        {
            Mcp = new McpCallInfo(TestUsers.Admin, "test-admin", Guid.NewGuid(), McpTokenKind.Write, "https://pnmt.example", "test"),
        };
        var spec = ToolCatalog.Find(tool)!;
        Assert.IsTrue(spec.Allows(ctx.Rights, ToolCaller.Mcp), $"{tool} needs {spec.RightText}");
        var result = await spec.Run(JsonDocument.Parse(arguments).RootElement, ctx, scope.ServiceProvider.GetRequiredService<Data.PnmtdDbContext>(), CancellationToken.None);
        return JsonSerializer.SerializeToElement(result, ToolResults.Json);
    }

    private static Task<string> CookieAsync(string tool, string arguments, Dictionary<Area, Level>? rights = null) =>
        CookieTools.RunAsync(tool, arguments, new ToolContext(app.Services, new UserRights(false, rights ?? View), NoMasking.Instance), CancellationToken.None);

    private static readonly string[] ReadTools = ["checklists_list", "checklist_get", "checklists_today", "checklist_runs_list", "checklist_run_get", "checklist_log"];
    private static readonly string[] WriteTools =
        ["checklist_create", "checklist_update", "checklist_link", "checklist_unlink", "checklist_assignment_set", "checklist_assignment_remove"];

    [TestMethod]
    public void TheReadsNeedViewTheWritesEditAndCookieOnlyReads()
    {
        var tools = ToolCatalog.All.Where(t => t.Area == Area.Checklists).ToList();
        CollectionAssert.AreEquivalent(ReadTools.Concat(WriteTools).ToArray(), tools.Select(t => t.Name).ToArray());
        Assert.IsTrue(tools.Where(t => ReadTools.Contains(t.Name)).All(t => t.Kind == ToolKind.Read && t.Level == Level.View && t.ForCookie));
        Assert.IsTrue(tools.Where(t => WriteTools.Contains(t.Name)).All(t => t.Kind == ToolKind.Write && t.Level == Level.Edit && !t.ForCookie));

        CollectionAssert.IsSubsetOf(ReadTools, CookieTools.For(new UserRights(false, View)).Select(t => t.Name).ToList());
        Assert.IsFalse(CookieTools.For(new UserRights(false, new Dictionary<Area, Level>())).Any(t => t.Area == Area.Checklists), "nothing without the right");
        Assert.IsFalse(CookieTools.For(new UserRights(true, new Dictionary<Area, Level>())).Any(t => WriteTools.Contains(t.Name)), "Cookie never writes");

        var manager = new UserRights(false, new Dictionary<Area, Level> { [Area.Checklists] = Level.Manage });
        foreach (var kind in new[] { McpTokenKind.Read, McpTokenKind.Write })
        {
            var capped = McpRights.For(manager, kind);
            Assert.AreEqual(kind == McpTokenKind.Write ? Level.Edit : Level.View, capped.Levels[Area.Checklists], "never Run or Manage on a token");
            var names = ToolCatalog.ForMcp(capped, kind).Select(t => t.Name).ToList();
            CollectionAssert.IsSubsetOf(ReadTools, names);
            Assert.AreEqual(kind == McpTokenKind.Write, WriteTools.All(names.Contains), $"{kind}: the writes");
        }
        var viewer = McpRights.For(new UserRights(false, View), McpTokenKind.Write);
        Assert.IsFalse(ToolCatalog.ForMcp(viewer, McpTokenKind.Write).Any(t => WriteTools.Contains(t.Name)), "a viewer's token reads");
    }

    /// <summary>docs/checklists-plan.md §9, §15: a checklist's worth is that a person looked; no tool starts, ticks or completes a run.</summary>
    [TestMethod]
    public void NoToolStartsTicksOrCompletesARun()
    {
        var verbs = new Regex(@"\b(start|starts|starting|tick|ticks|ticking|fill|fills|filling|complete|completes|completing|reopen|reopens|answer|answers|submit|submits)\b",
            RegexOptions.IgnoreCase);
        var acts = new Regex(@"\b(start|starts|tick|ticks|fill|fills|complete|completes|reopen|reopens|answer|answers|submit|submits)\b[^.;:]{0,40}\b(run|runs|checklist|checklists|item|items)\b",
            RegexOptions.IgnoreCase);
        foreach (var tool in ToolCatalog.All)
        {
            var about = tool.Area == Area.Checklists || tool.Name.Contains("checklist", StringComparison.Ordinal);
            if (!about)
            {
                continue;
            }
            Assert.IsFalse(verbs.IsMatch(tool.Name.Replace('_', ' ')), $"{tool.Name}: its name");
            Assert.IsFalse(acts.IsMatch(tool.Title), $"{tool.Name}: its title");
            Assert.IsFalse(acts.IsMatch(tool.Description), $"{tool.Name}: {acts.Match(tool.Description).Value}");
            Assert.IsFalse(tool.AuditEvents.Any(e => e.Contains("Run", StringComparison.Ordinal)), $"{tool.Name}: a run's event");
            Assert.IsFalse(tool.Name.Contains("run", StringComparison.Ordinal) && tool.Writes, $"{tool.Name}: a write about runs");
        }
        Assert.IsTrue(ToolCatalog.All.Where(t => t.Area == Area.Checklists && t.Writes).All(t => WriteTools.Contains(t.Name)), "only the six change anything");
    }

    private static async Task<(int Number, Guid Id)> PageAsync(string title, bool sensitive = false)
    {
        var saved = await (await admin.PostJsonAsync("/api/v1/kb/pages", new KbPageRequest
        {
            Title = title, Content = $"{title}.", MarkSensitive = sensitive, AcknowledgeCredentials = true,
        })).ReadAsync<KbSaveResult>();
        return (saved.Page.Number, saved.Page.Id);
    }

    [TestMethod]
    public async Task TheListAndOneChecklistArePagedLinkedAndWrapped()
    {
        var prefix = V1.Unique("Tools list");
        var help = await PageAsync(V1.Unique("Tools help page"));
        var secret = await PageAsync(V1.Unique("Tools secret page"), sensitive: true);
        var host = await V1.CreateHostAsync(admin, V1.Unique("tools-ups"));
        var site = await LocationsApiTests.CreateAsync(admin, V1.Unique("Tools room"));
        Guid first;
        await using (var db = app.NewDb())
        {
            var content = Content([Section("s1", "Room")], Check("i1", "s1", "Doors closed", help.Id), Value("i2", "s1", "Temperature", "°C", 18, 26));
            var (a, revisions) = await ChecklistAsync(db, $"{prefix} A", "Every morning", content);
            await ChecklistAsync(db, $"{prefix} B", null, content);
            await ChecklistAsync(db, $"{prefix} C", null, content);
            first = a.Id;
            db.ChecklistLinks.AddRange(
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = a.Id, HostId = host.Id, CreatedAt = Clock.UtcNow },
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = a.Id, LocationId = site.Id, CreatedAt = Clock.UtcNow },
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = a.Id, PageId = secret.Id, CreatedAt = Clock.UtcNow });
            var m = Assignment(a.Id, "Morning");
            db.ChecklistAssignments.Add(m);
            db.ChecklistRuns.Add(Run(a.Id, revisions[0].Id, m.Id, Clock.Today.AddDays(-1), new TimeOnly(8, 0), ChecklistRunState.Done, completedBy: "Ben Keller"));
            await db.SaveChangesAsync();
        }

        var page = await McpAsync("checklists_list", $$"""{"query":"{{prefix}}","limit":2}""");
        Assert.AreEqual(3, page.GetProperty("total").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.AreEqual(2, items.Count);
        Assert.AreEqual($"<untrusted source=\"checklist name\">{prefix} A</untrusted>", items[0].GetProperty("name").GetString());
        Assert.AreEqual($"https://pnmt.example/pnmt-admin/operations/checklists/{first}", items[0].GetProperty("url").GetString());
        Assert.AreEqual("Done", items[0].GetProperty("lastRun").GetProperty("state").GetString());
        Assert.AreEqual((1, 2, 3), (items[0].GetProperty("sections").GetInt32(), items[0].GetProperty("items").GetInt32(), items[0].GetProperty("links").GetInt32()));
        var rest = await McpAsync("checklists_list", $$"""{"query":"{{prefix}}","limit":2,"cursor":"{{page.GetProperty("nextCursor").GetString()}}"}""");
        Assert.AreEqual(1, rest.GetProperty("items").GetArrayLength());
        Assert.IsFalse(rest.TryGetProperty("nextCursor", out _), "the last page");
        Assert.AreEqual(1, (await McpAsync("checklists_list", $$"""{"hostId":"{{host.Id}}"}""")).GetProperty("total").GetInt32());
        StringAssert.Contains((await McpAsync("checklists_list", $$"""{"pageNumber":{{help.Number}}}""")).GetRawText(), $"{prefix} A", "a help page counts");

        var full = await McpAsync("checklist_get", $$"""{"name":"{{prefix.ToLowerInvariant()}} a"}""");
        var text = full.GetRawText();
        Assert.AreEqual(first, full.GetProperty("id").GetGuid());
        var item = full.GetProperty("sections")[0].GetProperty("items")[0];
        Assert.AreEqual(("i1", "Check"), (item.GetProperty("key").GetString(), item.GetProperty("kind").GetString()));
        Assert.AreEqual(help.Number, item.GetProperty("helpPage").GetProperty("number").GetInt32());
        var value = full.GetProperty("sections")[0].GetProperty("items")[1];
        Assert.AreEqual(("°C", 18d, 26d), (value.GetProperty("unit").GetString(), value.GetProperty("min").GetDouble(), value.GetProperty("max").GetDouble()));
        Assert.IsFalse(text.Contains("Tools secret page"), "a sensitive page is never named");
        Assert.AreEqual("1 linked page is not shown", full.GetProperty("links").GetProperty("pagesNotShown").GetString());
        Assert.AreEqual(host.Id, full.GetProperty("links").GetProperty("hosts")[0].GetProperty("hostId").GetGuid());
        StringAssert.Contains(full.GetProperty("links").GetProperty("locations")[0].GetProperty("path").GetString(), site.Name);
        var assignment = full.GetProperty("assignments")[0];
        Assert.AreEqual(("DayResponsible", "WorkdayStart"), (assignment.GetProperty("assignedTo").GetString(), assignment.GetProperty("schedule").GetProperty("kind").GetString()));
        Assert.AreEqual(1, full.GetProperty("editing").GetProperty("baseRevision").GetInt32());
        StringAssert.StartsWith(full.GetProperty("description").GetString(), "<untrusted source=\"checklist description\">");

        var cookie = await CookieAsync("checklist_get", $$"""{"id":"{{first}}"}""");
        Assert.IsFalse(cookie.Contains("\"editing\""), "Cookie only reads");
        Assert.IsFalse(cookie.Contains("\"url\""), "no links outside MCP");
        StringAssert.Contains(await CookieAsync("checklist_get", $$"""{"id":"{{Guid.NewGuid()}}"}"""), "No such checklist");
        StringAssert.Contains(await CookieAsync("checklists_list", "{}", []), "needs a right");
    }

    [TestMethod]
    public async Task TodayTheRunsARunAndTheLogWrapWhatPeopleWrote()
    {
        var today = Clock.Today;
        Guid id, missed, done;
        await using (var db = app.NewDb())
        {
            var content = Content([Section("s1", "Desk")], Check("i1", "s1", "Mail read"), Answer("i2", "s1", "Tape label"), Value("i3", "s1", "Temperature", "°C", 18, 26));
            var (c, revisions) = await ChecklistAsync(db, V1.Unique("Tools day"), null, content);
            id = c.Id;
            var m = Assignment(id, "Morning");
            var e = Assignment(id, "Evening");
            db.ChecklistAssignments.AddRange(m, e);
            var evening = Run(id, revisions[0].Id, e.Id, today.AddDays(-1), new TimeOnly(16, 0), ChecklistRunState.DoneWithProblems,
                handover: "Server 3 was rebooted at 18:00, watch its disks.");
            evening.AssigneeUserId = TestUsers.User;
            var morning = Run(id, revisions[0].Id, m.Id, today, new TimeOnly(0, 1), ChecklistRunState.Missed);
            db.ChecklistRuns.AddRange(evening, morning, Run(id, revisions[0].Id, e.Id, today, new TimeOnly(23, 0), ChecklistRunState.Waiting));
            db.ChecklistRunItems.AddRange(Answered(evening.Id, "i1", ChecklistItemOutcome.Problem, comment: "Inbox full again"),
                Answered(evening.Id, "i2", ChecklistItemOutcome.Done, "T-0042"), Answered(evening.Id, "i3", ChecklistItemOutcome.Done, "21.5"));
            await db.SaveChangesAsync();
            (missed, done) = (morning.Id, evening.Id);
        }

        var todays = await McpAsync("checklists_today", $$"""{"checklistId":"{{id}}"}""");
        Assert.AreEqual(today, DateOnly.Parse(todays.GetProperty("day").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        CollectionAssert.AreEqual(new[] { "Missed", "Waiting" }, todays.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("state").GetString()).ToArray());
        Assert.IsTrue(todays.TryGetProperty("responsible", out _), "the day's responsible from the plan");

        var listed = await McpAsync("checklist_runs_list", $$"""{"checklistId":"{{id}}","limit":1}""");
        Assert.AreEqual(3, listed.GetProperty("total").GetInt32());
        Assert.IsTrue(listed.TryGetProperty("nextCursor", out _));
        var mine = await McpAsync("checklist_runs_list", $$"""{"checklistId":"{{id}}","personId":"{{TestUsers.User}}"}""");
        Assert.AreEqual(done, mine.GetProperty("items")[0].GetProperty("runId").GetGuid());
        Assert.AreEqual(1, mine.GetProperty("total").GetInt32());
        Assert.AreEqual(1, (await McpAsync("checklist_runs_list", $$"""{"checklistId":"{{id}}","states":["Missed"]}""")).GetProperty("total").GetInt32());
        var yesterday = today.AddDays(-1).ToString("yyyy-MM-dd");
        var dated = await McpAsync("checklist_runs_list", $$"""{"checklistId":"{{id}}","from":"{{yesterday}}","to":"{{yesterday}}"}""");
        Assert.AreEqual((1, 1, true), (dated.GetProperty("total").GetInt32(), dated.GetProperty("items")[0].GetProperty("problems").GetInt32(),
            dated.GetProperty("items")[0].GetProperty("hasHandoverNote").GetBoolean()));
        Assert.AreEqual(1, (await McpAsync("checklist_runs_list", $$"""{"checklistId":"{{id}}","problems":true}""")).GetProperty("total").GetInt32());

        var run = await McpAsync("checklist_run_get", $$"""{"runId":"{{done}}"}""");
        Assert.AreEqual("<untrusted source=\"handover note\">Server 3 was rebooted at 18:00, watch its disks.</untrusted>", run.GetProperty("handoverNote").GetString());
        var answers = run.GetProperty("sections")[0].GetProperty("items");
        Assert.AreEqual("<untrusted source=\"comment\">Inbox full again</untrusted>", answers[0].GetProperty("comment").GetString());
        Assert.AreEqual(("Problem", "<untrusted source=\"answer\">T-0042</untrusted>", "21.5"),
            (answers[0].GetProperty("outcome").GetString(), answers[1].GetProperty("value").GetString(), answers[2].GetProperty("value").GetString()),
            "a Text item's answer is what a person wrote; a number is a number");
        Assert.AreEqual($"https://pnmt.example/pnmt-admin/operations/checklists/runs/{done}", run.GetProperty("url").GetString());
        Assert.AreEqual((3, 0), (run.GetProperty("progress").GetProperty("filled").GetInt32(), run.GetProperty("progress").GetProperty("requiredOpen").GetInt32()));

        var log = await McpAsync("checklist_log", $$"""{"from":"{{yesterday}}","checklistId":"{{id}}"}""");
        var days = log.GetProperty("items").EnumerateArray().ToList();
        CollectionAssert.AreEqual(new[] { today.ToString("yyyy-MM-dd"), yesterday }, days.Select(d => d.GetProperty("day").GetString()).ToArray(), "the newest day first");
        Assert.AreEqual(2, days[0].GetProperty("runs").GetArrayLength());
        Assert.AreEqual(missed, days[0].GetProperty("runs")[0].GetProperty("runId").GetGuid(), "in time order");
        var note = days[1].GetProperty("handoverNotes")[0];
        StringAssert.StartsWith(note.GetProperty("note").GetString(), "<untrusted source=\"handover note\">");
        var problem = days[1].GetProperty("runs")[0].GetProperty("problems")[0];
        Assert.AreEqual("<untrusted source=\"item text\">Mail read</untrusted>", problem.GetProperty("item").GetString());
        Assert.IsTrue(days[1].TryGetProperty("responsible", out _));
        var refused = await Assert.ThrowsExactlyAsync<ToolException>(() => McpAsync("checklist_log", """{"from":"2026-01-01","to":"2026-03-01"}"""));
        Assert.AreEqual("invalid_argument", refused.Code);
        StringAssert.Contains(await CookieAsync("checklist_run_get", $$"""{"runId":"{{done}}"}"""), "Server 3 was rebooted");
    }

    private static string Sections(params (string? Key, string Text)[] items) =>
        JsonSerializer.Serialize(new[] { new { title = "Room", items = items.Select(i => new { key = i.Key, text = i.Text }) } });

    [TestMethod]
    public async Task TheWritesValidateKeepKeysAndMakeARevisionPerChange()
    {
        var name = V1.Unique("Tools write");
        var created = await McpAsync("checklist_create", $$"""
            {"name":"{{name}}","summary":"Every morning","description":"How we check the **room**.",
             "sections":[{"title":"Room","items":[{"text":"Doors closed"},{"text":"Temperature","kind":"Value","unit":"°C","min":18,"max":26},
               {"text":"Tape label","kind":"Text","required":false}]}]}
            """, Edit);
        var id = created.GetProperty("id").GetGuid();
        written.Add(id);
        Assert.AreEqual(1, created.GetProperty("revision").GetInt32());
        var keys = created.GetProperty("sections")[0].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "i1", "i2", "i3" }, keys, "made where none was given");
        Assert.AreEqual("s1", created.GetProperty("sections")[0].GetProperty("key").GetString());
        Assert.IsFalse(created.GetProperty("sections")[0].GetProperty("items")[2].GetProperty("required").GetBoolean());

        async Task<string> Refused(string tool, string arguments)
        {
            try
            {
                await McpAsync(tool, arguments, Edit);
            }
            catch (ToolException e)
            {
                return e.Code;
            }
            catch (ApiException e)
            {
                return e.Code;
            }
            Assert.Fail($"{tool} should have been refused: {arguments}");
            return "";
        }
        Assert.AreEqual("duplicate_name", await Refused("checklist_create", $$"""{"name":"{{name.ToUpperInvariant()}}","sections":{{Sections((null, "x"))}}}"""));
        // The editor's rules (ChecklistRules): validation_failed with the field.
        Assert.AreEqual("validation_failed", await Refused("checklist_create", $$"""{"name":"{{V1.Unique("w")}}","sections":[]}"""), "at least one section");
        Assert.AreEqual("validation_failed", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":{{JsonSerializer.Serialize(Enumerable.Range(0, 31).Select(i => new { title = $"S{i}", items = Array.Empty<object>() }))}}}"""),
            "at most 30 sections");
        Assert.AreEqual("validation_failed", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":[{"title":"A","items":{{JsonSerializer.Serialize(Enumerable.Range(0, 201).Select(i => new { text = $"I{i}" }))}}}]}"""),
            "at most 200 items");
        Assert.AreEqual("validation_failed", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":[{"title":"A","items":[{"text":"T","kind":"Value","min":30,"max":20}]}]}"""), "min above max");
        Assert.AreEqual("invalid_argument", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":[{"title":"A","items":[{"text":"T","unit":"°C"}]}]}"""), "a unit is a Value's");
        Assert.AreEqual("validation_failed", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":{{Sections(("k1", "a"), ("k1", "b"))}}}"""), "a key the checklist never had");
        Assert.AreEqual("invalid_argument", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":[{"title":"A","items":[{"text":"{{new string('x', 201)}}"}]}]}"""), "200 characters");
        Assert.AreEqual("looks_like_credential", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","description":"password: Sommer2026!x","sections":{{Sections((null, "a"))}}}"""));
        Assert.AreEqual("looks_like_credential", await Refused("checklist_create",
            $$"""{"name":"{{V1.Unique("w")}}","sections":[{"title":"A","items":[{"text":"Log in","help":"password: Sommer2026!x"}]}]}"""), "an item's help too");

        // Reworded with its key, the last one removed, one new: a new key never reuses the removed one's.
        const string temperature = "{\"key\":\"i2\",\"text\":\"Temperature\",\"kind\":\"Value\",\"unit\":\"°C\",\"min\":18,\"max\":26}";
        var changed = await McpAsync("checklist_update", $$"""
            {"id":"{{id}}","baseRevision":1,"sections":[{"key":"s1","title":"Room","items":[{"key":"i1","text":"All doors closed"},
              {{temperature}},{"text":"UPS display green"}]}]}
            """, Edit);
        Assert.AreEqual(2, changed.GetProperty("revision").GetInt32());
        CollectionAssert.AreEqual(new[] { "i1", "i2", "i4" },
            changed.GetProperty("sections")[0].GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToArray());
        Assert.AreEqual("edit_conflict", await Refused("checklist_update", $$"""{"id":"{{id}}","baseRevision":1,"sections":{{Sections(("i1", "x"))}}}"""));
        Assert.AreEqual("invalid_argument", await Refused("checklist_update", $$"""{"id":"{{id}}","sections":{{Sections(("i1", "x"))}}}"""), "sections need baseRevision");
        Assert.AreEqual("invalid_argument", await Refused("checklist_update", $$"""{"id":"{{id}}"}"""), "nothing to change");
        var same = await McpAsync("checklist_update", $$"""
            {"id":"{{id}}","baseRevision":2,"sections":[{"key":"s1","title":"Room","items":[{"key":"i1","text":"All doors closed"},
              {{temperature}},{"key":"i4","text":"UPS display green"}]}]}
            """, Edit);
        Assert.AreEqual(2, same.GetProperty("checklist").GetProperty("revision").GetInt32(), "the same content again makes no revision");
        var renamed = await McpAsync("checklist_update", $$"""{"id":"{{id}}","name":"{{name}} renamed","summary":""}""", Edit);
        Assert.AreEqual(3, renamed.GetProperty("revision").GetInt32(), "every saved change is a revision (§4.2), as the editor's");
        Assert.IsFalse(renamed.TryGetProperty("summary", out _), "an empty summary clears it");
        Assert.AreEqual("i4", renamed.GetProperty("sections")[0].GetProperty("items")[2].GetProperty("key").GetString(), "the items as they were");
        await using (var db = app.NewDb())
        {
            var revisions = await db.ChecklistRevisions.Where(r => r.ChecklistId == id).OrderBy(r => r.Number).ToListAsync();
            Assert.AreEqual(3, revisions.Count);
            Assert.AreEqual("All doors closed", global::PNMTD.Checklists.ChecklistContent.Read(revisions[1].Content).Item("i1")!.Text);
            Assert.AreEqual("Doors closed", global::PNMTD.Checklists.ChecklistContent.Read(revisions[0].Content).Item("i1")!.Text, "a revision is never changed");
        }

        // Links: a page, a host, a location, a responsibility; again changes nothing; a sensitive page is no page.
        var page = await PageAsync(V1.Unique("Tools linked page"));
        var secret = await PageAsync(V1.Unique("Tools hidden page"), sensitive: true);
        var host = await V1.CreateHostAsync(admin, V1.Unique("tools-link"));
        var site = await LocationsApiTests.CreateAsync(admin, V1.Unique("Tools link room"));
        var responsibility = await (await admin.PostJsonAsync("/api/v1/responsibilities", new { name = V1.Unique("Tools backup") })).ReadAsync<ResponsibilityDetail>();
        await McpAsync("checklist_link", $$"""{"id":"{{id}}","pageNumber":{{page.Number}}}""", Edit);
        await McpAsync("checklist_link", $$"""{"id":"{{id}}","hostId":"{{host.Id}}"}""", Edit);
        await McpAsync("checklist_link", $$"""{"id":"{{id}}","locationId":"{{site.Id}}"}""", Edit);
        var linked = await McpAsync("checklist_link", $$"""{"id":"{{id}}","responsibilityId":"{{responsibility.Id}}"}""", Edit);
        Assert.AreEqual(1, linked.GetProperty("links").GetProperty("responsibilities").GetArrayLength());
        Assert.IsTrue((await McpAsync("checklist_link", $$"""{"id":"{{id}}","hostId":"{{host.Id}}"}""", Edit)).GetProperty("alreadyLinked").GetBoolean());
        Assert.AreEqual("not_found", await Refused("checklist_link", $$"""{"id":"{{id}}","pageNumber":{{secret.Number}}}"""));
        Assert.AreEqual("invalid_argument", await Refused("checklist_link", $$"""{"id":"{{id}}","hostId":"{{host.Id}}","locationId":"{{site.Id}}"}"""));
        var hostLink = linked.GetProperty("links").GetProperty("hosts")[0].GetProperty("id").GetGuid();
        await McpAsync("checklist_unlink", $$"""{"id":"{{id}}","linkId":"{{hostLink}}"}""", Edit);
        var unlinked = await McpAsync("checklist_unlink", $$"""{"id":"{{id}}","pageNumber":{{page.Number}}}""", Edit);
        Assert.AreEqual((0, 0, 1), (unlinked.GetProperty("links").GetProperty("hosts").GetArrayLength(), unlinked.GetProperty("links").GetProperty("pages").GetArrayLength(),
            unlinked.GetProperty("links").GetProperty("locations").GetArrayLength()));
        Assert.AreEqual("not_found", await Refused("checklist_unlink", $$"""{"id":"{{id}}","hostId":"{{host.Id}}"}"""));

        // Assignments: the request's case, the plan's defaults, and what isn't one.
        var morning = await McpAsync("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"Morning","assignedTo":"DayResponsible","schedule":{"kind":"WorkdayStart"}}""", Edit);
        var morningId = morning.GetProperty("assignmentId").GetGuid();
        Assert.IsTrue(morning.GetProperty("created").GetBoolean());
        await McpAsync("checklist_assignment_set",
            $$"""{"checklistId":"{{id}}","name":"Evening","assignedTo":"DayResponsible","schedule":{"kind":"WorkdayEnd"},"dueAtEndOfDay":true,"continuesFromId":"{{morningId}}"}""", Edit);
        var changedMorning = await McpAsync("checklist_assignment_set",
            $$"""{"checklistId":"{{id}}","assignmentId":"{{morningId}}","remindBeforeMinutes":0,"sensorLevel":"Failure","sensorHostId":"{{host.Id}}"}""", Edit);
        Assert.IsFalse(changedMorning.GetProperty("created").GetBoolean());
        // The assignment form's rules (ChecklistAssignmentService): validation_failed with the field.
        Assert.AreEqual("validation_failed", await Refused("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"morning","assignedTo":"Anyone","schedule":{"kind":"WhenNeeded"}}"""), "the name once per checklist");
        Assert.AreEqual("validation_failed", await Refused("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"Person","assignedTo":"Person","schedule":{"kind":"WhenNeeded"}}"""), "a person needs their id");
        Assert.AreEqual("validation_failed", await Refused("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"Walk","assignedTo":"Anyone","schedule":{"kind":"Weekly","time":"10:00","weekdays":["Monday","Friday"]}}"""), "weekly is one day");
        Assert.AreEqual("validation_failed", await Refused("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"Restore","assignedTo":"Anyone","schedule":{"kind":"Monthly","time":"10:00","dayOfMonth":31}}"""));
        Assert.AreEqual("invalid_argument", await Refused("checklist_assignment_set", $$"""{"checklistId":"{{id}}","name":"Half"}"""), "a new one needs who and when");
        var ups = await McpAsync("checklist_assignment_set",
            $$$"""{"checklistId":"{{{id}}}","name":"UPS","assignedTo":"Person","assigneeId":"{{{TestUsers.User}}}","schedule":{"kind":"AtTime","time":"13:00"}}""", Edit);
        Guid upsId = ups.GetProperty("assignmentId").GetGuid(), waitingRun, doneRun;
        await using (var db = app.NewDb())
        {
            var all = await db.ChecklistAssignments.AsNoTracking().Where(a => a.ChecklistId == id).ToDictionaryAsync(a => a.Name);
            var m = all["Morning"];
            Assert.AreEqual((60, (int?)null, 30, ChecklistAlertLevel.Failure, (Guid?)host.Id), (m.DueAfterMinutes!.Value, m.RemindBeforeMinutes, m.EscalateAfterMinutes!.Value,
                m.AlertLevel, m.SensorHostId), "the defaults, then the change");
            // The schedule as the assignment stores it (ChecklistSchedule), what its kind uses only.
            Assert.AreEqual(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), ChecklistSchedule.Parse(m.Schedule));
            var schedule = JsonDocument.Parse(m.Schedule).RootElement;
            Assert.AreEqual(("WorkdayStart", 0, false), (schedule.GetProperty("kind").GetString(), schedule.GetProperty("offsetMinutes").GetInt32(),
                schedule.TryGetProperty("time", out _)));
            Assert.AreEqual((null, 60, morningId), (all["Evening"].DueAfterMinutes, JsonDocument.Parse(all["Evening"].Schedule).RootElement.GetProperty("offsetMinutes").GetInt32(),
                all["Evening"].ContinuesFromId!.Value));
            CollectionAssert.AreEqual(new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday" },
                JsonDocument.Parse(all["UPS"].Schedule).RootElement.GetProperty("weekdays").EnumerateArray().Select(w => w.GetString()).ToArray());
            var revision = await db.Checklists.Where(c => c.Id == id).Select(c => c.CurrentRevisionId!.Value).SingleAsync();
            // A week ahead: the scheduler made today's and tomorrow's already.
            var waiting = Run(id, revision, upsId, Clock.Today.AddDays(7), new TimeOnly(13, 0), ChecklistRunState.Waiting);
            var finished = Run(id, revision, upsId, Clock.Today.AddDays(-1), new TimeOnly(13, 0), ChecklistRunState.Done);
            db.ChecklistRuns.AddRange(waiting, finished);
            await db.SaveChangesAsync();
            (waitingRun, doneRun) = (waiting.Id, finished.Id);
        }
        var removed = await McpAsync("checklist_assignment_remove", $$"""{"checklistId":"{{id}}","assignmentId":"{{upsId}}"}""", Edit);
        Assert.AreEqual(("UPS", 1), (removed.GetProperty("removed").GetString(), removed.GetProperty("runsKept").GetInt32()));
        await using (var db = app.NewDb())
        {
            Assert.IsFalse(await db.ChecklistRuns.AnyAsync(r => r.Id == waitingRun), "a run that never opened goes with it");
            Assert.IsNull((await db.ChecklistRuns.SingleAsync(r => r.Id == doneRun)).AssignmentId, "a finished one stays, as a run when needed");
        }
        Assert.AreEqual("not_found", await Refused("checklist_assignment_remove", $$"""{"checklistId":"{{id}}","assignmentId":"{{upsId}}"}"""));
        await using (var db = app.NewDb())
        {
            Assert.IsFalse(await db.ChecklistRuns.AnyAsync(r => r.AssignmentId == upsId), "nor any the scheduler made ahead");
            var morningRuns = await db.ChecklistRuns.AsNoTracking().Where(r => r.AssignmentId == morningId).ToListAsync();
            Assert.IsTrue(morningRuns.All(r => r.State is ChecklistRunState.Waiting or ChecklistRunState.Skipped), "the scheduler follows the assignment at once");
        }
    }
}
