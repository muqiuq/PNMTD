using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;
using PNMTD.Tests.Files;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// Runs (docs/checklists-plan.md §5, §10.1): every outcome and its rules, values out of range, required items and photos blocking
/// completion, two people on one run, late and completed late, cancelling, reopening and deleting with their rights, the assignee
/// without any right and others refused, files served only through the run, and the observers told of every change of state.
/// </summary>
[TestClass]
public sealed class ChecklistRunsTests
{
    private static TestApp app = null!;
    private static string files = null!;
    private static HttpClient admin = null!;
    private static HttpClient editor = null!;
    private static HttpClient runner = null!;
    private static readonly List<Guid> Created = [];
    private static readonly RecordingObserver Observer = new();

    /// <summary>What the observers were told: the run, its state then, and whether it was being deleted.</summary>
    private sealed class RecordingObserver : IChecklistRunObserver
    {
        public ConcurrentQueue<(Guid Run, ChecklistRunState State, bool Deleted)> Calls { get; } = new();

        public Task RunChangedAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
        {
            Calls.Enqueue((run.Id, run.State, db.Entry(run).State == EntityState.Deleted));
            return Task.CompletedTask;
        }

        public List<(ChecklistRunState State, bool Deleted)> Of(Guid run) => Calls.Where(c => c.Run == run).Select(c => (c.State, c.Deleted)).ToList();
    }

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        files = Directory.CreateTempSubdirectory("pnmtd-checklist-files-").FullName;
        app = new TestApp(settings: new Dictionary<string, string?> { ["KnowledgeBase:FilesPath"] = files },
            services: s => s.AddSingleton<IChecklistRunObserver>(Observer));
        admin = app.Client(Roles.Admin);
        editor = app.ClientWithRights("Checklists:Edit");
        runner = app.ClientWithRights("Checklists:Run");
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await ChecklistTestData.DeleteAsync(db, Created);
        }
        app.Dispose();
        Directory.Delete(files, recursive: true);
    }

    private static async Task<(ChecklistDetail Checklist, ChecklistRunDetail Run)> StartAsync(HttpClient? who = null)
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created);
        using var response = await (who ?? runner).PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        return (c, await response.ReadAsync<ChecklistRunDetail>());
    }

    private static Task<HttpResponseMessage> TickAsync(HttpClient client, ChecklistRunDetail run, string text, string? outcome, string? value = null, string? comment = null) =>
        client.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{ChecklistTestData.Key(run, text)}", new { outcome, value, comment });

    private static async Task<ChecklistRunDetail> TickedAsync(HttpClient client, ChecklistRunDetail run, string text, string? outcome, string? value = null,
        string? comment = null)
    {
        using var response = await TickAsync(client, run, text, outcome, value, comment);
        return await response.ReadAsync<ChecklistRunDetail>();
    }

    private static async Task<HttpResponseMessage> PhotoAsync(HttpClient client, ChecklistRunDetail run, string? text)
    {
        using var content = new ByteArrayContent(TestImages.Png(4, 4));
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        var item = text is null ? "" : $"&item={ChecklistTestData.Key(run, text)}";
        return await client.PostAsync($"/api/v1/checklists/runs/{run.Id}/files?name=rack.png{item}", content);
    }

    [TestMethod]
    public async Task EveryOutcomeAndItsRules()
    {
        var (_, run) = await StartAsync();
        Assert.AreEqual(ChecklistRunState.Open, run.State);
        Assert.AreEqual((0, 5, 3), (run.Progress.Filled, run.Progress.Total, run.Progress.RequiredOpen));

        var done = await TickedAsync(runner, run, "Dashboard all green", "Done");
        Assert.AreEqual(ChecklistRunState.InProgress, done.State, "the first tick puts it in progress");
        Assert.AreEqual(ChecklistItemOutcome.Done, ChecklistTestData.Item(done, "Dashboard all green").Entry?.Outcome);

        // N/A needs the item to allow it, and a reason.
        Assert.AreEqual(HttpStatusCode.BadRequest, (await TickAsync(runner, run, "Dashboard all green", "NotApplicable", comment: "no screen")).StatusCode);
        using (var noReason = await TickAsync(runner, run, "Night's alarms read", "NotApplicable"))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, noReason.StatusCode);
            Assert.IsTrue((await V1.ErrorsOf(noReason)).TryGetProperty("comment", out _));
        }
        var na = await TickedAsync(runner, run, "Night's alarms read", "NotApplicable", comment: "Nothing came in");
        Assert.AreEqual("Nothing came in", ChecklistTestData.Item(na, "Night's alarms read").Entry?.Comment);

        // A problem needs its note; a comment alone is fine on any item, and at most one line of 200.
        Assert.AreEqual(HttpStatusCode.BadRequest, (await TickAsync(runner, run, "Dashboard all green", "Problem")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await TickAsync(runner, run, "Dashboard all green", "Done", comment: new string('x', 201))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await TickAsync(runner, run, "Dashboard all green", "Done", comment: "two\nlines")).StatusCode);
        var problem = await TickedAsync(runner, run, "Dashboard all green", "Problem", comment: "sw-03 red since 06:10");
        Assert.AreEqual(ChecklistItemOutcome.Problem, ChecklistTestData.Item(problem, "Dashboard all green").Entry?.Outcome);
        var commented = await TickedAsync(runner, run, "Tape label", null, comment: "No tape today");
        Assert.AreEqual((null, "No tape today"), (ChecklistTestData.Item(commented, "Tape label").Entry?.Outcome, ChecklistTestData.Item(commented, "Tape label").Entry?.Comment));

        // A value: a number; in range done, out of range a problem whose note completing asks for.
        Assert.AreEqual(HttpStatusCode.BadRequest, (await TickAsync(runner, run, "Temperature", null, "warm")).StatusCode);
        var ok = await TickedAsync(runner, run, "Temperature", null, "21,5");
        Assert.AreEqual(ChecklistItemOutcome.Done, ChecklistTestData.Item(ok, "Temperature").Entry?.Outcome);
        var hot = await TickedAsync(runner, run, "Temperature", null, "29");
        Assert.IsTrue(ChecklistTestData.Item(hot, "Temperature").Entry is { Outcome: ChecklistItemOutcome.Problem, OutOfRange: true });
        Assert.AreEqual(1, hot.Progress.ProblemsWithoutNote);
        using (var blocked = await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { }))
        {
            Assert.AreEqual(ChecklistErrors.RunIncomplete, await V1.CodeOf(blocked));
        }
        var noted = await TickedAsync(runner, run, "Temperature", null, "29", "Air conditioning off");
        Assert.AreEqual(0, noted.Progress.ProblemsWithoutNote);

        // A text answer is done once it has one; cleared, nothing.
        var answered = await TickedAsync(runner, run, "Tape label", null, "MON-48");
        Assert.AreEqual(ChecklistItemOutcome.Done, ChecklistTestData.Item(answered, "Tape label").Entry?.Outcome);
        var cleared = await TickedAsync(runner, run, "Tape label", null);
        Assert.IsNull(ChecklistTestData.Item(cleared, "Tape label").Entry?.Outcome);
        Assert.AreEqual(HttpStatusCode.NotFound, (await runner.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/nope", new { outcome = "Done" })).StatusCode);

        var completed = await (await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { handoverNote = "sw-03 needs a look." }))
            .ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(ChecklistRunState.DoneWithProblems, completed.State);
        Assert.AreEqual("sw-03 needs a look.", completed.HandoverNote);
        Assert.IsFalse(completed.Late, "a run when needed has no deadline");
        Assert.IsFalse(completed.May.Fill);
        Assert.AreEqual(ChecklistErrors.RunClosed, await V1.CodeOf(await TickAsync(runner, run, "Tape label", null, "x")));

        // The next run shows this one's value beside the item (§5.2).
        var next = await (await runner.PostJsonAsync($"/api/v1/checklists/{completed.Checklist.Id}/runs", new { })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual("29", ChecklistTestData.Item(next, "Temperature").LastValue?.Value);
    }

    [TestMethod]
    public async Task RequiredItemsAndRequiredPhotosBlockCompletion()
    {
        var (_, run) = await StartAsync();
        await TickedAsync(runner, run, "Dashboard all green", "Done");
        using (var open = await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { }))
        {
            Assert.AreEqual(ChecklistErrors.RunIncomplete, await V1.CodeOf(open));
            StringAssert.Contains((await open.ProblemAsync()).GetProperty("detail").GetString(), "2 required items still open");
        }
        await TickedAsync(runner, run, "Night's alarms read", "Done");
        await TickedAsync(runner, run, "Temperature", null, "20");
        // The rack photo is optional to tick, but once done its photo is required.
        var rack = await TickedAsync(runner, run, "Rack front", "Done");
        Assert.AreEqual(1, rack.Progress.PhotosMissing);
        Assert.AreEqual(ChecklistErrors.RunIncomplete, await V1.CodeOf(await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { })));
        using (var photo = await PhotoAsync(runner, run, "Rack front"))
        {
            var withPhoto = await photo.ReadAsync<ChecklistRunDetail>();
            Assert.AreEqual(0, withPhoto.Progress.PhotosMissing);
            Assert.AreEqual(FileKind.Image, ChecklistTestData.Item(withPhoto, "Rack front").Entry?.Photo?.Kind);
        }
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PhotoAsync(runner, run, "Temperature")).StatusCode, "this item takes no photo");
        var done = await (await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(ChecklistRunState.Done, done.State);
    }

    [TestMethod]
    public async Task TwoPeopleFillOneRunAndEachTickNamesItsPerson()
    {
        var (_, run) = await StartAsync();
        var keys = run.Sections.SelectMany(s => s.Items).Where(i => i.Kind == ChecklistItemKind.Check).Select(i => i.Key).ToList();
        // At the same time: one in the server room, one at the desk, even on the same item.
        var ticks = await Task.WhenAll(
            admin.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{keys[0]}", new { outcome = "Done" }),
            runner.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{keys[1]}", new { outcome = "Done" }),
            admin.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{keys[2]}", new { outcome = "Done" }),
            runner.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{keys[2]}", new { outcome = "Done", comment = "me too" }));
        foreach (var t in ticks)
        {
            Assert.AreEqual(HttpStatusCode.OK, t.StatusCode, await t.Content.ReadAsStringAsync());
            t.Dispose();
        }
        var seen = await (await runner.GetAsync($"/api/v1/checklists/runs/{run.Id}")).ReadAsync<ChecklistRunDetail>();
        var entries = seen.Sections.SelectMany(s => s.Items).Where(i => i.Entry is not null).ToDictionary(i => i.Key, i => i.Entry!);
        Assert.AreEqual(3, entries.Count);
        Assert.AreEqual(TestUsers.Admin, entries[keys[0]].ByUserId);
        Assert.AreEqual(TestUsers.Viewer, entries[keys[1]].ByUserId);
        Assert.AreEqual(2, seen.People.Count, string.Join(", ", seen.People));
        await using var db = app.NewDb();
        Assert.AreEqual(3, await db.ChecklistRunItems.CountAsync(i => i.RunId == run.Id), "one row per item");
    }

    [TestMethod]
    public async Task ARunAfterItsDeadlineIsLateAMissedOneCompletedLate()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[] { new { title = "S", items = new object[] { new { text = "Look" } } } });
        var late = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddMinutes(-5));
        var missed = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(1), ChecklistRunState.Missed);
        var onTime = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(1));
        foreach (var id in new[] { late, missed, onTime })
        {
            var r = await (await runner.GetAsync($"/api/v1/checklists/runs/{id}")).ReadAsync<ChecklistRunDetail>();
            await TickedAsync(runner, r, "Look", "Done");
            await runner.PostJsonAsync($"/api/v1/checklists/runs/{id}/complete", new { });
        }
        async Task<ChecklistRunDetail> Get(Guid id) => await (await runner.GetAsync($"/api/v1/checklists/runs/{id}")).ReadAsync<ChecklistRunDetail>();
        Assert.IsTrue((await Get(late)) is { State: ChecklistRunState.Done, Late: true });
        Assert.IsTrue((await Get(missed)) is { State: ChecklistRunState.Done, Late: true }, "completed late (§5.2)");
        Assert.IsTrue((await Get(onTime)) is { State: ChecklistRunState.Done, Late: false });
        // An assignment's run is skipped, never cancelled.
        var waiting = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(2));
        Assert.AreEqual(ChecklistErrors.NotOnDemand, await V1.CodeOf(await runner.PostJsonAsync($"/api/v1/checklists/runs/{waiting}/cancel", new { reason = "x" })));
    }

    [TestMethod]
    public async Task ReopenCancelAndDeleteNeedTheirRights()
    {
        var (c, run) = await StartAsync();
        foreach (var text in new[] { "Dashboard all green", "Night's alarms read" })
        {
            await TickedAsync(runner, run, text, "Done");
        }
        await TickedAsync(runner, run, "Temperature", null, "20");
        await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { });

        var manager = app.ClientWithRights("Checklists:Manage");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await editor.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/reopen", new { reason = "wrong tick" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await manager.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/reopen", new { })).StatusCode, "a reason");
        var reopened = await (await manager.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/reopen", new { reason = "Temperature was 26, not 20" }))
            .ReadAsync<ChecklistRunDetail>();
        Assert.IsTrue(reopened is { State: ChecklistRunState.InProgress, CompletedAt: null, ReopenReason: "Temperature was 26, not 20" });
        Assert.AreEqual(ChecklistErrors.NotCompleted, await V1.CodeOf(await manager.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/reopen", new { reason = "again" })));

        // Cancel: Run, with a reason, while not completed.
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Checklists:View").PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/cancel", new { reason = "x" })).StatusCode);
        var cancelled = await (await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/cancel", new { reason = "Started by mistake" })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(ChecklistRunState.Cancelled, cancelled.State);
        Assert.AreEqual(ChecklistErrors.RunClosed, await V1.CodeOf(await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { })));

        Assert.AreEqual(HttpStatusCode.Forbidden, (await editor.DeleteAsync($"/api/v1/checklists/runs/{run.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await manager.DeleteAsync($"/api/v1/checklists/runs/{run.Id}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/v1/checklists/runs/{run.Id}")).StatusCode);

        await using var db = app.NewDb();
        var events = await db.AuditLog.AsNoTracking().Where(e => e.TargetId == run.Id.ToString() && e.Outcome == AuditOutcome.Succeeded)
            .OrderBy(e => e.CreatedAt).Select(e => e.EventType).ToListAsync();
        CollectionAssert.AreEqual(new[] { AuditEvents.ChecklistRunStarted, AuditEvents.ChecklistRunCompleted, AuditEvents.ChecklistRunReopened,
            AuditEvents.ChecklistRunCancelled, AuditEvents.ChecklistRunDeleted }, events, "each tick isn't audited (§10.2)");
        Assert.IsTrue(await db.AuditLog.AnyAsync(e => e.TargetId == run.Id.ToString() && e.Subjects.Contains(c.Id)), "the checklist's history shows its runs");
    }

    [TestMethod]
    public async Task TheAssigneeFillsWithoutAnyRightAndOthersAreRefused()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[] { new { title = "S", items = new object[] { new { text = "Look" } } } });
        var id = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(1));
        var assignee = app.ClientWithRights("");
        var run = await (await assignee.GetAsync($"/api/v1/checklists/runs/{id}")).ReadAsync<ChecklistRunDetail>();
        Assert.IsTrue(run.May.Fill);
        Assert.IsFalse(run.May.Cancel || run.May.Reopen || run.May.Delete);
        await TickedAsync(assignee, run, "Look", "Done");
        using (var photo = await PhotoAsync(assignee, run, null))
        {
            Assert.AreEqual(HttpStatusCode.OK, photo.StatusCode, await photo.Content.ReadAsStringAsync());
        }
        var done = await (await assignee.PostJsonAsync($"/api/v1/checklists/runs/{id}/complete", new { handoverNote = "All quiet." })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(ChecklistRunState.Done, done.State);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await assignee.GetAsync("/api/v1/checklists/runs")).StatusCode, "only their own run");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await assignee.GetAsync($"/api/v1/checklists/{c.Id}")).StatusCode);

        // Someone else without the right sees nothing; with View they see it but can't fill it.
        var other = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(1));
        var stranger = app.Client(Roles.User);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/v1/checklists/runs/{other}")).StatusCode);
        var key = ChecklistTestData.Key(run, "Look");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.PutJsonAsync($"/api/v1/checklists/runs/{other}/items/{key}", new { outcome = "Done" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.PostJsonAsync($"/api/v1/checklists/runs/{other}/complete", new { })).StatusCode);
        var reader = app.Client(Roles.User);
        reader.DefaultRequestHeaders.Add(TestSignIn.RightsHeader, "Checklists:View");
        var seen = await (await reader.GetAsync($"/api/v1/checklists/runs/{other}")).ReadAsync<ChecklistRunDetail>();
        Assert.IsFalse(seen.May.Fill);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await reader.PutJsonAsync($"/api/v1/checklists/runs/{other}/items/{key}", new { outcome = "Done" })).StatusCode);
        // The first tick by someone with Run fixes nobody else: the run stays the assignee's.
        var runnerAsUser = app.Client(Roles.User);
        runnerAsUser.DefaultRequestHeaders.Add(TestSignIn.RightsHeader, "Checklists:Run");
        var ticked = await (await runnerAsUser.PutJsonAsync($"/api/v1/checklists/runs/{other}/items/{key}", new { outcome = "Done" })).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(TestUsers.Viewer, ticked.AssigneeUserId);
    }

    /// <summary>
    /// docs/checklists-plan.md §6.1, §10.1: a group's run is any member's. One rule (ChecklistAccess) for the run, its items, photos and
    /// completing, its handover, its files and Today; someone outside the group without a right sees and fills nothing.
    /// </summary>
    [TestMethod]
    public async Task AGroupsMemberFillsItsRunWithoutAnyRightAndOthersAreRefused()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[] { new { title = "S", items = new object[] { new { text = "Look" } } } });
        var group = Guid.NewGuid();
        Guid id;
        await using (var db = app.NewDb())
        {
            db.Groups.Add(new GroupEntity { Id = group, Name = $"Run group {group:N}"[..30], NormalizedName = $"run group {group:N}"[..30], CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            db.UserGroups.Add(new UserGroupEntity { GroupId = group, UserId = TestUsers.Viewer });
            await db.SaveChangesAsync();
            id = await ChecklistTestData.ScheduledRunAsync(app, c.Id, null, DateTime.UtcNow.AddHours(1));
            await db.ChecklistRuns.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.AssigneeGroupId, group)
                .SetProperty(r => r.AssigneeName, "Run group").SetProperty(r => r.AssigneeAs, "member")
                .SetProperty(r => r.OccurrenceDate, PNMTD.Lib.Helper.Clock.Today));
        }
        try
        {
            // Outside the group, without a right: nothing.
            var stranger = app.Client(Roles.User);
            var key = ChecklistTestData.Key(c, "Look");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/v1/checklists/runs/{id}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/v1/checklists/runs/{id}/handover")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.PutJsonAsync($"/api/v1/checklists/runs/{id}/items/{key}", new { outcome = "Done" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.PostJsonAsync($"/api/v1/checklists/runs/{id}/complete", new { })).StatusCode);
            var notMine = await (await stranger.GetAsync("/api/v1/checklists/today?mine=true")).ReadAsync<ChecklistToday>();
            Assert.IsFalse(notMine.Mine.Any(r => r.Id == id), "not on their Today");

            // A member, without any right: Today, the run, a tick, a photo, the handover, completing.
            var member = app.ClientWithRights("");
            var today = await (await member.GetAsync("/api/v1/checklists/today?mine=true")).ReadAsync<ChecklistToday>();
            Assert.IsTrue(today.Mine.Single(r => r.Id == id).Mine, "their Today, so the menu shows Checklists");
            var run = await (await member.GetAsync($"/api/v1/checklists/runs/{id}")).ReadAsync<ChecklistRunDetail>();
            Assert.IsTrue(run.May.Fill, "the run page offers filling");
            Assert.AreNotEqual(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/v1/checklists/runs/{id}/handover")).StatusCode);
            await TickedAsync(member, run, "Look", "Done");
            var withPhoto = await (await PhotoAsync(member, run, null)).ReadAsync<ChecklistRunDetail>();
            using (var file = await member.GetAsync(withPhoto.Files.Single().File.Url))
            {
                Assert.AreEqual(HttpStatusCode.OK, file.StatusCode, "its files too");
            }
            Assert.AreEqual(HttpStatusCode.Forbidden, (await stranger.GetAsync(withPhoto.Files.Single().File.Url)).StatusCode);
            var done = await (await member.PostJsonAsync($"/api/v1/checklists/runs/{id}/complete", new { })).ReadAsync<ChecklistRunDetail>();
            Assert.AreEqual((ChecklistRunState.Done, TestUsers.Viewer), (done.State, done.AssigneeUserId), "the member who started it holds it");
        }
        finally
        {
            await using var db = app.NewDb();
            await db.ChecklistRuns.Where(r => r.Id == id).ExecuteDeleteAsync();
            await db.Groups.Where(g => g.Id == group).ExecuteDeleteAsync();
        }
    }

    [TestMethod]
    public async Task FilesAreServedOnlyThroughTheRun()
    {
        var (_, run) = await StartAsync();
        var withFile = await (await PhotoAsync(runner, run, "Rack front")).ReadAsync<ChecklistRunDetail>();
        var file = withFile.Files.Single();
        Assert.AreEqual(ChecklistTestData.Key(run, "Rack front"), file.ItemKey);
        StringAssert.StartsWith(file.File.Url, $"/api/v1/checklists/runs/{run.Id}/files/{file.File.Id}/");

        using (var image = await app.ClientWithRights("Checklists:View").GetAsync(file.File.Url))
        {
            Assert.AreEqual(HttpStatusCode.OK, image.StatusCode);
            Assert.AreEqual("image/png", image.Content.Headers.ContentType?.MediaType);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/files/{file.File.Id}/rack.png")).StatusCode, "not through the files endpoint");
        // Someone else than the starter, whose run it is, with another right.
        var someoneElse = app.Client(Roles.User);
        someoneElse.DefaultRequestHeaders.Add(TestSignIn.RightsHeader, "KnowledgeBase:View");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await someoneElse.GetAsync(file.File.Url)).StatusCode);
        var other = await StartAsync();
        Assert.AreEqual(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/checklists/runs/{other.Run.Id}/files/{file.File.Id}/rack.png")).StatusCode,
            "only the run that has it");

        // A run file, then both removed.
        var more = await (await PhotoAsync(runner, run, null)).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(1, more.Files.Count, "the same bytes are one file");
        var removed = await (await runner.DeleteAsync($"/api/v1/checklists/runs/{run.Id}/files/{file.File.Id}")).ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual(0, removed.Files.Count);
        Assert.IsNull(ChecklistTestData.Item(removed, "Rack front").Entry?.Photo);
        await using var db = app.NewDb();
        Assert.IsFalse(await db.FileUses.AnyAsync(u => u.ChecklistRunId == run.Id));
    }

    [TestMethod]
    public async Task TheObserversAreToldOfEveryChangeOfState()
    {
        var (c, run) = await StartAsync();
        await TickedAsync(runner, run, "Dashboard all green", "Done");
        await TickedAsync(runner, run, "Night's alarms read", "Done");
        await TickedAsync(runner, run, "Temperature", null, "30", "hot");
        await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { });
        var manager = app.ClientWithRights("Checklists:Manage");
        await manager.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/reopen", new { reason = "typo" });
        await runner.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/cancel", new { reason = "never mind" });
        await manager.DeleteAsync($"/api/v1/checklists/runs/{run.Id}");
        CollectionAssert.AreEqual(new[]
        {
            (ChecklistRunState.Open, false), (ChecklistRunState.InProgress, false), (ChecklistRunState.DoneWithProblems, false),
            (ChecklistRunState.InProgress, false), (ChecklistRunState.Cancelled, false), (ChecklistRunState.Cancelled, true),
        }, Observer.Of(run.Id));

        // A run ahead, still waiting, goes with its checklist, the observers told.
        var empty = await ChecklistTestData.CreateAsync(editor, Created);
        var waiting = await ChecklistTestData.ScheduledRunAsync(app, empty.Id, null, DateTime.UtcNow.AddDays(1), ChecklistRunState.Waiting);
        Assert.AreEqual(HttpStatusCode.NoContent, (await manager.DeleteAsync($"/api/v1/checklists/{empty.Id}")).StatusCode);
        CollectionAssert.AreEqual(new[] { (ChecklistRunState.Waiting, true) }, Observer.Of(waiting));
        Assert.IsNotNull(c);
    }

    [TestMethod]
    public async Task TheRunsListFiltersByChecklistAssignmentPersonStateAndDays()
    {
        var c = await ChecklistTestData.CreateAsync(editor, Created, sections: new[] { new { title = "S", items = new object[] { new { text = "Look" } } } });
        var scheduled = await ChecklistTestData.ScheduledRunAsync(app, c.Id, TestUsers.Viewer, DateTime.UtcNow.AddHours(1));
        var onDemand = await (await admin.PostJsonAsync($"/api/v1/checklists/{c.Id}/runs", new { })).ReadAsync<ChecklistRunDetail>();
        await TickedAsync(admin, onDemand, "Look", "Problem", comment: "broken");
        await admin.PostJsonAsync($"/api/v1/checklists/runs/{onDemand.Id}/complete", new { });
        var viewer = app.ClientWithRights("Checklists:View");
        async Task<List<Guid>> Ids(string query) =>
            (await (await viewer.GetAsync($"/api/v1/checklists/runs?checklist={c.Id}&{query}")).ReadAsync<Paged<ChecklistRunRow>>()).Items.Select(r => r.Id).ToList();
        CollectionAssert.AreEquivalent(new[] { scheduled, onDemand.Id }, await Ids(""));
        await using var db = app.NewDb();
        var assignment = await db.ChecklistRuns.Where(r => r.Id == scheduled).Select(r => r.AssignmentId).SingleAsync();
        CollectionAssert.AreEqual(new[] { scheduled }, await Ids($"assignment={assignment}"));
        CollectionAssert.AreEqual(new[] { onDemand.Id }, await Ids("state=DoneWithProblems"));
        CollectionAssert.AreEqual(new[] { onDemand.Id }, await Ids("problems=true"));
        CollectionAssert.AreEqual(new[] { scheduled }, await Ids($"person={TestUsers.Viewer}"));
        CollectionAssert.AreEqual(new[] { onDemand.Id }, await Ids($"person={TestUsers.Admin}"));
        var today = PNMTD.Lib.Helper.Clock.Today;
        Assert.AreEqual(0, (await Ids($"from={today.AddDays(2):yyyy-MM-dd}")).Count);
        Assert.IsTrue((await Ids($"from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}")).Contains(onDemand.Id));
        var row = (await (await viewer.GetAsync($"/api/v1/checklists/runs?checklist={c.Id}&state=DoneWithProblems")).ReadAsync<Paged<ChecklistRunRow>>()).Items.Single();
        Assert.AreEqual((1, 1, 1), (row.Problems, row.Filled, row.Total));
        using var csv = await viewer.GetAsync($"/api/v1/checklists/runs/export.csv?checklist={c.Id}");
        StringAssert.Contains(await csv.Content.ReadAsStringAsync(), "done with problems");
    }
}
