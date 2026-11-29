using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Services.Events;
using static PNMTD.Tests.Logics.EngineFixtures;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The logic task (docs/logic-plan.md §7, §15) with a stand-in for the actions, on a fake clock 100 days further for each test, in whole
/// seconds (PostgreSQL keeps microseconds). Hand-overs are written as the notification task writes them. Each test removes what it made,
/// so no logic of one test is on in the next.
/// </summary>
[TestClass]
public sealed class LogicTaskTests
{
    private static readonly FakeLogicRunner runner = new();
    private static TestApp app = null!;
    private static FakeTimeProvider time = null!;
    private static DateTimeOffset next = WholeSeconds(DateTimeOffset.UtcNow);
    private readonly List<Guid> logics = [];
    private readonly List<Guid> hosts = [];

    [ClassInitialize]
    public static void Start(TestContext _) => app = App(runner, new Dictionary<string, string?> { ["Logic:MaxRunsPerHour"] = "2" });

    [ClassCleanup]
    public static async Task Stop()
    {
        Clock.Provider = TimeProvider.System;
        // The Logic sensor's events of the fake clock's future would crowd other classes' "newest".
        await using (var db = app.NewDb())
        {
            var id = await app.Services.GetRequiredService<SystemSensors>().IdAsync(SystemSensorKeys.Logic, CancellationToken.None);
            await db.Events.Where(e => e.SensorId == id && e.Created > DateTime.UtcNow).ExecuteDeleteAsync();
        }
        app.Dispose();
    }

    [TestInitialize]
    public void Freeze()
    {
        next = next.AddDays(100);
        time = new FakeTimeProvider(next);
        Clock.Provider = time;
        runner.Reset();
    }

    [TestCleanup]
    public async Task Thaw()
    {
        await CleanAsync(app, logics, hosts);
        Clock.Provider = TimeProvider.System;
    }

    private static LogicTask Engine => app.Services.GetRequiredService<LogicTask>();

    private static Task<int> RunAsync(CancellationToken ct = default) => Engine.RunOnceAsync(ct);

    private async Task<Guid> SensorAsync()
    {
        var (host, sensor) = await EngineFixtures.SensorAsync(app);
        hosts.Add(host);
        return sensor;
    }

    private async Task<Guid> LogicAsync(LogicDefinition definition, LogicMode mode = LogicMode.WhileItLasts, string? name = null)
    {
        var id = await EngineFixtures.LogicAsync(app, definition, mode, name);
        logics.Add(id);
        return id;
    }

    private static void Advance(TimeSpan by) => time.Advance(by);

    private static async Task<LogicRunEntity> RunAsync(Guid runId)
    {
        await using var db = app.NewDb();
        return await db.LogicRuns.AsNoTracking().SingleAsync(r => r.Id == runId);
    }

    private static async Task<EventEntity?> LogicSensorLastAsync()
    {
        await using var db = app.NewDb();
        var id = await app.Services.GetRequiredService<SystemSensors>().IdAsync(SystemSensorKeys.Logic, CancellationToken.None);
        return await db.Events.AsNoTracking().Where(e => e.SensorId == id).OrderByDescending(e => e.Created).FirstOrDefaultAsync();
    }

    private static void Close(DateTime expected, DateTime? actual, string what) =>
        Assert.IsTrue(actual is { } a && Math.Abs((a - expected).TotalMilliseconds) < 1, $"{what}: {actual:O}, expected {expected:O}");

    [TestMethod]
    public async Task WhileItLastsOpensCountsAndClosesWithWithdrawAndEndActions()
    {
        var sensor = await SensorAsync();
        var definition = Definition(sensor, "471", actions: [Board(), Push()]) with { EndActions = [ResolvedPush()] };
        var logic = await LogicAsync(definition, name: Unique("ups-cellar"));
        var message = new string('x', 600);
        var first = await EventAsync(app, sensor, 471, message);

        Assert.AreEqual(1, await RunAsync());
        var run = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.Open, run.State);
        Assert.AreEqual((first, 471, 500), (run.EventId, run.EventCode, run.EventMessage!.Length), "the event's copy, its message cut at 500");
        CollectionAssert.AreEqual(new[] { logic }, run.Chain, "an ordinary event: the chain is the logic itself");
        Assert.IsNull(run.DueAt, "no escalation: nothing due");
        Assert.AreEqual(LogicDefinitions.Write(definition), LogicDefinitions.Write(LogicDefinitions.Read(run.Definition)), "a copy of the definition");
        var steps = LogicRunItems.Steps(run.Steps);
        CollectionAssert.AreEqual(new[] { LogicActionKind.BoardMessage, LogicActionKind.Pushover }, steps.Select(s => s.Kind).ToArray());
        await using (var db = app.NewDb())
        {
            var row = await db.Logics.AsNoTracking().SingleAsync(l => l.Id == logic);
            Close(run.StartedAt, row.LastRunAt, "the logic's last run");
            Assert.AreEqual(LogicRunState.Open, row.LastOutcome);
            Assert.IsNotNull((await db.LogicHandoffs.AsNoTracking().SingleAsync(h => h.EventId == first)).HandledAt);
        }

        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 471, "again");
        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 471, "and again");
        await RunAsync();
        Assert.AreEqual((LogicRunState.Open, 2), ((await RunAsync(run.Id)).State, (await RunAsync(run.Id)).Matches), "two more, counted");
        Assert.AreEqual(1, (await RunsAsync(app, logic)).Count, "no new run");
        Assert.AreEqual(2, runner.Of(logic).Count, "and nothing sent again");

        Advance(TimeSpan.FromMinutes(1));
        var ok = await EventAsync(app, sensor, 200, "back");
        await RunAsync();
        var ended = await RunAsync(run.Id);
        Assert.AreEqual((LogicRunState.Ended, ok), (ended.State, ended.EndedByEventId));
        Close(Clock.UtcNow, ended.EndedAt, "ended now");
        Assert.IsNull(ended.DueAt, "its end is done");
        var end = LogicRunItems.Steps(ended.EndSteps);
        CollectionAssert.AreEqual(new[] { (LogicActionKind.BoardMessage, "withdrawn"), (LogicActionKind.Pushover, "resolved") },
            end.Select(s => (s.Kind, s.Detail)).ToArray());
        var calls = runner.Of(logic);
        CollectionAssert.AreEqual(new[] { "run", "run", "withdraw", "end" }, calls.Select(c => c.Method).ToArray());
        Assert.AreEqual((200, 2), (calls[3].Code, calls[3].StartSteps), "the end action: the closing event, and the run's steps for the same people");
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(LogicRunState.Ended, (await db.Logics.AsNoTracking().SingleAsync(l => l.Id == logic)).LastOutcome);
        }

        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 471, "down again");
        await RunAsync();
        Assert.AreEqual(2, (await RunsAsync(app, logic)).Count, "the next occurrence opens a new run");
    }

    [TestMethod]
    public async Task AWaitIsCancelledByARecoveryAndActedOnWhenItLasts()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor) with { WaitMinutes = 5 });

        await EventAsync(app, sensor, 500, "down");
        await RunAsync();
        var waiting = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.Waiting, waiting.State);
        Close(Clock.UtcNow.AddMinutes(5), waiting.DueAt, "due after the wait");

        Advance(TimeSpan.FromMinutes(2));
        var ok = await EventAsync(app, sensor, 200, "back");
        await RunAsync();
        var cancelled = await RunAsync(waiting.Id);
        Assert.AreEqual((LogicRunState.EndedBeforeWait, ok), (cancelled.State, cancelled.EndedByEventId));
        Assert.AreEqual("[]", cancelled.EndSteps, "nothing to undo");
        Assert.AreEqual(0, runner.Of(logic).Count, "nothing was sent");

        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 500, "down again");
        await RunAsync();
        var second = (await RunsAsync(app, logic)).Single(r => r.State == LogicRunState.Waiting);
        Advance(TimeSpan.FromMinutes(4));
        await RunAsync();
        Assert.AreEqual(LogicRunState.Waiting, (await RunAsync(second.Id)).State, "4 of 5 minutes");
        Advance(TimeSpan.FromMinutes(1));
        await RunAsync();
        var acted = await RunAsync(second.Id);
        Assert.AreEqual(LogicRunState.Open, acted.State, "it lasted: the actions ran");
        Assert.AreEqual(1, LogicRunItems.Steps(acted.Steps).Count);
        Assert.AreEqual(1, runner.Of(logic).Count(c => c.Method == "run"));
    }

    [TestMethod]
    public async Task TheCooldownKeepsEachTimeQuiet()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, change: LogicChange.EveryEvent) with { CooldownMinutes = 10 }, LogicMode.EachTime);

        await EventAsync(app, sensor, 500, "one");
        await RunAsync();
        Advance(TimeSpan.FromMinutes(2));
        await EventAsync(app, sensor, 501, "two");
        await RunAsync();
        Advance(TimeSpan.FromMinutes(9));
        await EventAsync(app, sensor, 502, "three");
        await RunAsync();

        var runs = await RunsAsync(app, logic);
        CollectionAssert.AreEqual(new[] { LogicRunState.Done, LogicRunState.Cooldown, LogicRunState.Done }, runs.Select(r => r.State).ToArray(),
            "within 10 minutes of the last run that acted; a cooldown run doesn't start a new one");
        StringAssert.Contains(runs[1].Detail, "within the cooldown of 10 min");
        Assert.AreEqual(2, runner.Of(logic).Count);
    }

    [TestMethod]
    public async Task TheRateGuardThrottlesAndTheSensorWarnsNamingTheLogic()
    {
        var sensor = await SensorAsync();
        var name = Unique("flapping");
        var logic = await LogicAsync(Definition(sensor, change: LogicChange.EveryEvent), LogicMode.EachTime, name);

        for (var i = 0; i < 3; i++)
        {
            await EventAsync(app, sensor, 500 + i, $"flap {i}");
            await RunAsync();
            Advance(TimeSpan.FromMinutes(1));
        }
        var runs = await RunsAsync(app, logic);
        CollectionAssert.AreEqual(new[] { LogicRunState.Done, LogicRunState.Done, LogicRunState.Throttled }, runs.Select(r => r.State).ToArray(),
            "Logic:MaxRunsPerHour is 2 here");
        Assert.AreEqual(2, runner.Of(logic).Count, "the throttled match sends nothing");
        var last = await LogicSensorLastAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_WARNING, last!.Code);
        StringAssert.Contains(last.Message, $"Logic \"{name}\": throttled");

        // The hour's count drops: it resumes, and the sensor is back to OK.
        Advance(TimeSpan.FromMinutes(60));
        await EventAsync(app, sensor, 510, "later");
        await RunAsync();
        Assert.AreEqual(LogicRunState.Done, (await RunsAsync(app, logic)).Last().State);
        last = await LogicSensorLastAsync();
        Assert.AreEqual((PNMTStatusCodes.SYSTEM_OK, LogicSensor.Quiet), (last!.Code, last.Message));
    }

    [TestMethod]
    public async Task AHandOverOlderThanTheMaximumIsTooOld()
    {
        var sensor = await SensorAsync();
        var name = Unique("late");
        var logic = await LogicAsync(Definition(sensor), name: name);
        var old = await EventAsync(app, sensor, 500, "an hour ago", Clock.UtcNow.AddMinutes(-31));

        Assert.AreEqual(1, await RunAsync());
        var run = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.TooOld, run.State);
        StringAssert.Contains(run.Detail, "31 min old");
        Assert.AreEqual(0, runner.Of(logic).Count);
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(LogicHandoffOutcome.TooOld, (await db.LogicHandoffs.AsNoTracking().SingleAsync(h => h.EventId == old)).Outcome);
        }
        Assert.AreEqual(1, app.Services.GetRequiredService<LogicTask>().Last!.TooOld, "counted");
        var last = await LogicSensorLastAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_WARNING, last!.Code);
        StringAssert.Contains(last.Message, $"Logic \"{name}\": an event was too old to act on");
    }

    [TestMethod]
    public async Task ALoopAndAChainTooDeepRunNothingAndWarn()
    {
        var sensor = await SensorAsync();
        var name = Unique("internet-down");
        var logic = await LogicAsync(Definition(sensor, kind: LogicCodeKind.Failure, change: LogicChange.EveryEvent), LogicMode.EachTime, name);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();

        async Task<Guid> WrittenAsync(int code, params Guid[] chain)
        {
            var id = await EventAsync(app, sensor, code, "from a logic", source: $"logic:{chain[^1]}");
            await using var db = app.NewDb();
            db.LogicEventOrigins.Add(new LogicEventOriginEntity { EventId = id, RunId = Guid.NewGuid(), Chain = chain, CreatedAt = Clock.UtcNow });
            await db.SaveChangesAsync();
            return id;
        }

        await WrittenAsync(400, a);
        await RunAsync();
        var passed = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.Done, passed.State, "pass through: it reacts");
        CollectionAssert.AreEqual(new[] { a, logic }, passed.Chain, "the chain of both, itself last");

        Advance(TimeSpan.FromMinutes(1));
        await WrittenAsync(401, a, logic);
        await RunAsync();
        var loop = (await RunsAsync(app, logic)).Last();
        Assert.AreEqual(LogicRunState.Loop, loop.State);
        StringAssert.StartsWith(loop.Detail, "Loop: ");
        StringAssert.EndsWith(loop.Detail, $"{name} → {name}");
        var last = await LogicSensorLastAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_WARNING, last!.Code);
        StringAssert.Contains(last.Message, $"Logic \"{name}\": Loop: ");

        Advance(TimeSpan.FromMinutes(1));
        await WrittenAsync(402, a, b, Guid.NewGuid());
        await RunAsync();
        var deep = (await RunsAsync(app, logic)).Last();
        Assert.AreEqual(LogicRunState.TooDeep, deep.State);
        StringAssert.Contains(deep.Detail, "(Logic:MaxChainDepth 3)");
        Assert.AreEqual(4, deep.Chain.Length);

        Advance(TimeSpan.FromMinutes(1));
        await WrittenAsync(200, a, logic);
        await RunAsync();
        Assert.AreEqual(3, (await RunsAsync(app, logic)).Count, "a loop's event that doesn't match leaves no trace");
        Assert.AreEqual(1, runner.Of(logic).Count, "only the first ran its action");
    }

    [TestMethod]
    public async Task AfterARestartOnlyTheMissingActionsRun()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, actions: [Board(), Push(), Push()]), LogicMode.EachTime);
        var e = await EventAsync(app, sensor, 500, "down");
        using var stop = new CancellationTokenSource();
        runner.BeforeReturn = (_, index) =>
        {
            if (index == 1)
            {
                stop.Cancel();
            }
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(stop.Token));
        var cut = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.Open, cut.State, "under way when the host stopped");
        Assert.AreEqual(1, LogicRunItems.Steps(cut.Steps).Count, "the first action's result was saved");
        await using (var db = app.NewDb())
        {
            Assert.IsNull((await db.LogicHandoffs.AsNoTracking().SingleAsync(h => h.EventId == e)).HandledAt, "the hand-over isn't done");
        }

        runner.BeforeReturn = null;
        Advance(TimeSpan.FromSeconds(5));
        await RunAsync();
        var done = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual(LogicRunState.Done, done.State, "one run for the event, finished");
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, LogicRunItems.Steps(done.Steps).Select(s => s.Index).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 1, 2 }, runner.Of(logic).Where(c => c.Method == "run").Select(c => c.Index).ToArray(),
            "the one in flight ran twice, the first never again");
        Assert.AreEqual(done.Id, runner.Of(logic).Last().RunId);
    }

    [TestMethod]
    public async Task AnOpenRunExpiresWithItsEndActions()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, actions: [Board()]) with { EndActions = [ResolvedPush()] });
        await EventAsync(app, sensor, 500, "down");
        await RunAsync();
        var run = (await RunsAsync(app, logic)).Single();

        Advance(TimeSpan.FromHours(23));
        await RunAsync();
        Assert.AreEqual(LogicRunState.Open, (await RunAsync(run.Id)).State);
        Advance(TimeSpan.FromHours(1));
        await RunAsync();
        var expired = await RunAsync(run.Id);
        Assert.AreEqual(LogicRunState.Ended, expired.State);
        Assert.AreEqual("Open longer than 24 h: ended with its end actions.", expired.Detail);
        Assert.IsNull(expired.EndedByEventId);
        CollectionAssert.AreEqual(new[] { "run", "withdraw", "end" }, runner.Of(logic).Select(c => c.Method).ToArray());
    }

    [TestMethod]
    public async Task EscalationTellsTheNextStepUntilTheChainEnds()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, actions: [Board(), Push(escalate: 15)]) with { EndActions = [ResolvedPush()] });
        await EventAsync(app, sensor, 500, "down");
        await RunAsync();
        var run = (await RunsAsync(app, logic)).Single();
        Close(Clock.UtcNow.AddMinutes(15), run.DueAt, "the first step is due after 15 min");

        Advance(TimeSpan.FromMinutes(14));
        await RunAsync();
        Assert.AreEqual(0, runner.Of(logic).Count(c => c.Method == "escalate"));
        Advance(TimeSpan.FromMinutes(1));
        await RunAsync();
        var once = await RunAsync(run.Id);
        Assert.AreEqual(1, once.EscalationStep);
        Close(Clock.UtcNow.AddMinutes(15), once.DueAt, "the next after the same minutes");
        var step = LogicRunItems.Steps(once.Steps).Last();
        Assert.AreEqual((1, 1, LogicActionKind.Pushover), (step.Step, step.Index, step.Kind));

        Advance(TimeSpan.FromMinutes(15));
        await RunAsync();
        Advance(TimeSpan.FromMinutes(15));
        await RunAsync();
        var ended = await RunAsync(run.Id);
        Assert.AreEqual(2, ended.EscalationStep, "the third step had nobody further: not counted");
        Assert.IsNull(ended.DueAt, "the chain ended: no more steps");
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, runner.Of(logic).Where(c => c.Method == "escalate").Select(c => c.Step).ToArray());
        Assert.AreEqual(LogicStepOutcome.Skipped, LogicRunItems.Steps(ended.Steps).Last().Outcome);

        Advance(TimeSpan.FromMinutes(30));
        await RunAsync();
        Assert.AreEqual(3, runner.Of(logic).Count(c => c.Method == "escalate"));

        await EventAsync(app, sensor, 201, "acknowledged");
        await RunAsync();
        Assert.AreEqual(LogicRunState.Ended, (await RunAsync(run.Id)).State, "the acknowledgement closes it");
        Assert.AreEqual(5, runner.Of(logic).Single(c => c.Method == "end").StartSteps, "resolved to all who were told: the start and the steps");
    }

    [TestMethod]
    public async Task TheSensorSays220939Or439ByWhoFails()
    {
        var sensor = await SensorAsync();
        var name = Unique("safety-net");
        var definition = Definition(sensor, change: LogicChange.EveryEvent, actions: [Push(LogicIfNobody.Warn)]);
        var logic = await LogicAsync(definition, LogicMode.EachTime, name);
        // An hour and a minute between the events: the rate guard (2 an hour here) stays out of it.

        await EventAsync(app, sensor, 500, "down");
        await RunAsync();
        var last = await LogicSensorLastAsync();
        Assert.AreEqual((PNMTStatusCodes.SYSTEM_OK, LogicSensor.Quiet), (last!.Code, last.Message), "it went well");

        runner.OnRun = (_, i) => FakeLogicRunner.Result(LogicActionKind.Pushover, i, LogicStepOutcome.Nobody, "Anna Muster is off today");
        Advance(TimeSpan.FromMinutes(61));
        await EventAsync(app, sensor, 501, "down");
        await RunAsync();
        Assert.AreEqual(LogicRunState.Nobody, (await RunsAsync(app, logic)).Last().State);
        last = await LogicSensorLastAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_WARNING, last!.Code);
        Assert.AreEqual($"Logic \"{name}\": Pushover reached nobody (Anna Muster is off today).", last.Message);

        await SetDefinitionAsync(logic, definition with { Actions = [Push(LogicIfNobody.Fail)] });
        Advance(TimeSpan.FromMinutes(61));
        await EventAsync(app, sensor, 502, "down");
        await RunAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_FAILED, (await LogicSensorLastAsync())!.Code, "if nobody is available: fail");

        await SetDefinitionAsync(logic, definition with { Actions = [Push(LogicIfNobody.Nothing)] });
        Advance(TimeSpan.FromMinutes(61));
        await EventAsync(app, sensor, 503, "down");
        await RunAsync();
        Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, (await LogicSensorLastAsync())!.Code, "nothing: not a problem");

        runner.OnRun = (_, i) => FakeLogicRunner.Result(LogicActionKind.Pushover, i, LogicStepOutcome.Failed, "Pushover answered 500");
        Advance(TimeSpan.FromMinutes(61));
        await EventAsync(app, sensor, 504, "down");
        await RunAsync();
        last = await LogicSensorLastAsync();
        Assert.AreEqual(PNMTStatusCodes.LOGIC_WARNING, last!.Code);
        Assert.AreEqual($"Logic \"{name}\": Pushover failed (Pushover answered 500).", last.Message);

        // Switched off: back to OK, as the safety net ends nothing here (each time has no open run).
        await using (var db = app.NewDb())
        {
            await db.Logics.Where(l => l.Id == logic).ExecuteUpdateAsync(u => u.SetProperty(l => l.Enabled, false));
        }
        app.Services.GetRequiredService<LogicCatalog>().Invalidate();
        // A minute on, so the sensor's events don't share an instant.
        Advance(TimeSpan.FromMinutes(1));
        await RunAsync();
        Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, (await LogicSensorLastAsync())!.Code, "a logic that is off has no problem");
    }

    [TestMethod]
    public async Task HowOftenCountsRunsAndGivesTheCount()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, change: LogicChange.EveryEvent) with
        {
            Conditions = [new LogicCondition { Kind = LogicConditionKind.HowOften, Count = 2, WithinMinutes = 60 }],
        }, LogicMode.EachTime);

        await EventAsync(app, sensor, 500, "one");
        await RunAsync();
        Advance(TimeSpan.FromMinutes(5));
        await EventAsync(app, sensor, 500, "two");
        await RunAsync();

        var runs = await RunsAsync(app, logic);
        CollectionAssert.AreEqual(new[] { LogicRunState.NotMet, LogicRunState.Done }, runs.Select(r => r.State).ToArray());
        Assert.AreEqual("Condition 1: how often: 1 of 2 times within 1 h for this sensor.", runs[0].Detail);
        Assert.AreEqual(2, runner.Of(logic).Single().Count, "{count}");
    }

    [TestMethod]
    public async Task AnEditKeepsWhatTheOpenRunStartedWith()
    {
        var (host, sensor) = await EngineFixtures.SensorAsync(app);
        hosts.Add(host);
        var definition = Definition(sensor, "471", actions: [Board()]) with { EndActions = [ResolvedPush()] };
        var logic = await LogicAsync(definition);
        await EventAsync(app, sensor, 471, "on battery");
        await RunAsync();
        var run = (await RunsAsync(app, logic)).Single();

        // Edited: another code, and a scope that no longer names the sensor. The open run keeps its trigger and its end actions.
        await SetDefinitionAsync(logic, Definition(Guid.NewGuid(), "472", actions: [Board()]));
        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 471, "still on battery");
        await RunAsync();
        Assert.AreEqual((LogicRunState.Open, 1), ((await RunAsync(run.Id)).State, (await RunAsync(run.Id)).Matches), "471 still belongs to it");
        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, sensor, 200, "mains back");
        await RunAsync();
        Assert.AreEqual(LogicRunState.Ended, (await RunAsync(run.Id)).State);
        CollectionAssert.AreEqual(new[] { "run", "withdraw", "end" }, runner.Of(logic).Select(c => c.Method).ToArray(), "the end actions it started with");
        Assert.AreEqual(1, (await RunsAsync(app, logic)).Count, "the new scope doesn't cover the sensor: no new run");
    }

    [TestMethod]
    public async Task HowManyAtOnceCountsTheTriggersSensorsByTheirLastEvents()
    {
        var (host, a) = await EngineFixtures.SensorAsync(app);
        hosts.Add(host);
        var (_, b) = await EngineFixtures.SensorAsync(app, hostId: host);
        var (_, c) = await EngineFixtures.SensorAsync(app, hostId: host);
        var logic = await LogicAsync(new LogicDefinition
        {
            Trigger = new LogicTrigger { Scope = new LogicScope { HostIds = [host] }, CodeKind = LogicCodeKind.Failure },
            Conditions = [new LogicCondition { Kind = LogicConditionKind.HowMany, AtLeast = 2, State = LogicSensorState.Failure }],
            Actions = [Board()],
        }, LogicMode.EachTime);
        await EventAsync(app, b, 200, "fine", handOver: false);
        await EventAsync(app, c, 939, "a warning", handOver: false);

        await EventAsync(app, a, 500, "down");
        await RunAsync();
        Assert.AreEqual("Condition 1: how many at once: 1 of 3 sensors are a failure (at least 2).", (await RunsAsync(app, logic)).Single().Detail);

        Advance(TimeSpan.FromMinutes(1));
        await EventAsync(app, c, 500, "down too");
        await RunAsync();
        var runs = await RunsAsync(app, logic);
        Assert.AreEqual(LogicRunState.Done, runs.Last().State);
        Assert.AreEqual(2, runner.Of(logic).Single().Count, "{count}: 2 of them");
    }

    [TestMethod]
    public async Task OpenRunsOfALogicSwitchedOffEndWithoutEndActions()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, actions: [Board()]) with { EndActions = [ResolvedPush()] });
        await EventAsync(app, sensor, 500, "down");
        await RunAsync();
        await using (var db = app.NewDb())
        {
            await db.Logics.Where(l => l.Id == logic).ExecuteUpdateAsync(u => u.SetProperty(l => l.Enabled, false));
        }
        await RunAsync();
        var run = (await RunsAsync(app, logic)).Single();
        Assert.AreEqual((LogicRunState.Ended, "The logic was switched off: ended without its end actions."), (run.State, run.Detail));
        CollectionAssert.AreEqual(new[] { "run" }, runner.Of(logic).Select(c => c.Method).ToArray());
    }

    [TestMethod]
    public async Task TheGatesComeFirst()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor, change: LogicChange.EveryEvent), LogicMode.EachTime);
        await using (var db = app.NewDb())
        {
            await db.Sensors.Where(s => s.Id == sensor).ExecuteUpdateAsync(u => u.SetProperty(s => s.Ignore, true));
        }
        await EventAsync(app, sensor, 500, "ignored");
        Assert.AreEqual(1, await RunAsync());
        Assert.AreEqual(0, (await RunsAsync(app, logic)).Count, "an ignored sensor leaves no trace");
        await using var check = app.NewDb();
        var key = PNMTD.Data.KeyValueDbExtensions.KeyOf(PNMTD.Models.Enums.KeyValueKeyEnums.LAST_LOGIC_TASK_RUN);
        Assert.AreEqual(Clock.UtcNow.ToString("o"), (await check.KeyValues.AsNoTracking().SingleAsync(k => k.Key == key)).Value, "written every run");
    }

    [TestMethod]
    public async Task CleanupTakesHandledHandOversAndOriginsAfter24HoursAndRunsAfterTheDaysKept()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(Definition(sensor));
        var now = Clock.UtcNow;
        Guid handled = Guid.NewGuid(), pending = Guid.NewGuid(), recent = Guid.NewGuid(), oldOrigin = Guid.NewGuid(), newOrigin = Guid.NewGuid();
        Guid oldRun = Guid.NewGuid(), oldOpen = Guid.NewGuid(), keptRun = Guid.NewGuid();
        await using (var db = app.NewDb())
        {
            LogicHandoffEntity Handoff(Guid id, DateTime? at) => new()
            {
                EventId = id, SensorId = sensor, EventCode = 500, EventCreated = now.AddDays(-2), HandedAt = now.AddDays(-2), HandledAt = at,
                Outcome = at is null ? null : LogicHandoffOutcome.Handled,
            };
            db.LogicHandoffs.AddRange(Handoff(handled, now.AddHours(-25)), Handoff(pending, null), Handoff(recent, now.AddHours(-23)));
            db.LogicEventOrigins.AddRange(new LogicEventOriginEntity { EventId = oldOrigin, RunId = Guid.NewGuid(), CreatedAt = now.AddHours(-25) },
                new LogicEventOriginEntity { EventId = newOrigin, RunId = Guid.NewGuid(), CreatedAt = now.AddHours(-1) });
            LogicRunEntity Run(Guid id, LogicRunState state, int days) => new()
            {
                Id = id, LogicId = logic, LogicName = "old", SensorId = Guid.NewGuid(), HostId = Guid.NewGuid(), EventId = Guid.NewGuid(), EventCode = 500,
                EventCreated = now.AddDays(-days), State = state, StartedAt = now.AddDays(-days), Chain = [logic],
            };
            db.LogicRuns.AddRange(Run(oldRun, LogicRunState.Done, 91), Run(oldOpen, LogicRunState.Open, 91), Run(keptRun, LogicRunState.Done, 89));
            await db.SaveChangesAsync();
        }
        await Engine.CleanHourlyAsync(now, CancellationToken.None);
        await Engine.CleanNightlyAsync(now, new LogicOptions(), CancellationToken.None);
        await using (var db = app.NewDb())
        {
            CollectionAssert.AreEquivalent(new[] { pending, recent }, await db.LogicHandoffs.Where(h => h.SensorId == sensor).Select(h => h.EventId).ToListAsync(),
                "handled after 24 h go; one not handled stays");
            Assert.IsFalse(await db.LogicEventOrigins.AnyAsync(o => o.EventId == oldOrigin));
            Assert.IsTrue(await db.LogicEventOrigins.AnyAsync(o => o.EventId == newOrigin));
            CollectionAssert.AreEquivalent(new[] { oldOpen, keptRun }, await db.LogicRuns.Where(r => r.LogicId == logic).Select(r => r.Id).ToListAsync(),
                "after 90 days, unless still open");
            await db.LogicEventOrigins.Where(o => o.EventId == newOrigin).ExecuteDeleteAsync();
        }
    }

    private static async Task SetDefinitionAsync(Guid logic, LogicDefinition definition)
    {
        await using var db = app.NewDb();
        var json = LogicDefinitions.Write(definition);
        await db.Logics.Where(l => l.Id == logic).ExecuteUpdateAsync(u => u.SetProperty(l => l.Definition, json));
        app.Services.GetRequiredService<LogicCatalog>().Invalidate();
    }
}
