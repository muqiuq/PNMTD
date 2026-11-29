using System.Net;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;

namespace PNMTD.Tests.Logics;

/// <summary>
/// Who an action reaches (docs/logic-plan.md §5, §15): the day's responsible when available; the fallback only with <i>fallbacks</i> on,
/// else nobody with why; a missing Pushover key moves on; a group step reaches all its available members; the stand-in whatever their day,
/// only with fallbacks; <i>working hours only</i> at night; a responsibility's escalation order; the escalation's steps one after another;
/// and the editor's preview, also through <c>POST /api/v1/logic/who</c>. On a fake clock in April 2026 (<see cref="PeopleFixture"/>).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PeopleTests
{
    private static TestApp app = null!;
    private static PeopleFixture f = null!;
    private static readonly CancellationToken None = CancellationToken.None;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp();
        f = new PeopleFixture(app);
        await f.SetUpAsync();
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await f.TearDownAsync();
        app.Dispose();
    }

    [TestCleanup]
    public Task Clean() => f.ResetAsync();

    private static LogicWho Day(bool fallbacks = true, Guid? standIn = null, Guid? standInGroup = null, NotificationHours hours = NotificationHours.Always) =>
        new() { Kind = LogicWhoKind.DayResponsible, Fallbacks = fallbacks, StandInUserId = standIn, StandInGroupId = standInGroup, Hours = hours };

    private static Task<LogicChainNow> ChainAsync(LogicWho who, LogicActionKind channel = LogicActionKind.Pushover) =>
        f.People.ChainAsync(who, channel, Clock.UtcNow, None);

    private static Task<LogicWhoPreview> PreviewAsync(LogicWho who, LogicActionKind channel = LogicActionKind.Pushover) =>
        f.People.PreviewAsync(new LogicWhoRequest(who, channel), None);

    private static List<Guid> Reached(LogicChainNow chain) => LogicPeople.Reach(chain)?.People.Select(p => p.Id).ToList() ?? [];

    [TestMethod]
    public async Task TheDaysResponsibleIsReachedWhenAvailable()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var chain = await ChainAsync(Day(standIn: f.Finn));
        CollectionAssert.AreEqual(new[] { "responsible", "fallback", "global fallback", "stand-in" }, chain.Steps.Select(s => s.As).ToArray());
        Assert.AreEqual(f.Fallbacks, chain.Steps[2].GroupId);
        var reach = LogicPeople.Reach(chain)!;
        Assert.AreEqual(0, reach.Index);
        CollectionAssert.AreEqual(new[] { f.Anna }, reach.People.Select(p => p.Id).ToArray());
        Assert.AreEqual("pushover://" + PeopleFixture.Key(f.Anna), reach.People[0].Recipient);

        var preview = await PreviewAsync(Day(standIn: f.Finn));
        Assert.AreEqual("Anna Muster (the day's responsible), Pushover ✓", preview.Now);
        StringAssert.StartsWith(preview.IfNot, "If not: Ben Keller (fallback), then Logic fallbacks ");
        StringAssert.EndsWith(preview.IfNot, " (global fallback, 2 available), then Finn Roth (stand-in)");
        CollectionAssert.AreEqual(new[] { true, false, false, false }, preview.Steps.Select(s => s.Reached).ToArray());
        Assert.IsTrue(preview.Steps.SelectMany(s => s.People).All(p => p.Available && p.Why is null));
    }

    [TestMethod]
    public async Task TheResponsibleOffReachesTheFallbackOnlyWithFallbacks()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.OffAsync(f.Anna);

        var on = await ChainAsync(Day());
        CollectionAssert.AreEqual(new[] { f.Ben }, Reached(on));
        CollectionAssert.AreEqual(new[] { "Anna Muster is off today" }, LogicPeople.Passed(on, 0, 1).ToArray());

        var off = await ChainAsync(Day(fallbacks: false, standIn: f.Finn));
        Assert.AreEqual(1, off.Steps.Count, "the first step only, no stand-in");
        Assert.IsNull(LogicPeople.Reach(off));
        Assert.AreEqual("Anna Muster is off today (fallbacks off)", LogicPeople.Nobody(off));

        var preview = await PreviewAsync(Day(fallbacks: false, standIn: f.Finn));
        Assert.AreEqual(1, preview.Steps.Count);
        Assert.AreEqual("Nobody: Anna Muster is off today (fallbacks off)", preview.Now);
        Assert.IsNull(preview.IfNot);
        var anna = preview.Steps[0].People.Single();
        Assert.AreEqual((f.Anna, false, "off today"), (anna.Id, anna.Available, anna.Why));

        var fallback = await PreviewAsync(Day());
        Assert.AreEqual("Ben Keller (fallback), Pushover ✓ (Anna Muster is off today)", fallback.Now);
        CollectionAssert.AreEqual(new[] { false, true, false }, fallback.Steps.Select(s => s.Reached).ToArray());
    }

    [TestMethod]
    public async Task WithoutAPushoverKeyTheNextStepGetsIt()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.SetAsync(f.Anna, pushoverKey: null);

        var pushover = await ChainAsync(Day());
        CollectionAssert.AreEqual(new[] { f.Ben }, Reached(pushover));
        Assert.AreEqual("no Pushover key", pushover.Steps[0].People.Single().Why);
        CollectionAssert.AreEqual(new[] { "Anna Muster has no Pushover key" }, LogicPeople.Passed(pushover, 0, 1).ToArray());
        CollectionAssert.AreEqual(new[] { f.Anna }, Reached(await ChainAsync(Day(), LogicActionKind.Email)), "e-mail needs an address only");
        CollectionAssert.AreEqual(new[] { f.Anna }, Reached(await ChainAsync(Day(), LogicActionKind.ChecklistRun)), "a checklist needs neither");

        var off = await ChainAsync(Day(fallbacks: false));
        Assert.AreEqual("Anna Muster has no Pushover key (fallbacks off)", LogicPeople.Nobody(off));

        await f.SetAsync(f.Anna, active: false);
        Assert.AreEqual("deactivated", (await ChainAsync(Day())).Steps[0].People.Single().Why);
    }

    [TestMethod]
    public async Task AGroupStepReachesAllItsAvailableMembers()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.OffAsync(f.Anna, f.Ben);
        var chain = await ChainAsync(Day());
        var reach = LogicPeople.Reach(chain)!;
        Assert.AreEqual((2, f.Fallbacks), (reach.Index, reach.Step.GroupId));
        CollectionAssert.AreEquivalent(new[] { f.Dora, f.Emil }, reach.People.Select(p => p.Id).ToArray());

        await f.OffAsync(f.Emil);
        CollectionAssert.AreEqual(new[] { f.Dora }, Reached(await ChainAsync(Day())), "only who works that day");

        var team = await ChainAsync(new LogicWho { Kind = LogicWhoKind.Group, Id = f.Team });
        Assert.AreEqual("member", team.Steps[0].As);
        CollectionAssert.AreEquivalent(new[] { f.Cleo, f.Dora }, Reached(team));
    }

    [TestMethod]
    public async Task AnEmptyChainReachesTheStandInWhateverTheirDayOnlyWithFallbacks()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.OffAsync(f.Anna, f.Ben, f.Dora, f.Emil, f.Finn);

        var chain = await ChainAsync(Day(standIn: f.Finn));
        var reach = LogicPeople.Reach(chain)!;
        Assert.IsTrue(reach.Step.StandIn);
        CollectionAssert.AreEqual(new[] { f.Finn }, reach.People.Select(p => p.Id).ToArray(), "the stand-in whatever their day");

        Assert.IsNull(LogicPeople.Reach(await ChainAsync(Day(fallbacks: false, standIn: f.Finn))), "no stand-in without the fallbacks (D3)");
        var none = await ChainAsync(Day());
        Assert.IsNull(LogicPeople.Reach(none));
        StringAssert.EndsWith(LogicPeople.Nobody(none), ", no stand-in");

        var group = await ChainAsync(Day(standInGroup: f.Team));
        CollectionAssert.AreEquivalent(new[] { f.Cleo, f.Dora }, Reached(group), "a stand-in group's members, Dora off or not");

        // A closed day: nobody of the plan, the stand-in still.
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Saturday, 10));
        var saturday = await ChainAsync(Day(standIn: f.Finn));
        Assert.AreEqual("a closed day", saturday.Steps[0].People.Single().Why);
        CollectionAssert.AreEqual(new[] { f.Finn }, Reached(saturday));
        CollectionAssert.AreEqual(new[] { "a closed day" }, LogicPeople.Passed(saturday, 0, saturday.Steps.Count - 1).ToArray());
    }

    [TestMethod]
    public async Task WorkingHoursOnlyAtNightLeavesThePlansPeopleOut()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 22));
        var night = await ChainAsync(Day(standIn: f.Finn, hours: NotificationHours.WorkingHours));
        Assert.IsTrue(night.Steps.Where(s => !s.StandIn).SelectMany(s => s.People).All(p => p.Why == "outside working hours"));
        CollectionAssert.AreEqual(new[] { f.Finn }, Reached(night), "the stand-in still counts");

        var preview = await PreviewAsync(Day(standIn: f.Finn, hours: NotificationHours.WorkingHours));
        Assert.AreEqual("Finn Roth (stand-in), Pushover ✓ (outside working hours)", preview.Now);

        var alone = await ChainAsync(Day(hours: NotificationHours.WorkingHours));
        Assert.AreEqual("outside working hours, no stand-in", LogicPeople.Nobody(alone));
        CollectionAssert.AreEqual(new[] { f.Anna }, Reached(await ChainAsync(Day())), "any time: the day's responsible, whatever the hour");
    }

    [TestMethod]
    public async Task AResponsibilityFollowsItsEscalationOrder()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var who = new LogicWho { Kind = LogicWhoKind.Responsibility, Id = f.Area };
        var chain = await ChainAsync(who);
        CollectionAssert.AreEqual(new[] { "responsible", "deputy", "global responsible" }, chain.Steps.Select(s => s.As).ToArray());
        CollectionAssert.AreEqual(new[] { f.Anna }, Reached(chain));

        await f.OffAsync(f.Anna);
        CollectionAssert.AreEqual(new[] { f.Ben }, Reached(await ChainAsync(who)));
        Assert.IsNull(LogicPeople.Reach(await ChainAsync(who with { Fallbacks = false })));
        await f.OffAsync(f.Ben);
        CollectionAssert.AreEqual(new[] { f.Cleo }, Reached(await ChainAsync(who)));

        var gone = await ChainAsync(new LogicWho { Kind = LogicWhoKind.Responsibility, Id = Guid.NewGuid() });
        Assert.AreEqual("the responsibility was removed", gone.Missing);
    }

    [TestMethod]
    public async Task EscalationTellsTheNextStepEachTime()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var c = f.Context("Escalation");
        var action = new LogicAction { Kind = LogicActionKind.Pushover, Who = Day(standIn: f.Finn), EscalateEveryMinutes = 15 };
        var steps = new List<LogicStepResult> { await f.Runner.RunAsync(c, action, 0, None) };
        CollectionAssert.AreEqual(new Guid?[] { f.Anna }, steps[0].Deliveries.Select(d => d.UserId).ToArray());
        var expected = new[] { new[] { f.Ben }, new[] { f.Dora, f.Emil }, new[] { f.Finn } };
        for (var step = 1; step <= expected.Length; step++)
        {
            var next = await f.Runner.EscalateAsync(c, action, 0, step, steps, None);
            Assert.AreEqual((LogicStepOutcome.Done, step, 0), (next.Outcome, next.Step, next.Index), next.Detail);
            CollectionAssert.AreEquivalent(expected[step - 1], next.Deliveries.Select(d => d.UserId!.Value).ToArray());
            StringAssert.StartsWith(next.Detail, $"Pushover, escalation {step}: ");
            steps.Add(next);
        }
        var end = await f.Runner.EscalateAsync(c, action, 0, 4, steps, None);
        Assert.AreEqual(LogicStepOutcome.Skipped, end.Outcome);
        Assert.AreEqual("Pushover, escalation 4: the chain has no further step.", end.Detail);

        var off = await f.Runner.EscalateAsync(c, action with { Who = Day(fallbacks: false) }, 0, 1, steps, None);
        Assert.AreEqual((LogicStepOutcome.Skipped, "Pushover: the chain has no further step (fallbacks off)."), (off.Outcome, off.Detail));

        // The responsible is the stand-in too: told as the responsible, the fallback is next, not the end.
        var twice = action with { Who = Day(standIn: f.Anna) };
        var told = await f.Runner.RunAsync(c, twice, 1, None);
        var then = await f.Runner.EscalateAsync(c, twice, 1, 1, [told], None);
        CollectionAssert.AreEqual(new Guid?[] { f.Ben }, then.Deliveries.Select(d => d.UserId).ToArray(), then.Detail);
    }

    [TestMethod]
    public async Task TheEditorAsksWhoThroughTheApi()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var body = new { who = new { kind = "DayResponsible", fallbacks = true }, channel = "Email" };
        using (var denied = await app.ClientWithRights("Monitoring:View").PostJsonAsync("/api/v1/logic/who", body))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        var preview = await (await app.ClientWithRights("Logic:View").PostJsonAsync("/api/v1/logic/who", body)).ReadAsync<LogicWhoPreview>();
        Assert.AreEqual("Anna Muster (the day's responsible), e-mail ✓", preview.Now);
        var same = await (await app.ClientWithRights("Logic:View").PostJsonAsync("/api/v1/logic/who", new { who = new { kind = "Same" }, channel = "Pushover" }))
            .ReadAsync<LogicWhoPreview>();
        Assert.AreEqual("The people the run reaches", same.Now);
    }

    [TestMethod]
    public async Task ATicketWithoutRedmineFails()
    {
        var result = await f.Runner.RunAsync(f.Context("No Redmine"), new LogicAction { Kind = LogicActionKind.RedmineTicket, ProjectId = 1 }, 0, None);
        Assert.AreEqual((LogicStepOutcome.Failed, "Redmine: Redmine isn't set up."), (result.Outcome, result.Detail));
    }
}
