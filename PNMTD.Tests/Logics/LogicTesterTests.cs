using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Lib.Helper;
using PNMTD.Logics;
using PNMTD.Models.Db;
using static PNMTD.Tests.Logics.EngineFixtures;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The test (docs/logic-plan.md §8.3) and <i>End now</i> (§8.4), with a stand-in for the actions: the dry run of an unsaved definition on an
/// event and on a sample, part by part; a saved logic's own checks; sending for real (a test run that never opens, the audit's entry, the
/// actions' rights); the events offered; and ending a run with or without its end actions, through the API too.
/// </summary>
[TestClass]
public sealed class LogicTesterTests
{
    private static readonly FakeLogicRunner runner = new();
    private static TestApp app = null!;
    private readonly List<Guid> logics = [];
    private readonly List<Guid> hosts = [];

    [ClassInitialize]
    public static void Start(TestContext _) => app = App(runner);

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    [TestInitialize]
    public void Before() => runner.Reset();

    [TestCleanup]
    public async Task After()
    {
        await using (var db = app.NewDb())
        {
            await db.AuditLog.Where(e => e.EventType == AuditEvents.LogicTestSent && e.Username == "engine-tester").ExecuteDeleteAsync();
        }
        await CleanAsync(app, logics, hosts);
    }

    private static readonly LogicActor Admin = new(TestUsers.Admin, "Engine Tester", new UserRights(true, new Dictionary<Area, Level>()),
        new AuditWho(AuditActor.User, TestUsers.Admin, "engine-tester", null, null, null));

    private static LogicActor With(params (Area, Level)[] rights) => Admin with { Rights = new UserRights(false, rights.ToDictionary(r => r.Item1, r => r.Item2)) };

    private async Task<(Guid Host, Guid Sensor)> SensorAsync()
    {
        var made = await EngineFixtures.SensorAsync(app);
        hosts.Add(made.Host);
        return made;
    }

    private async Task<Guid> LogicAsync(LogicDefinition definition, LogicMode mode = LogicMode.WhileItLasts, string? name = null)
    {
        var id = await EngineFixtures.LogicAsync(app, definition, mode, name);
        logics.Add(id);
        return id;
    }

    private static async Task<LogicTestResult> TestAsync(LogicTestRequest request, LogicActor? actor = null)
    {
        using var scope = app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<LogicTester>().TestAsync(request, actor ?? Admin, CancellationToken.None);
    }

    [TestMethod]
    public async Task TheDryRunOfAnUnsavedDefinitionExplainsEachPart()
    {
        var (_, sensor) = await SensorAsync();
        var (_, uplink) = await SensorAsync();
        await EventAsync(app, uplink, 200, "up", handOver: false);
        await EventAsync(app, sensor, 200, "fine", Clock.UtcNow.AddMinutes(-10), handOver: false);
        var e = await EventAsync(app, sensor, 471, "on battery", handOver: false);
        var definition = Definition(sensor, "471", actions: [Board(), Push()]) with
        {
            EndActions = [ResolvedPush()],
            Conditions = [new LogicCondition { Kind = LogicConditionKind.Sensor, SensorId = uplink, State = LogicSensorState.Ok }],
        };

        var result = await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, null, e, null, false));

        Assert.IsTrue(result.Matches, string.Join("\n", result.Checks.Select(c => $"{c.Part}: {c.Ok} {c.Detail}")));
        CollectionAssert.AreEqual(new[] { "Scope", "Sensor", "Host", "Codes", "Change", "Message", "Notification rules", "Condition 1: another sensor" },
            result.Checks.Select(c => c.Part).ToArray());
        Assert.AreEqual("The event before had 200: a start.", result.Checks.Single(c => c.Part == "Change").Detail);
        StringAssert.Contains(result.Checks.Single(c => c.Part.StartsWith("Condition")).Detail, "is OK (200): OK.");
        CollectionAssert.AreEqual(new[] { LogicActionKind.BoardMessage, LogicActionKind.Pushover }, result.Actions.Select(a => a.Kind).ToArray());
        Assert.AreEqual("would end with Pushover", result.EndActions.Single().Summary);
        Assert.IsNull(result.RunId);
        CollectionAssert.AreEqual(new[] { "preview", "preview", "preview-end" }, runner.Calls.Select(c => c.Method).ToArray(), "nothing sent");
        Assert.IsTrue(runner.Calls.All(c => c.LogicId == Guid.Empty && !c.Test && c.EventId == e));

        // The event before also had 471: not a start, and the part says so.
        var again = await EventAsync(app, sensor, 471, "still on battery", handOver: false);
        result = await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, null, again, null, false));
        Assert.IsFalse(result.Matches);
        var change = result.Checks.Single(c => c.Part == "Change");
        Assert.AreEqual((false, "The event before also had 471: not a start."), (change.Ok, change.Detail));
        // An older event is judged against the one before it, not today's.
        Assert.IsTrue((await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, null, e, null, false))).Matches);
    }

    [TestMethod]
    public async Task ASampleNeedsNoRowAndASavedLogicMeetsItsOpenRun()
    {
        var (_, sensor) = await SensorAsync();
        var definition = Definition(sensor, kind: LogicCodeKind.Failure) with { Trigger = Definition(sensor, kind: LogicCodeKind.Failure).Trigger with { Notified = LogicNotified.NobodyReached } };
        var sample = new LogicTestSample(sensor, 500, "a sample");

        var result = await TestAsync(new LogicTestRequest("U3", LogicMode.EachTime, definition, null, null, sample, false));
        Assert.IsTrue(result.Matches, string.Join("\n", result.Checks.Select(c => $"{c.Part}: {c.Ok} {c.Detail}")));
        Assert.AreEqual("No rules' record (a sample): as if none reached anybody.", result.Checks.Single(c => c.Part == "Notification rules").Detail);
        Assert.IsNull(runner.Calls.Single().EventId, "a sample has no event");

        var logic = await LogicAsync(definition);
        var e = await EventAsync(app, sensor, 500, "down", handOver: false);
        await using (var db = app.NewDb())
        {
            db.LogicRuns.Add(new LogicRunEntity
            {
                Id = Guid.NewGuid(), LogicId = logic, LogicName = "open", SensorId = sensor, HostId = hosts[0], EventId = e, EventCode = 500,
                EventCreated = Clock.UtcNow, State = LogicRunState.Open, StartedAt = Clock.UtcNow, Chain = [logic],
            });
            await db.SaveChangesAsync();
        }
        result = await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, logic, null, sample, false));
        Assert.IsFalse(result.Matches);
        StringAssert.EndsWith(result.Checks.Single(c => c.Part == "Open run").Detail, "the event would count, not act.");
        Assert.IsTrue(result.Checks.Single(c => c.Part == "Rate").Ok);
        Assert.AreEqual(logic, runner.Calls.Last().LogicId, "a saved logic's previews carry it");

        await Assert.ThrowsExactlyAsync<ApiException>(() => TestAsync(new LogicTestRequest(null, LogicMode.EachTime, definition, null, null, null, false)));
    }

    [TestMethod]
    public async Task SendingForRealRecordsATestRunThatNeverOpensAndIsAudited()
    {
        var (_, sensor) = await SensorAsync();
        var name = Unique("tested");
        var definition = Definition(sensor, "471", actions: [Board(), Push()]);
        var logic = await LogicAsync(definition, name: name);
        var e = await EventAsync(app, sensor, 200, "fine", handOver: false);

        var result = await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, logic, e, null, true));

        Assert.IsFalse(result.Matches, "200 isn't 471: sent anyway, a test is for seeing it");
        Assert.IsNotNull(result.RunId);
        var run = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(((Guid?)run.Id, true, LogicRunState.Done, (Guid?)e), (result.RunId, run.Test, run.State, run.EventId), "a test, done, never open");
        Assert.AreEqual(2, LogicRunItems.Steps(run.Steps).Count);
        Assert.IsNotNull(run.EndedAt);
        var sent = runner.Calls.Where(c => c.Method == "run").ToList();
        Assert.AreEqual(2, sent.Count);
        Assert.IsTrue(sent.All(c => c.Test && c.RunId == run.Id), "context.Test: [Test] titles, 60 s boxes, no pass through");
        await using (var db = app.NewDb())
        {
            var entry = await db.AuditLog.AsNoTracking().SingleAsync(x => x.EventType == AuditEvents.LogicTestSent && x.Username == "engine-tester"
                && x.TargetId == logic.ToString());
            StringAssert.StartsWith(entry.Detail, $"Test of logic \"{name}\" sent for real on ");
            Assert.IsNull((await db.Logics.AsNoTracking().SingleAsync(l => l.Id == logic)).LastRunAt, "a test isn't the logic's run");
        }

        // An unsaved definition has no logic for a run: sent, audited, no run.
        runner.Reset();
        var unsaved = await TestAsync(new LogicTestRequest("Draft", LogicMode.EachTime, definition, null, e, null, true));
        Assert.IsNull(unsaved.RunId);
        Assert.AreEqual(2, runner.Calls.Count(c => c.Method == "run" && c.Test));
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(1, await db.AuditLog.CountAsync(x => x.EventType == AuditEvents.LogicTestSent && x.Username == "engine-tester"
                && x.TargetName == "Draft"));
        }

        // Each action's own right, as a save checks it (§9.1).
        runner.Reset();
        var refused = await Assert.ThrowsExactlyAsync<ApiException>(() => TestAsync(
            new LogicTestRequest(null, LogicMode.WhileItLasts, definition, logic, e, null, true), With((Area.Logic, Level.Edit))));
        Assert.AreEqual((403, "action_right"), (refused.Status, refused.Code));
        StringAssert.Contains(refused.Message, "Boards: Message");
        Assert.AreEqual(0, runner.Calls.Count(c => c.Method == "run"), "nothing sent");
        Assert.IsNotNull(await TestAsync(new LogicTestRequest(null, LogicMode.WhileItLasts, definition, logic, e, null, true),
            With((Area.Logic, Level.Edit), (Area.Boards, Level.Message))));
    }

    [TestMethod]
    public async Task TheApiTakesAShortDefinitionAndKeepsSendingForEdit()
    {
        var (_, sensor) = await SensorAsync();
        // What is left out takes its default; an explicit null is the model's 400.
        var body = $$"""
            {"mode":"EachTime","definition":{"trigger":{"scope":{"sensorIds":["{{sensor}}"]},"codes":"500"},"actions":[{"kind":"Pushover"}]},
             "sample":{"sensorId":"{{sensor}}","code":500,"message":"from the API"},"send":false}
            """;
        using var viewer = app.ClientWithRights("Logic:View");
        using var response = await viewer.PostAsync("/api/v1/logic/test", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        var result = await response.ReadAsync<LogicTestResult>();
        Assert.IsTrue(result.Matches, string.Join("\n", result.Checks.Select(c => $"{c.Part}: {c.Ok} {c.Detail}")));
        Assert.AreEqual(1, result.Actions.Count);
        Assert.AreEqual(0, result.EndActions.Count);
        using var nulls = await viewer.PostAsync("/api/v1/logic/test",
            new StringContent(body.Replace("\"codes\":\"500\"", "\"codes\":\"500\",\"message\":null").Replace("\"actions\"", "\"conditions\":null,\"actions\""),
                System.Text.Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.BadRequest, nulls.StatusCode);

        using var send = await viewer.PostAsync("/api/v1/logic/test",
            new StringContent(body.Replace("\"send\":false", "\"send\":true"), System.Text.Encoding.UTF8, "application/json"));
        Assert.AreEqual(HttpStatusCode.Forbidden, send.StatusCode, "sending for real needs Logic: Edit");
        Assert.AreEqual(0, runner.Calls.Count(c => c.Method == "run"));

        // The engine itself never meets a null: a definition read with nulls is completed.
        var completed = LogicDefinitionShape.Complete(new LogicDefinition { Conditions = null!, EndActions = null!, Trigger = new LogicTrigger { Scope = null! } });
        Assert.AreEqual((0, 0, 0), (completed.Conditions.Count, completed.EndActions.Count, completed.Trigger.Scope.SensorIds.Count));
    }

    [TestMethod]
    public async Task TheEventsOfferedAreTheScopesOfTheLastSevenDaysNewestFirst()
    {
        var (host, sensor) = await SensorAsync();
        var (_, sibling) = await EngineFixtures.SensorAsync(app, hostId: host);
        var (_, elsewhere) = await SensorAsync();
        var old = await EventAsync(app, sensor, 500, "old", Clock.UtcNow.AddDays(-8), handOver: false);
        var a = await EventAsync(app, sensor, 500, "a", Clock.UtcNow.AddMinutes(-3), handOver: false);
        var b = await EventAsync(app, sibling, 200, "b", Clock.UtcNow.AddMinutes(-2), handOver: false);
        await EventAsync(app, elsewhere, 500, "c", Clock.UtcNow.AddMinutes(-1), handOver: false);

        using var scope = app.Services.CreateScope();
        var tester = scope.ServiceProvider.GetRequiredService<LogicTester>();
        var events = await tester.EventsAsync(new LogicTestEventsRequest(new LogicScope { HostIds = [host] }), CancellationToken.None);
        CollectionAssert.AreEqual(new[] { b, a }, events.Select(x => x.EventId).ToArray(), "the host's sensors, newest first, not the 8 days old");
        Assert.AreEqual(1, (await tester.EventsAsync(new LogicTestEventsRequest(new LogicScope { HostIds = [host] }, 1), CancellationToken.None)).Count);
        var excluded = await tester.EventsAsync(new LogicTestEventsRequest(new LogicScope { HostIds = [host], ExcludeSensorIds = [sibling] }), CancellationToken.None);
        CollectionAssert.AreEqual(new[] { a }, excluded.Select(x => x.EventId).ToArray());
        Assert.AreEqual(0, (await tester.EventsAsync(new LogicTestEventsRequest(new LogicScope()), CancellationToken.None)).Count);
        Assert.IsFalse(events.Any(x => x.EventId == old));
    }

    [TestMethod]
    public async Task EndNowWithOrWithoutTheEndActions()
    {
        var (host, sensor) = await SensorAsync();
        var (_, other) = await EngineFixtures.SensorAsync(app, hostId: host);
        var (_, third) = await EngineFixtures.SensorAsync(app, hostId: host);
        var definition = new LogicDefinition
        {
            Trigger = new LogicTrigger { Scope = new LogicScope { HostIds = [host] }, CodeKind = LogicCodeKind.Failure },
            Actions = [Board(), Push()],
            EndActions = [ResolvedPush()],
        };
        var logic = await LogicAsync(definition);
        await EventAsync(app, sensor, 500, "down");
        await EventAsync(app, other, 500, "down");
        var task = app.Services.GetRequiredService<LogicTask>();
        await task.RunOnceAsync(CancellationToken.None);
        var runs = await RunsAsync(app, logic);
        var withEnd = runs.Single(r => r.SensorId == sensor);
        var without = runs.Single(r => r.SensorId == other);
        using var scope = app.Services.CreateScope();
        var control = scope.ServiceProvider.GetRequiredService<LogicRunControl>();

        // Through the API: the controller's audit, with the run as its target.
        using var admin = app.Client(Roles.Admin);
        using var response = await admin.PostJsonAsync($"/api/v1/logic/runs/{withEnd.Id}/end", new LogicRunEndRequest(true));
        var item = await response.ReadAsync<LogicRunItem>();
        Assert.AreEqual(LogicRunState.Ended, item.State);
        Assert.AreEqual(2, item.EndSteps.Count, "withdrawn, and resolved");
        StringAssert.EndsWith(item.Detail, "with its end actions.");
        CollectionAssert.AreEqual(new[] { "withdraw", "end" }, runner.Of(logic).Where(c => c.RunId == withEnd.Id).Skip(2).Select(c => c.Method).ToArray());
        await using (var db = app.NewDb())
        {
            var entry = await db.AuditLog.AsNoTracking().Where(x => x.EventType == AuditEvents.LogicRunEnded && x.TargetId == withEnd.Id.ToString()).SingleAsync();
            Assert.AreEqual(AuditOutcome.Succeeded, entry.Outcome);
            await db.AuditLog.Where(x => x.Id == entry.Id).ExecuteDeleteAsync();
        }

        var quiet = await control.EndAsync(without.Id, false, Admin, CancellationToken.None);
        Assert.AreEqual((LogicRunState.Ended, 0), (quiet.State, quiet.EndSteps.Count));
        Assert.AreEqual("Ended by Engine Tester, without its end actions.", quiet.Detail);
        Assert.AreEqual(0, runner.Of(logic).Count(c => c.RunId == without.Id && c.Method is "withdraw" or "end"));

        var again = await Assert.ThrowsExactlyAsync<ApiException>(() => control.EndAsync(without.Id, true, Admin, CancellationToken.None));
        Assert.AreEqual((409, "not_open"), (again.Status, again.Code));
        var missing = await Assert.ThrowsExactlyAsync<ApiException>(() => control.EndAsync(Guid.NewGuid(), true, Admin, CancellationToken.None));
        Assert.AreEqual(404, missing.Status);
        using var notFound = await admin.PostJsonAsync($"/api/v1/logic/runs/{Guid.NewGuid()}/end", new LogicRunEndRequest(true));
        Assert.AreEqual(HttpStatusCode.NotFound, notFound.StatusCode);

        // A waiting run has sent nothing: it ends before the wait, whatever is asked.
        await using (var db = app.NewDb())
        {
            db.LogicRuns.Add(new LogicRunEntity
            {
                Id = Guid.NewGuid(), LogicId = logic, LogicName = "waiting", SensorId = third, HostId = host, EventId = Guid.NewGuid(), EventCode = 500,
                EventCreated = Clock.UtcNow, State = LogicRunState.Waiting, StartedAt = Clock.UtcNow, DueAt = Clock.UtcNow.AddMinutes(5), Chain = [logic],
                Definition = LogicDefinitions.Write(definition),
            });
            await db.SaveChangesAsync();
        }
        var waiting = (await RunsAsync(app, logic)).Single(r => r.State == LogicRunState.Waiting);
        var before = await control.EndAsync(waiting.Id, true, Admin, CancellationToken.None);
        Assert.AreEqual((LogicRunState.EndedBeforeWait, null), (before.State, before.DueAt));
        Assert.AreEqual(0, runner.Of(logic).Count(c => c.RunId == waiting.Id));
    }
}
