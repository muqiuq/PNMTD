using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Services.Events;
using PNMTD.Tasks;
using static PNMTD.Tests.Logics.EngineFixtures;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The hand-over (docs/logic-plan.md §6, §15) through <see cref="NotificationTask.RunOnce"/>, on the real clock (its window is the last 30
/// minutes): an event with rules is handed over with its last rule's record and what the rules did, an event no rule covers once, an event
/// whose save fails not at all; nothing without a logic on; never the <i>Logic</i> sensor's events, nor a logic's without <i>pass
/// through</i>. And the nudge wakes a started logic task.
/// </summary>
[TestClass]
public sealed class HandoffTests
{
    private static readonly FakeLogicRunner runner = new();
    private static TestApp app = null!;
    private readonly List<Guid> logics = [];
    private readonly List<Guid> hosts = [];
    private readonly List<Guid> rules = [];

    [ClassInitialize]
    public static void Start(TestContext _) => app = App(runner, new Dictionary<string, string?> { ["Logic:Nudge"] = "true" });

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    [TestInitialize]
    public void Before() => runner.Reset();

    [TestCleanup]
    public async Task After()
    {
        await using (var db = app.NewDb())
        {
            await db.NotificationRuleEvents.Where(n => rules.Contains(n.NotificationRule.Id)).ExecuteDeleteAsync();
            await db.NotificationRuleSensor.Where(n => rules.Contains(n.NotificationRuleId)).ExecuteDeleteAsync();
            await db.NotificationRules.Where(r => rules.Contains(r.Id)).ExecuteDeleteAsync();
        }
        await CleanAsync(app, logics, hosts);
    }

    private static void RunNotifications() => ActivatorUtilities.CreateInstance<NotificationTask>(app.Services).RunOnce();

    private async Task<Guid> SensorAsync()
    {
        var (host, sensor) = await EngineFixtures.SensorAsync(app);
        hosts.Add(host);
        return sensor;
    }

    private async Task<Guid> LogicAsync(Guid sensor, bool enabled = true)
    {
        var id = await EngineFixtures.LogicAsync(app, Definition(sensor), enabled: enabled);
        logics.Add(id);
        return id;
    }

    private async Task<Guid> RuleAsync(Guid sensor, NotificationRuleType type)
    {
        await using var db = app.NewDb();
        var rule = DbTestHelper.CreateNotificationRule(db, Unique("engine-rule"), "engine@example.com", type, sensor);
        await db.SaveChangesAsync();
        rules.Add(rule.Id);
        return rule.Id;
    }

    private static async Task<List<LogicHandoffEntity>> HandoffsAsync(Guid eventId)
    {
        await using var db = app.NewDb();
        return await db.LogicHandoffs.AsNoTracking().Where(h => h.EventId == eventId).ToListAsync();
    }

    private static async Task<int> RuleRowsAsync(Guid eventId)
    {
        await using var db = app.NewDb();
        return await db.NotificationRuleEvents.CountAsync(n => n.Event.Id == eventId);
    }

    [TestMethod]
    public async Task AnEventWithRulesIsHandedOverWithItsLastRuleRow()
    {
        var sensor = await SensorAsync();
        await LogicAsync(sensor);
        await RuleAsync(sensor, NotificationRuleType.ALWAYS);
        await RuleAsync(sensor, NotificationRuleType.ONLY_ON_CHANGE);
        // The event before has the same code: ALWAYS fires, ONLY_ON_CHANGE doesn't.
        await EventAsync(app, sensor, 500, "down", Clock.UtcNow.AddMinutes(-40), handOver: false);
        var e = await EventAsync(app, sensor, 500, "still down", handOver: false);

        RunNotifications();

        Assert.AreEqual(2, await RuleRowsAsync(e), "one record per rule");
        var handoff = (await HandoffsAsync(e)).Single();
        Assert.AreEqual((sensor, 500, (short)1, (short)1), (handoff.SensorId, handoff.EventCode, handoff.RulesFired, handoff.Reached),
            "one rule fired, its (simulated) e-mail went out");
        Assert.IsNull(handoff.HandledAt);
        Assert.IsLessThan(TimeSpan.FromMinutes(1), Clock.UtcNow - handoff.HandedAt);

        RunNotifications();
        Assert.AreEqual(1, (await HandoffsAsync(e)).Count, "once");
    }

    [TestMethod]
    public async Task AnEventNoRuleCoversIsHandedOverOnce()
    {
        var sensor = await SensorAsync();
        await LogicAsync(sensor);
        var e = await EventAsync(app, sensor, 500, "down", handOver: false);

        RunNotifications();
        var handoff = (await HandoffsAsync(e)).Single();
        Assert.AreEqual(((short)0, (short)0), (handoff.RulesFired, handoff.Reached));
        Assert.AreEqual(0, await RuleRowsAsync(e));

        RunNotifications();
        RunNotifications();
        Assert.AreEqual(1, (await HandoffsAsync(e)).Count, "loaded again for 30 minutes, handed over once");
    }

    [TestMethod]
    public async Task ARunThatFailsHandsOverNothingAndTheNextDoesBoth()
    {
        var sensor = await SensorAsync();
        await LogicAsync(sensor);
        await RuleAsync(sensor, NotificationRuleType.ALWAYS);
        var e = await EventAsync(app, sensor, 500, "down", handOver: false);
        var name = $"engine_fail_{Guid.NewGuid():N}";
        await using (var db = app.NewDb())
        {
            // The hand-over's insert fails for this event: the rule's record in the same SaveChanges must not stay either.
            await db.Database.ExecuteSqlRawAsync($"""
                CREATE FUNCTION {name}() RETURNS trigger AS $$
                BEGIN
                  IF NEW."EventId" = '{e}' THEN RAISE EXCEPTION 'the test fails this hand-over'; END IF;
                  RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER {name} BEFORE INSERT ON logic_handoffs FOR EACH ROW EXECUTE FUNCTION {name}();
                """);
        }
        try
        {
            Assert.ThrowsExactly<DbUpdateException>(() => RunNotifications());
            Assert.AreEqual(0, (await HandoffsAsync(e)).Count, "no hand-over");
            Assert.AreEqual(0, await RuleRowsAsync(e), "and no rule record: both or neither");
        }
        finally
        {
            await using var db = app.NewDb();
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER {name} ON logic_handoffs; DROP FUNCTION {name}();");
        }

        RunNotifications();
        Assert.AreEqual(1, await RuleRowsAsync(e), "the next run does both");
        Assert.AreEqual((short)1, (await HandoffsAsync(e)).Single().RulesFired);
    }

    [TestMethod]
    public async Task WithoutALogicNothingIsWritten()
    {
        var sensor = await SensorAsync();
        await LogicAsync(sensor, enabled: false);
        await RuleAsync(sensor, NotificationRuleType.ALWAYS);
        var other = await SensorAsync();
        var withRule = await EventAsync(app, sensor, 500, "down", handOver: false);
        var without = await EventAsync(app, other, 500, "down", handOver: false);

        RunNotifications();

        Assert.AreEqual(1, await RuleRowsAsync(withRule), "the rules as ever");
        Assert.AreEqual(0, (await HandoffsAsync(withRule)).Count, "a logic that is off covers nothing");
        Assert.AreEqual(0, (await HandoffsAsync(without)).Count);
    }

    [TestMethod]
    public async Task TheLogicSensorsEventsAndALogicsWithoutPassThroughAreNeverHandedOver()
    {
        var logicSensor = await app.Services.GetRequiredService<SystemSensors>().IdAsync(SystemSensorKeys.Logic, CancellationToken.None);
        var sensor = await SensorAsync();
        var id = await EngineFixtures.LogicAsync(app, Definition(sensor) with
        {
            Trigger = new LogicTrigger { Scope = new LogicScope { SensorIds = [sensor, logicSensor] }, CodeKind = LogicCodeKind.Any },
        });
        logics.Add(id);
        var own = await EventAsync(app, logicSensor, 939, "engine test", handOver: false, source: SystemSensors.Source);
        var written = await EventAsync(app, sensor, 400, "from a logic", handOver: false, source: $"logic:{Guid.NewGuid()}");
        var passed = await EventAsync(app, sensor, 400, "from a logic with pass through", handOver: false, source: $"logic:{Guid.NewGuid()}");
        var plain = await EventAsync(app, sensor, 500, "down", handOver: false);
        await using (var db = app.NewDb())
        {
            db.LogicEventOrigins.Add(new LogicEventOriginEntity { EventId = passed, RunId = Guid.NewGuid(), Chain = [Guid.NewGuid()], CreatedAt = Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        try
        {
            RunNotifications();

            Assert.AreEqual(0, (await HandoffsAsync(own)).Count, "the Logic sensor's own event");
            Assert.AreEqual(0, (await HandoffsAsync(written)).Count, "a logic's event without pass through");
            Assert.AreEqual(1, (await HandoffsAsync(passed)).Count, "with pass through: like any other");
            Assert.AreEqual(1, (await HandoffsAsync(plain)).Count);
        }
        finally
        {
            await using var db = app.NewDb();
            await db.Events.Where(x => x.Id == own).ExecuteDeleteAsync();
        }
    }

    [TestMethod]
    public async Task TheNudgeWakesAStartedLogicTask()
    {
        var sensor = await SensorAsync();
        var logic = await LogicAsync(sensor);
        var e = await EventAsync(app, sensor, 500, "down", handOver: false);
        var task = app.Services.GetRequiredService<LogicTask>();
        // Its first tick comes after Logic:IntervalSeconds (5): within 4 s, only the nudge can have run it.
        Assert.AreEqual(5, app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LogicOptions>>().Value.Interval);
        await task.StartAsync(CancellationToken.None);
        try
        {
            RunNotifications();
            var deadline = DateTime.UtcNow.AddSeconds(4);
            while ((await HandoffsAsync(e)).Single().HandledAt is null && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
            Assert.IsNotNull((await HandoffsAsync(e)).Single().HandledAt, "handled within a second or so, before the first tick (5 s)");
            Assert.AreEqual(1, (await RunsAsync(app, logic)).Count);
        }
        finally
        {
            await task.StopAsync(CancellationToken.None);
        }
    }
}
