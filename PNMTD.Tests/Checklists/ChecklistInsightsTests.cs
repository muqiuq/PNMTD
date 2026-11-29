using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Boards;
using PNMTD.Checklists;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;
using PNMTD.Tests.Locations;
using static PNMTD.Tests.Checklists.ChecklistFixtures;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// A checklist's run calendar and its items' history (docs/checklists-plan.md §8.2), the board element <i>Checklists today</i> (§8.4), the
/// knowledge map's checklists and the global search's (§4.4): each from the runs and revisions as they are, and each within
/// <i>Checklists: View</i>.
/// </summary>
[TestClass]
public sealed class ChecklistInsightsTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static HttpClient viewer = null!;

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp();
        admin = app.Client(Roles.Admin);
        viewer = app.ClientWithRights("Checklists:View");
    }

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    private static readonly DateOnly March = new(2026, 3, 2);

    [TestMethod]
    public async Task TheCalendarHasARowPerAssignmentAndACellPerOccurrenceColouredByItsState()
    {
        Guid id, morning, evening, waiting;
        var runs = new Dictionary<string, Guid>();
        await using (var db = app.NewDb())
        {
            var (c, revisions) = await ChecklistAsync(db, V1.Unique("Calendar"), null, Content([Section("s1", "Room")], Check("i1", "s1", "Doors closed")));
            id = c.Id;
            var r = revisions[0].Id;
            // Evening made first: the rows still come in the order their runs open.
            var e = Assignment(id, "Evening", created: Clock.UtcNow.AddDays(-2));
            var m = Assignment(id, "Morning", created: Clock.UtcNow.AddDays(-1));
            var idle = Assignment(id, "Idle", enabled: false);
            var empty = Assignment(id, "Weekly walk");
            db.ChecklistAssignments.AddRange(e, m, idle, empty);
            (morning, evening) = (m.Id, e.Id);
            var seven = new TimeOnly(7, 30);
            var cases = new (string Name, Guid Assignment, int Day, TimeOnly At, ChecklistRunState State, bool Late)[]
            {
                ("done", m.Id, 0, seven, ChecklistRunState.Done, false),
                ("late", m.Id, 1, seven, ChecklistRunState.Done, true),
                ("problems", m.Id, 2, seven, ChecklistRunState.DoneWithProblems, false),
                ("missed", m.Id, 3, seven, ChecklistRunState.Missed, false),
                ("skipped", m.Id, 4, seven, ChecklistRunState.Skipped, false),
                ("waiting", m.Id, 5, seven, ChecklistRunState.Waiting, false),
                ("evening", e.Id, 0, new TimeOnly(16, 0), ChecklistRunState.InProgress, false),
                ("cancelled", e.Id, 1, new TimeOnly(16, 0), ChecklistRunState.Cancelled, false),
                ("outside", m.Id, 40, seven, ChecklistRunState.Done, false),
            };
            foreach (var (name, assignment, day, at, state, late) in cases)
            {
                var run = Run(id, r, assignment, March.AddDays(day), at, state, late);
                db.ChecklistRuns.Add(run);
                runs[name] = run.Id;
            }
            var needed = Run(id, r, null, March.AddDays(2), new TimeOnly(11, 0), ChecklistRunState.Done);
            db.ChecklistRuns.Add(needed);
            runs["needed"] = needed.Id;
            db.ChecklistRunItems.AddRange(Answered(runs["problems"], "i1", ChecklistItemOutcome.Problem, comment: "left open"),
                Answered(runs["done"], "i1", ChecklistItemOutcome.Done));
            await db.SaveChangesAsync();
            waiting = runs["waiting"];
        }

        var response = await viewer.GetAsync($"/api/v1/checklists/{id}/calendar?from=2026-03-01&to=2026-03-31");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        var calendar = await response.ReadAsync<ChecklistCalendar>();
        Assert.AreEqual((new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31)), (calendar.From, calendar.To));
        CollectionAssert.AreEqual(new[] { "Morning", "Evening", "Weekly walk", "When needed" }, calendar.Rows.Select(r => r.Name).ToArray(),
            "by the time their runs open; a disabled one without runs is left out; the runs when needed last");
        var rows = calendar.Rows.ToDictionary(r => r.Name);
        Assert.AreEqual(morning, rows["Morning"].AssignmentId);
        Assert.IsTrue(rows["When needed"].WhenNeeded);
        Assert.IsNull(rows["When needed"].AssignmentId);
        Assert.AreEqual(0, rows["Weekly walk"].Cells.Count);
        var tones = rows["Morning"].Cells.ToDictionary(c => c.RunId, c => c.Tone);
        Assert.AreEqual(6, tones.Count, "the run outside the range is left out");
        Assert.AreEqual(ChecklistRunTone.Done, tones[runs["done"]]);
        Assert.AreEqual(ChecklistRunTone.Attention, tones[runs["late"]], "late is amber");
        Assert.AreEqual(ChecklistRunTone.Attention, tones[runs["problems"]], "with problems is amber");
        Assert.AreEqual(ChecklistRunTone.Missed, tones[runs["missed"]]);
        Assert.AreEqual(ChecklistRunTone.Skipped, tones[runs["skipped"]]);
        Assert.AreEqual(ChecklistRunTone.Open, tones[waiting], "waiting is outlined");
        Assert.AreEqual(1, rows["Morning"].Cells.Single(c => c.RunId == runs["problems"]).Problems);
        CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(March.AddDays).ToArray(), rows["Morning"].Cells.Select(c => c.Date).ToArray(), "in date order");
        var eveningCells = rows["Evening"].Cells.ToDictionary(c => c.RunId);
        Assert.AreEqual(evening, rows["Evening"].AssignmentId);
        Assert.AreEqual(ChecklistRunTone.Open, eveningCells[runs["evening"]].Tone, "in progress is outlined");
        Assert.AreEqual(ChecklistRunTone.Skipped, eveningCells[runs["cancelled"]].Tone, "cancelled is grey");
        Assert.AreEqual(March.AddDays(2), rows["When needed"].Cells.Single().Date, "the day it started");

        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Monitoring:View").GetAsync($"/api/v1/checklists/{id}/calendar")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/checklists/{Guid.NewGuid()}/calendar")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/v1/checklists/{id}/calendar?from=2026-03-31&to=2026-03-01")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/v1/checklists/{id}/calendar?from=2024-01-01&to=2026-03-01")).StatusCode,
            "at most 400 days");
        var standard = await (await viewer.GetAsync($"/api/v1/checklists/{id}/calendar")).ReadAsync<ChecklistCalendar>();
        Assert.AreEqual(new DateOnly(Clock.Today.Year, Clock.Today.Month, 1).AddMonths(-2), standard.From, "this month and the two before it");
    }

    [TestMethod]
    public async Task AnItemsHistoryFollowsItsKeyAcrossRevisions()
    {
        Guid id;
        Guid[] run;
        await using (var db = app.NewDb())
        {
            var sections = new[] { Section("s1", "Server room") };
            var first = Content(sections, Value("i1", "s1", "Server room temperature", "°C", 18, 26), Check("i2", "s1", "Backups succeeded"),
                Answer("i3", "s1", "Tape label"));
            // Revision 2: the temperature reworded with a narrower range, the backups gone, a new item.
            var second = Content(sections, Value("i1", "s1", "Temperature at the rack", "°C", 18, 24), Answer("i3", "s1", "Tape label"),
                Check("i4", "s1", "UPS display green"));
            var (c, revisions) = await ChecklistAsync(db, V1.Unique("History"), null, first, second);
            id = c.Id;
            var a = Assignment(id, "Morning");
            db.ChecklistAssignments.Add(a);
            run =
            [
                .. new[]
                {
                    Run(id, revisions[0].Id, a.Id, March, new TimeOnly(8, 0), ChecklistRunState.Done),
                    Run(id, revisions[0].Id, a.Id, March.AddDays(1), new TimeOnly(8, 0), ChecklistRunState.DoneWithProblems),
                    Run(id, revisions[1].Id, a.Id, March.AddDays(2), new TimeOnly(8, 0), ChecklistRunState.Done),
                    Run(id, revisions[1].Id, a.Id, March.AddDays(3), new TimeOnly(8, 0), ChecklistRunState.Skipped),
                }.Select(r => { db.ChecklistRuns.Add(r); return r.Id; }),
            ];
            db.ChecklistRunItems.AddRange(
                Answered(run[0], "i1", ChecklistItemOutcome.Done, "21.5"), Answered(run[0], "i2", ChecklistItemOutcome.Done),
                Answered(run[0], "i3", ChecklistItemOutcome.Done, "T-0042"),
                Answered(run[1], "i1", ChecklistItemOutcome.Problem, "27", "the air conditioning is off"),
                Answered(run[1], "i2", ChecklistItemOutcome.Problem, comment: "the NAS job failed"),
                Answered(run[2], "i1", ChecklistItemOutcome.Done, "23,0"), Answered(run[2], "i4", ChecklistItemOutcome.Done));
            await db.SaveChangesAsync();
        }
        const string range = "from=2026-03-01&to=2026-03-31";

        var temperature = await (await viewer.GetAsync($"/api/v1/checklists/{id}/items/i1/history?{range}")).ReadAsync<ChecklistItemHistory>();
        Assert.AreEqual(("Temperature at the rack", ChecklistItemKind.Value, "°C", (decimal?)18, (decimal?)24, false), (temperature.Text, temperature.Kind, temperature.Unit, temperature.Min,
            temperature.Max, temperature.Removed), "as it is now");
        Assert.AreEqual("Server room", temperature.Section);
        CollectionAssert.AreEqual(run[..3], temperature.Points.Select(p => p.RunId).ToArray(), "the reworded item keeps its history; a skipped run is none");
        CollectionAssert.AreEqual(new decimal?[] { 21.5m, 27, 23 }, temperature.Points.Select(p => p.Number).ToArray(), "a comma reads as a decimal point");
        CollectionAssert.AreEqual(new[] { false, true, false }, temperature.Points.Select(p => p.OutOfRange).ToArray());
        CollectionAssert.AreEqual(new[] { "Server room temperature", "Server room temperature", "Temperature at the rack" },
            temperature.Points.Select(p => p.Text).ToArray(), "each as its revision asked it");
        CollectionAssert.AreEqual(new decimal?[] { 26, 26, 24 }, temperature.Points.Select(p => p.Max).ToArray(), "and with its range then");
        CollectionAssert.AreEqual(new[] { 1, 1, 2 }, temperature.Points.Select(p => p.Revision).ToArray());
        Assert.AreEqual("the air conditioning is off", temperature.Points[1].Comment);
        Assert.AreEqual("Morning", temperature.Points[0].Assignment);
        Assert.AreEqual(3, temperature.Total);

        var backups = await (await viewer.GetAsync($"/api/v1/checklists/{id}/items/i2/history?{range}")).ReadAsync<ChecklistItemHistory>();
        Assert.IsTrue(backups.Removed, "not in the current revision");
        Assert.AreEqual("Backups succeeded", backups.Text);
        CollectionAssert.AreEqual(new ChecklistItemOutcome?[] { ChecklistItemOutcome.Done, ChecklistItemOutcome.Problem }, backups.Points.Select(p => p.Outcome).ToArray(),
            "only the runs whose revision had it");
        Assert.IsNull(backups.Unit);

        var all = await (await viewer.GetAsync($"/api/v1/checklists/{id}/items/history?{range}")).ReadAsync<ChecklistItemHistories>();
        CollectionAssert.AreEqual(new[] { "i1", "i3", "i4" }, all.Items.Select(i => i.Key).ToArray(), "the current revision's items, in order");
        Assert.AreEqual("T-0042", all.Items[1].Points[0].Value);
        Assert.AreEqual(1, all.Items[2].Points.Count);

        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/checklists/{id}/items/nope/history")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Monitoring:View").GetAsync($"/api/v1/checklists/{id}/items/history")).StatusCode);
    }

    [TestMethod]
    public async Task ChecklistsTodayShowsTodaysOccurrencesOfWhatTheElementChose()
    {
        var today = Clock.Today;
        Guid chosen, other, morning;
        await using (var db = app.NewDb())
        {
            var content = Content([Section("s1", "Desk")], Check("i1", "s1", "Mail read"));
            var (c, revisions) = await ChecklistAsync(db, V1.Unique("Board day"), null, content);
            var (o, others) = await ChecklistAsync(db, V1.Unique("Board other"), null, content);
            (chosen, other) = (c.Id, o.Id);
            var m = Assignment(c.Id, "Morning");
            var e = Assignment(c.Id, "Evening");
            var x = Assignment(o.Id, "Noon");
            db.ChecklistAssignments.AddRange(m, e, x);
            morning = m.Id;
            var done = Run(c.Id, revisions[0].Id, m.Id, today, new TimeOnly(0, 5), ChecklistRunState.DoneWithProblems, completedBy: "Ben Keller");
            db.ChecklistRuns.AddRange(done,
                Run(c.Id, revisions[0].Id, e.Id, today, new TimeOnly(0, 10), ChecklistRunState.Waiting),
                Run(c.Id, revisions[0].Id, e.Id, today.AddDays(-1), new TimeOnly(0, 10), ChecklistRunState.Missed),
                Run(o.Id, others[0].Id, x.Id, today, new TimeOnly(0, 7), ChecklistRunState.Done));
            db.ChecklistRunItems.Add(Answered(done.Id, "i1", ChecklistItemOutcome.Problem, comment: "inbox full"));
            await db.SaveChangesAsync();
        }
        async Task<BoardElementData> BuildAsync(BoardElementSettings settings, UserRights? rights = null)
        {
            using var scope = app.Services.CreateScope();
            var element = BoardLayouts.NewElement(BoardElementType.ChecklistsToday) with { Settings = BoardLayouts.Normalize(BoardElementType.ChecklistsToday, settings) };
            var layout = BoardLayouts.New(1, false, false) is var l ? l with { Look = l.Look with { People = BoardPeople.Initials }, Columns = [new BoardColumn(1, [element])] } : null!;
            var view = await scope.ServiceProvider.GetRequiredService<BoardData>().BuildAsync("t", layout, rights, null, CancellationToken.None);
            return view.Elements.Single();
        }

        var data = await BuildAsync(new BoardElementSettings(ChecklistIds: [chosen]));
        Assert.AreEqual(BoardDataState.Ok, data.State, data.Message);
        var runs = data.ChecklistsToday!.Runs;
        Assert.AreEqual(today, data.ChecklistsToday.Day);
        CollectionAssert.AreEqual(new[] { "Morning", "Evening" }, runs.Select(r => r.Assignment).ToArray(), "today's only, in the order they open");
        Assert.AreEqual((ChecklistRunState.DoneWithProblems, ChecklistRunTone.Attention, 1), (runs[0].State, runs[0].Tone, runs[0].Problems));
        Assert.AreEqual(("AM", "BK"), (runs[0].AssignedTo, runs[0].CompletedBy), "as the board names people");
        Assert.AreEqual(ChecklistRunTone.Open, runs[1].Tone);
        Assert.IsNotNull(runs[0].CompletedAt);

        var byAssignment = await BuildAsync(new BoardElementSettings(AssignmentIds: [morning], ChecklistIds: [other]));
        CollectionAssert.AreEquivalent(new[] { "Morning", "Noon" }, byAssignment.ChecklistsToday!.Runs.Select(r => r.Assignment).ToArray(), "a checklist or an assignment");
        var problems = await BuildAsync(new BoardElementSettings(ChecklistIds: [chosen, other], OnlyProblems: true));
        CollectionAssert.AreEquivalent(new[] { "Morning", "Evening" }, problems.ChecklistsToday!.Runs.Select(r => r.Assignment).ToArray(),
            "only what isn't done in time without a problem");
        var one = await BuildAsync(new BoardElementSettings(Rows: 1, ChecklistIds: [chosen]));
        Assert.AreEqual((1, 1), (one.ChecklistsToday!.Runs.Count, one.More));

        // The right (§8.4): Checklists: View adds it, and a preview without it is withheld.
        Assert.AreEqual((Area.Checklists, Level.View), BoardLayouts.Of(BoardElementType.ChecklistsToday).Right);
        var withheld = await BuildAsync(new BoardElementSettings(ChecklistIds: [chosen]), new UserRights(false, new Dictionary<Area, Level> { [Area.Boards] = Level.Manage }));
        Assert.AreEqual(BoardDataState.Withheld, withheld.State);
        var normalized = BoardLayouts.Normalize(BoardElementType.ChecklistsToday, new BoardElementSettings(ChecklistIds: [Guid.Empty, chosen, chosen], Text: "dropped"));
        Assert.AreEqual((8, 1, (string?)null), (normalized.Rows, normalized.ChecklistIds!.Count, normalized.Text), "its own settings only");

        var editor = await (await app.ClientWithRights("Boards:Manage").GetAsync("/api/v1/boards/catalog")).ReadAsync<BoardCatalog>();
        var type = editor.Types.Single(t => t.Type == BoardElementType.ChecklistsToday);
        Assert.IsFalse(type.Available);
        Assert.AreEqual("Needs Checklists: View.", type.Reason);
        Assert.IsNull(editor.Checklists, "no checklists without their View");
        var reader = await (await app.ClientWithRights("Boards:Manage,Checklists:View").GetAsync("/api/v1/boards/catalog")).ReadAsync<BoardCatalog>();
        Assert.IsTrue(reader.Types.Single(t => t.Type == BoardElementType.ChecklistsToday).Available);
        var option = reader.Checklists!.Single(c => c.Id == chosen);
        CollectionAssert.AreEqual(new[] { "Evening", "Morning" }, option.Assignments.Select(a => a.Name).ToArray());
    }

    private static async Task<(int Number, Guid Id)> PageAsync(string title)
    {
        var saved = await (await admin.PostJsonAsync("/api/v1/kb/pages", new KbPageRequest { Title = title, Content = $"{title}.", AcknowledgeCredentials = true }))
            .ReadAsync<KbSaveResult>();
        return (saved.Page.Number, saved.Page.Id);
    }

    [TestMethod]
    public async Task TheKnowledgeMapShowsChecklistsWithTheirLinksAndHelpPages()
    {
        var linked = await PageAsync(V1.Unique("Map patch day"));
        var help = await PageAsync(V1.Unique("Map UPS help"));
        var host = await V1.CreateHostAsync(admin, V1.Unique("map-ups"));
        var site = await LocationsApiTests.CreateAsync(admin, V1.Unique("Map room"));
        Guid id, archived;
        await using (var db = app.NewDb())
        {
            var (c, _) = await ChecklistAsync(db, V1.Unique("Map checklist"), "Every morning",
                Content([Section("s1", "Room")], Check("i1", "s1", "UPS green", help.Id), Check("i2", "s1", "Patch level", linked.Id)));
            var (old, _) = await ChecklistAsync(db, V1.Unique("Map archived"), null, Content([Section("s1", "Room")], Check("i1", "s1", "Old")));
            old.ArchivedAt = Clock.UtcNow;
            (id, archived) = (c.Id, old.Id);
            db.ChecklistLinks.AddRange(
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = id, PageId = linked.Id, CreatedAt = Clock.UtcNow },
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = id, HostId = host.Id, CreatedAt = Clock.UtcNow },
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = id, LocationId = site.Id, CreatedAt = Clock.UtcNow },
                new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = archived, PageId = linked.Id, CreatedAt = Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        var node = $"checklist:{id}";
        var mapper = app.ClientWithRights("KnowledgeBase:View,Checklists:View");

        var around = await (await mapper.GetAsync($"/api/v1/kb/map?focus={node}&depth=1")).ReadAsync<KbGraph>();
        Assert.AreEqual(node, around.Focus);
        var checklist = around.Nodes.Single(n => n.Id == node);
        Assert.AreEqual((KbGraphNodeKind.Checklist, "Every morning", false), (checklist.Kind, checklist.Detail, checklist.Archived));
        Assert.IsTrue(around.Nodes.Any(n => n.Id == $"page:{linked.Id}") && around.Nodes.Any(n => n.Id == $"host:{host.Id}")
            && around.Nodes.Any(n => n.Id == $"location:{site.Id}") && around.Nodes.Any(n => n.Id == $"page:{help.Id}"));
        var edges = around.Edges.Where(e => e.Source == node).ToDictionary(e => e.Target, e => e.Kind);
        Assert.AreEqual(KbGraphEdgeKind.ChecklistLink, edges[$"page:{linked.Id}"], "a linked page, once, though an item names it too");
        Assert.AreEqual(KbGraphEdgeKind.ChecklistLink, edges[$"host:{host.Id}"]);
        Assert.AreEqual(KbGraphEdgeKind.ChecklistLink, edges[$"location:{site.Id}"]);
        Assert.AreEqual(KbGraphEdgeKind.HelpPage, edges[$"page:{help.Id}"]);
        Assert.AreEqual(4, edges.Count);

        var fromPage = await (await mapper.GetAsync($"/api/v1/kb/map?focus=page:{linked.Number}&depth=1")).ReadAsync<KbGraph>();
        Assert.IsTrue(fromPage.Nodes.Any(n => n.Id == node), "a page's map shows the checklists that link it");
        Assert.IsFalse(fromPage.Nodes.Any(n => n.Id == $"checklist:{archived}"), "an archived one only with archived");
        var withArchived = await (await mapper.GetAsync($"/api/v1/kb/map?focus=page:{linked.Number}&depth=1&archived=true")).ReadAsync<KbGraph>();
        Assert.IsTrue(withArchived.Nodes.Single(n => n.Id == $"checklist:{archived}").Archived);

        var reader = app.ClientWithRights("KnowledgeBase:View");
        var without = await (await reader.GetAsync($"/api/v1/kb/map?focus=page:{linked.Number}&depth=2")).ReadAsync<KbGraph>();
        Assert.IsFalse(without.Nodes.Any(n => n.Kind == KbGraphNodeKind.Checklist), "no checklists without Checklists: View");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/v1/kb/map?focus={node}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await mapper.GetAsync($"/api/v1/kb/map?focus=checklist:{Guid.NewGuid()}")).StatusCode);
    }

    [TestMethod]
    public async Task TheSearchFindsChecklistsByNameSummaryAndItemTextWithTheirRight()
    {
        var word = $"flux{Guid.NewGuid():N}"[..14];
        Guid byName, byItem, run;
        await using (var db = app.NewDb())
        {
            var (a, revisions) = await ChecklistAsync(db, $"{word} patch day", "Monthly", Content([Section("s1", "Servers")], Check("i1", "s1", "Reboot")));
            var m = Assignment(a.Id, "Second Tuesday");
            db.ChecklistAssignments.Add(m);
            var done = Run(a.Id, revisions[0].Id, m.Id, new DateOnly(2026, 3, 10), new TimeOnly(9, 0), ChecklistRunState.Done, late: true);
            db.ChecklistRuns.Add(done);
            run = done.Id;
            var (b, _) = await ChecklistAsync(db, V1.Unique("Search other"), null, Content([Section("s1", "Room")], Check("i1", "s1", $"Check the {word} capacitor")));
            var (gone, _) = await ChecklistAsync(db, $"{word} archived", null, Content([Section("s1", "Room")], Check("i1", "s1", "Old")));
            gone.ArchivedAt = Clock.UtcNow;
            await db.SaveChangesAsync();
            (byName, byItem) = (a.Id, b.Id);
        }
        var searcher = app.ClientWithRights("Monitoring:View,Checklists:View");
        var found = await (await searcher.GetAsync($"/api/v1/search?q={word}")).ReadAsync<SearchResult>();
        CollectionAssert.AreEqual(new[] { byName, byItem }, found.Checklists!.Select(c => c.Id).ToArray(), "by name first, then by an item's text; never archived");
        Assert.AreEqual(("Monthly", (string?)null), (found.Checklists![0].Summary, found.Checklists[0].Item));
        Assert.AreEqual($"Check the {word} capacitor", found.Checklists[1].Item);
        var keys = await (await searcher.GetAsync("/api/v1/search?q=sectionKey")).ReadAsync<SearchResult>();
        Assert.IsFalse(keys.Checklists!.Any(c => c.Id == byName || c.Id == byItem), "the JSON's keys are no text");

        Assert.IsTrue(found.ChecklistRuns is null or { Count: 0 }, "runs only for a day");

        // A day's runs by the checklist's name and the day (§8.4), however the day is written.
        foreach (var q in new[] { $"{word} 2026-03-10", $"10.03.2026 {word}", $"{word} 10 Mar 2026", $"{word.ToUpperInvariant()} 10. march 2026" })
        {
            var day = await (await searcher.GetAsync($"/api/v1/search?q={Uri.EscapeDataString(q)}")).ReadAsync<SearchResult>();
            Assert.AreEqual((run, $"{word} patch day", "Second Tuesday", new DateOnly(2026, 3, 10), ChecklistRunState.Done, true),
                day.ChecklistRuns!.Select(r => (r.Id, r.Checklist, r.Assignment, r.Day, r.State, r.Late)).Single(), q);
        }
        Assert.IsEmpty((await (await searcher.GetAsync($"/api/v1/search?q={word}%202026-03-11")).ReadAsync<SearchResult>()).ChecklistRuns!, "another day");
        Assert.IsEmpty((await (await searcher.GetAsync($"/api/v1/search?q={word}%2031.02.2026")).ReadAsync<SearchResult>()).ChecklistRuns!, "no such day");

        var monitoring = await (await app.ClientWithRights("Monitoring:View").GetAsync($"/api/v1/search?q={word}%202026-03-10")).ReadAsync<SearchResult>();
        Assert.IsTrue(monitoring.Checklists is null or { Count: 0 }, "no checklists without Checklists: View");
        Assert.IsTrue(monitoring.ChecklistRuns is null or { Count: 0 }, "nor runs");
    }
}
