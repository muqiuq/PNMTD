using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// Checklists (docs/checklists-plan.md §4, §10, §12): the rights, saving with revisions and their changes, keys kept across revisions,
/// an open run keeping its revision, duplicating, importing a page's task list, archiving and deleting, the links and the panels.
/// </summary>
[TestClass]
public sealed class ChecklistsApiTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static HttpClient editor = null!;
    private static HttpClient runner = null!;
    private static HttpClient viewer = null!;
    private static readonly List<Guid> Created = [];
    private static readonly List<Guid> Pages = [];

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp();
        admin = app.Client(Roles.Admin);
        editor = app.ClientWithRights("Checklists:Edit,KnowledgeBase:View");
        runner = app.ClientWithRights("Checklists:Run");
        viewer = app.ClientWithRights("Checklists:View");
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await ChecklistTestData.DeleteAsync(db, Created);
            await db.KbPages.Where(p => Pages.Contains(p.Id)).ExecuteDeleteAsync();
        }
        app.Dispose();
    }

    private static async Task<KbPageDetail> PageAsync(string content, string? title = null)
    {
        var page = (await (await admin.PostJsonAsync("/api/v1/kb/pages", new KbPageRequest { Title = title ?? V1.Unique("Patch day"), Content = content }))
            .ReadAsync<KbSaveResult>()).Page;
        Pages.Add(page.Id);
        return page;
    }

    [TestMethod]
    public async Task ViewReadsEditChangesManageArchivesAndNoFormerRoleHoldsTheArea()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created, description: "Every morning, **before nine**.");
        Assert.AreEqual(1, c.RevisionNumber);
        Assert.AreEqual(2, c.Sections.Count);
        Assert.AreEqual(ChecklistItemKind.Value, c.Sections[1].Items[0].Kind);
        Assert.AreEqual(26m, c.Sections[1].Items[0].Max);
        Assert.IsTrue(c.Sections[0].Items[0].Required, "required by default");
        Assert.IsFalse(c.Sections[0].Items[0].NotApplicableAllowed, "N/A off by default");

        var list = await (await viewer.GetAsync("/api/v1/checklists")).ReadAsync<List<ChecklistListItem>>();
        var row = list.Single(x => x.Id == c.Id);
        Assert.AreEqual((2, 5), (row.Sections, row.Items));
        Assert.IsTrue((await (await viewer.GetAsync($"/api/v1/checklists?q={Uri.EscapeDataString("tape label")}")).ReadAsync<List<ChecklistListItem>>())
            .Any(x => x.Id == c.Id), "the search finds an item's text");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.PostJsonAsync("/api/v1/checklists", new { name = V1.Unique("x") })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await editor.PostJsonAsync($"/api/v1/checklists/{c.Id}/archive", new { archived = true })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.Client(Roles.User).GetAsync("/api/v1/checklists")).StatusCode, "no former role holds the new area");

        using var duplicate = await editor.PostJsonAsync("/api/v1/checklists", new { name = c.Name.ToUpperInvariant(), sections = ChecklistTestData.Sections });
        Assert.AreEqual(ChecklistErrors.DuplicateName, await V1.CodeOf(duplicate));

        var manager = app.ClientWithRights("Checklists:Manage");
        var archived = await (await manager.PostJsonAsync($"/api/v1/checklists/{c.Id}/archive", new { archived = true })).ReadAsync<ChecklistDetail>();
        Assert.IsNotNull(archived.ArchivedAt);
        Assert.IsFalse((await (await viewer.GetAsync("/api/v1/checklists")).ReadAsync<List<ChecklistListItem>>()).Any(x => x.Id == c.Id));
        Assert.IsTrue((await (await viewer.GetAsync("/api/v1/checklists?archived=true")).ReadAsync<List<ChecklistListItem>>()).Any(x => x.Id == c.Id));
        using var start = await runner.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { });
        Assert.AreEqual(ChecklistErrors.Archived, await V1.CodeOf(start), "hidden from Start (§4.3)");
        await manager.PostJsonAsync($"/api/v1/checklists/{c.Id}/archive", new { archived = false });

        await using var db = app.NewDb();
        var entries = await db.AuditLog.AsNoTracking().Where(e => e.TargetId == c.Id.ToString()).OrderBy(e => e.CreatedAt).ToListAsync();
        CollectionAssert.IsSubsetOf(new[] { AuditEvents.ChecklistCreated, AuditEvents.ChecklistArchived, AuditEvents.ChecklistUnarchived },
            entries.Select(e => e.EventType).ToList());
        Assert.IsTrue(entries.All(e => e.Category == AuditCategory.Checklists));
    }

    [TestMethod]
    public async Task ASaveMakesARevisionWithItsChangesKeysStayAndAnOpenRunKeepsItsRevision()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created);
        var run = await (await runner.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { })).ReadAsync<ChecklistRunDetail>();
        var dashboard = ChecklistTestData.Key(c, "Dashboard all green");
        var temperature = ChecklistTestData.Key(c, "Temperature");

        // Reworded, a range changed, one removed, one added, the sections swapped.
        var sections = ChecklistTestData.Requests(c, i => i.Text switch
        {
            "Dashboard all green" => ChecklistTestData.Request(i) with { Text = "Dashboard: nothing red" },
            "Temperature" => ChecklistTestData.Request(i) with { Max = 27 },
            "Tape label" => null,
            _ => ChecklistTestData.Request(i),
        });
        sections[0] = sections[0] with { Items = [.. sections[0].Items!, new ChecklistItemRequest(null, "Tickets triaged", null, null, null, null, null, null, null, null, null)] };
        sections.Reverse();
        using var save = await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}", new ChecklistRequest(c.Name, null, "", null, null, sections, c.RevisionNumber));
        var saved = await save.ReadAsync<ChecklistDetail>();
        Assert.AreEqual(2, saved.RevisionNumber);
        Assert.AreEqual("Server room", saved.Sections[0].Title);
        Assert.AreEqual(dashboard, ChecklistTestData.Key(saved, "Dashboard: nothing red"), "a reworded item keeps its key (§4.2)");
        Assert.AreEqual(temperature, ChecklistTestData.Key(saved, "Temperature"));
        var added = ChecklistTestData.Key(saved, "Tickets triaged");
        Assert.IsFalse(c.Sections.SelectMany(s => s.Items).Any(i => i.Key == added), "a new item gets a key of its own");

        var revisions = await (await viewer.GetAsync($"/api/v1/checklists/{c.Id}/revisions")).ReadAsync<Paged<ChecklistRevisionItem>>();
        Assert.AreEqual(2, revisions.TotalCount);
        var changes = revisions.Items[0].Changes;
        Assert.IsTrue(revisions.Items[0].Current);
        foreach (var kind in new[] { ChecklistChangeKind.ItemReworded, ChecklistChangeKind.ItemChanged, ChecklistChangeKind.ItemRemoved, ChecklistChangeKind.ItemAdded,
                     ChecklistChangeKind.SectionMoved })
        {
            Assert.IsTrue(changes.Any(x => x.Kind == kind), $"{kind}: {string.Join("; ", changes.Select(x => x.Text))}");
        }
        Assert.IsFalse(changes.Any(x => x.Kind == ChecklistChangeKind.ItemMoved), "items of a section moved as a whole don't move: " + string.Join("; ", changes.Select(x => x.Text)));
        Assert.AreEqual(1, revisions.Items[1].Runs);
        Assert.AreEqual(0, revisions.Items[1].Changes.Count);

        // The open run still asks what it asked; a new one asks the new revision.
        var open = await (await runner.GetAsync($"/api/v1/checklists/runs/{run.Id}")).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(1, open.RevisionNumber);
        Assert.AreEqual(2, open.CurrentRevisionNumber);
        Assert.IsNotNull(ChecklistTestData.Item(open, "Tape label"));
        Assert.IsTrue(open.Sections[0].Items.Any(i => i.Text == "Dashboard all green"));
        var next = await (await runner.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(2, next.RevisionNumber);
        Assert.IsTrue(next.Sections.SelectMany(s => s.Items).Any(i => i.Text == "Tickets triaged"));

        // From the old revision: someone saved in between.
        using var stale = await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}", new ChecklistRequest(c.Name, "x", "", null, null, sections, 1));
        Assert.AreEqual("edit_conflict", await V1.CodeOf(stale));
        // A key the checklist never had is refused; a removed one can come back.
        var invented = ChecklistTestData.Requests(saved);
        invented[0] = invented[0] with { Items = [.. invented[0].Items!, new ChecklistItemRequest("zz9", "Made up", null, null, null, null, null, null, null, null, null)] };
        Assert.AreEqual(HttpStatusCode.BadRequest, (await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}", new ChecklistRequest(c.Name, null, "", null, null, invented))).StatusCode);
        var back = ChecklistTestData.Requests(saved);
        var tape = c.Sections.SelectMany(s => s.Items).Single(i => i.Text == "Tape label");
        back[0] = back[0] with { Items = [.. back[0].Items!, ChecklistTestData.Request(tape)] };
        var restored = await (await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}", new ChecklistRequest(c.Name, null, "", null, null, back))).ReadAsync<ChecklistDetail>();
        Assert.AreEqual(tape.Key, ChecklistTestData.Key(restored, "Tape label"));

        // Nothing changed: no revision.
        var same = await (await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}", new ChecklistRequest(c.Name, null, "", null, null, ChecklistTestData.Requests(restored),
            restored.RevisionNumber))).ReadAsync<ChecklistDetail>();
        Assert.AreEqual(restored.RevisionNumber, same.RevisionNumber);
    }

    [TestMethod]
    public async Task TheLimitsAndTheFieldsOfEachKindAreChecked()
    {
        async Task<HttpStatusCode> Create(object sections) =>
            (await editor.PostJsonAsync("/api/v1/checklists", new { name = V1.Unique("Limits"), sections })).StatusCode;
        Assert.AreEqual(HttpStatusCode.BadRequest, await Create(Array.Empty<object>()), "at least one section");
        Assert.AreEqual(HttpStatusCode.BadRequest, await Create(Enumerable.Range(0, 31).Select(i => new { title = $"S{i}" }).ToArray()), "at most 30 sections");
        Assert.AreEqual(HttpStatusCode.BadRequest,
            await Create(new[] { new { title = "S", items = Enumerable.Range(0, 201).Select(i => new { text = $"I{i}" }).ToArray() } }), "at most 200 items");
        Assert.AreEqual(HttpStatusCode.BadRequest, await Create(new[] { new { title = "S", items = new[] { new { text = new string('x', 201) } } } }));
        Assert.AreEqual(HttpStatusCode.BadRequest,
            await Create(new[] { new { title = "S", items = new object[] { new { text = "T", kind = "Value", min = 30, max = 20 } } } }), "min after max");
        Assert.AreEqual(HttpStatusCode.BadRequest,
            await Create(new[] { new { title = "S", items = new object[] { new { text = "T", helpPageId = Guid.NewGuid() } } } }), "no such help page");

        // A unit and a range only for Value items.
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[] { new { title = "S", items = new object[] { new { text = "Check", unit = "°C", min = 1 } } } });
        Assert.AreEqual((null, null), (c.Sections[0].Items[0].Unit, c.Sections[0].Items[0].Min));
    }

    [TestMethod]
    public async Task DuplicateCopiesItemsAndLinksButNotRuns()
    {
        var host = await V1.CreateHostAsync(admin, V1.Unique("rack-a"));
        var c = await ChecklistTestData.CreateAsync(editor, Created);
        await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}/links", new { links = new[] { new { kind = "Host", id = host.Id } } });
        await runner.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { });
        using var response = await editor.PostJsonAsync($"/api/v1/checklists/{c.Id}/duplicate", new { });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode);
        var copy = await response.ReadAsync<ChecklistDetail>();
        Created.Add(copy.Id);
        Assert.AreEqual($"{c.Name} (copy)", copy.Name);
        Assert.AreEqual(5, copy.Sections.Sum(s => s.Items.Count));
        Assert.AreEqual(host.Id, copy.Links.Single().TargetId);
        Assert.AreEqual(0, copy.Runs);
        var again = await (await editor.PostJsonAsync($"/api/v1/checklists/{c.Id}/duplicate", new { })).ReadAsync<ChecklistDetail>();
        Created.Add(again.Id);
        Assert.AreEqual($"{c.Name} (copy) (2)", again.Name);
        await using var db = app.NewDb();
        await db.Hosts.Where(h => h.Id == host.Id).ExecuteDeleteAsync();
    }

    [TestMethod]
    public async Task ImportReadsHeadingsTaskListsAndNestedListsAndRefusesAPageWithout()
    {
        var page = await PageAsync("""
            Intro text that isn't a task.

            - [ ] Announce the window
            - [ ] Snapshot the VMs

            ## Linux

            Reboot one at a time.

            - [x] `apt full-upgrade` on web-01
              Watch the dashboard while it runs.
              - Ask in the channel first
            - Plain bullet
              - [ ] Nested under a plain bullet

            ## Notes

            Nothing to tick here.

            ## Windows

            - [ ] WSUS approves the month's updates
              - [ ] Reboot app-04
                - [ ] Reboot app-05
            """);
        using var response = await editor.PostJsonAsync("/api/v1/checklists/import", new { pageId = page.Id });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        var c = await response.ReadAsync<ChecklistDetail>();
        Created.Add(c.Id);
        Assert.AreEqual(page.Title, c.Name);
        CollectionAssert.AreEqual(new[] { ChecklistImport.DefaultSection, "Linux", "Windows" }, c.Sections.Select(s => s.Title).ToList(), "a heading without items is left out");
        CollectionAssert.AreEqual(new[] { "Announce the window", "Snapshot the VMs" }, c.Sections[0].Items.Select(i => i.Text).ToList());
        var linux = c.Sections[1];
        Assert.AreEqual("Reboot one at a time.", linux.Help);
        CollectionAssert.AreEqual(new[] { "apt full-upgrade on web-01 Watch the dashboard while it runs.", "Nested under a plain bullet" }, linux.Items.Select(i => i.Text).ToList());
        StringAssert.Contains(linux.Items[0].Help, "Ask in the channel first", "a plain nested list is the item's help");
        CollectionAssert.AreEqual(new[] { "WSUS approves the month's updates", "Reboot app-04", "Reboot app-05" }, c.Sections[2].Items.Select(i => i.Text).ToList(),
            "nested task items follow their parent");
        Assert.IsTrue(c.Sections.SelectMany(s => s.Items).All(i => i.Kind == ChecklistItemKind.Check && i.Required));
        Assert.AreEqual(page.Id, c.Links.Single(l => l.Kind == ChecklistLinkKind.Page).TargetId, "the page becomes a link");

        // Once more: the name is taken, so it gets a number.
        var second = await (await editor.PostJsonAsync("/api/v1/checklists/import", new { pageId = page.Id })).ReadAsync<ChecklistDetail>();
        Created.Add(second.Id);
        Assert.AreEqual($"{page.Title} (2)", second.Name);

        var none = await PageAsync("Just text.\n\n- a plain list\n- [not a task](https://example.com)");
        using var refused = await editor.PostJsonAsync("/api/v1/checklists/import", new { pageId = none.Id });
        Assert.AreEqual(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.AreEqual(ChecklistErrors.NoTaskList, await V1.CodeOf(refused));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Checklists:Edit").PostJsonAsync("/api/v1/checklists/import", new { pageId = page.Id })).StatusCode,
            "reading the page needs KnowledgeBase: View");
    }

    [TestMethod]
    public async Task LinksShowInThePanelsOfTheirObjectsWithTheirOwnRights()
    {
        var host = await V1.CreateHostAsync(admin, V1.Unique("ups-01"));
        var page = await PageAsync("x");
        var help = await PageAsync("How to read the thermometer.");
        var location = (await (await admin.PostJsonAsync("/api/v1/locations", new { name = V1.Unique("Server room") })).ReadAsync<JsonElement>()).GetProperty("id").GetGuid();
        var responsibility = await (await admin.PostJsonAsync("/api/v1/responsibilities", new { name = V1.Unique("Facilities") })).ReadAsync<ResponsibilityDetail>();
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[]
        {
            new { title = "Room", items = new object[] { new { text = "Thermometer", kind = "Value", helpPageId = help.Id } } },
        });
        var linked = await (await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}/links", new
        {
            links = new object[]
            {
                new { kind = "Host", id = host.Id }, new { kind = "Page", id = page.Id }, new { kind = "Location", id = location },
                new { kind = "Responsibility", id = responsibility.Id }, new { kind = "Host", id = host.Id },
            },
        })).ReadAsync<ChecklistDetail>();
        Assert.AreEqual(4, linked.Links.Count, "each object once");
        Assert.AreEqual(responsibility.Name, linked.Links.Single(l => l.Kind == ChecklistLinkKind.Responsibility).Name);
        Assert.AreEqual(help.Title, linked.Sections[0].Items[0].HelpPage?.Title);

        async Task<ChecklistLinked> Panel(HttpClient client, string query) => await (await client.GetAsync($"/api/v1/checklists/linked?{query}")).ReadAsync<ChecklistLinked>();
        var onHost = await Panel(app.ClientWithRights("Monitoring:View"), $"host={host.Id}");
        Assert.IsTrue(onHost.Items.Any(i => i.Id == c.Id && i.Linked));
        Assert.IsFalse(onHost.CanStart, "starting needs Checklists: Run");
        Assert.IsTrue((await Panel(app.ClientWithRights("Locations:View"), $"location={location}")).Items.Any(i => i.Id == c.Id));
        Assert.IsTrue((await Panel(app.ClientWithRights("Responsibilities:View"), $"responsibility={responsibility.Id}")).Items.Any(i => i.Id == c.Id));
        // The assignments that go to the responsibility (§4.4): on its page too, with their schedule.
        var assigned = Guid.NewGuid();
        await using (var adding = app.NewDb())
        {
            adding.ChecklistAssignments.Add(new ChecklistAssignmentEntity
            {
                Id = assigned, ChecklistId = c.Id, Name = "Facilities walk", Assignee = ChecklistAssignee.Responsibility, AssigneeId = responsibility.Id,
                Schedule = new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday]).ToJson(), CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            await adding.SaveChangesAsync();
        }
        var onResponsibility = await Panel(app.ClientWithRights("Responsibilities:View"), $"responsibility={responsibility.Id}");
        Assert.AreEqual((c.Id, "Facilities walk", "Mondays at 10:00"), onResponsibility.Assignments.Select(a => (a.ChecklistId, a.Name, a.ScheduleText)).Single());
        Assert.IsEmpty(onHost.Assignments, "a host's panel has none");
        var onHelp = await Panel(app.ClientWithRights("KnowledgeBase:View,Checklists:Edit"), $"page={help.Id}");
        Assert.IsTrue(onHelp.Items.Single(i => i.Id == c.Id) is { Linked: false, HelpPage: true }, "an item's help page shows it too");
        Assert.IsTrue(onHelp.CanImport && onHelp.CanStart, "Edit includes Run");
        Assert.IsTrue((await Panel(runner, $"page={page.Id}")) is { CanStart: true, CanImport: false });
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Locations:View").GetAsync($"/api/v1/checklists/linked?host={host.Id}")).StatusCode,
            "another object's right doesn't do");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/v1/checklists/linked?host={host.Id}&page={page.Id}")).StatusCode);

        // Unlinked again: an audit entry each way, with the objects as subjects.
        await editor.PutJsonAsync($"/api/v1/checklists/{c.Id}/links", new { links = new object[] { new { kind = "Page", id = page.Id } } });
        Assert.IsFalse((await Panel(viewer, $"host={host.Id}")).Items.Any(i => i.Id == c.Id));
        await using var db = app.NewDb();
        var events = await db.AuditLog.AsNoTracking().Where(e => e.TargetId == c.Id.ToString() && e.Subjects.Contains(host.Id)).Select(e => e.EventType).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { AuditEvents.ChecklistLinked, AuditEvents.ChecklistUnlinked }, events);
        // Archived, it leaves the panels.
        await admin.PostJsonAsync($"/api/v1/checklists/{c.Id}/archive", new { archived = true });
        Assert.IsFalse((await Panel(viewer, $"page={page.Id}")).Items.Any(i => i.Id == c.Id));
        await db.Hosts.Where(h => h.Id == host.Id).ExecuteDeleteAsync();
        await db.Locations.Where(l => l.Id == location).ExecuteDeleteAsync();
        await db.Responsibilities.Where(r => r.Id == responsibility.Id).ExecuteDeleteAsync();
    }

    [TestMethod]
    public async Task OnlyAChecklistWithoutRunsCanBeDeleted()
    {
        var manager = app.ClientWithRights("Checklists:Manage");
        var empty = await ChecklistTestData.CreateAsync(editor, Created);
        Assert.AreEqual(HttpStatusCode.NoContent, (await manager.DeleteAsync($"/api/v1/checklists/{empty.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/checklists/{empty.Id}")).StatusCode);

        var used = await ChecklistTestData.CreateAsync(editor, Created);
        await runner.PostJsonAsync($"/api/v1/checklists/{used.Id}/runs", new { });
        using var refused = await manager.DeleteAsync($"/api/v1/checklists/{used.Id}");
        Assert.AreEqual(ChecklistErrors.HasRuns, await V1.CodeOf(refused));
    }
}
