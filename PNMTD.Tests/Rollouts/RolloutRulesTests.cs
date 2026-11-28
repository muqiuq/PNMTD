using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Rollouts;

namespace PNMTD.Tests.Rollouts;

/// <summary>
/// The rollouts' rules (docs/fix-run1-plan.md §8.4.1, §13 step 7): the window across midnight in two time zones and on its days, a server's zone
/// (its own, the agent's offset, PNMT's), the canary and the waves (of N and N %), <i>Stop after</i> (N and N %), and the estimate.
/// </summary>
[TestClass]
public sealed class RolloutRulesTests
{
    private static readonly RolloutWindow Night = new("22:00", "02:00", []);

    [TestMethod]
    public void AWindowAcrossMidnightHoldsItsEveningAndTheMorningAfter()
    {
        var day = new DateTime(2026, 11, 27);
        Assert.IsFalse(RolloutRules.InWindow(Night, day.AddHours(21).AddMinutes(59)));
        Assert.IsTrue(RolloutRules.InWindow(Night, day.AddHours(22)));
        Assert.IsTrue(RolloutRules.InWindow(Night, day.AddHours(23).AddMinutes(59)));
        Assert.IsTrue(RolloutRules.InWindow(Night, day.AddDays(1).AddHours(1).AddMinutes(59)));
        Assert.IsFalse(RolloutRules.InWindow(Night, day.AddDays(1).AddHours(2)), "the end is out");
        Assert.IsTrue(RolloutRules.InWindow(null, day), "no window: any time");
        Assert.IsTrue(RolloutRules.InWindow(new RolloutWindow("08:00", "17:00", []), day.AddHours(12)));
        Assert.IsFalse(RolloutRules.InWindow(new RolloutWindow("08:00", "17:00", []), day.AddHours(17)));

        // The days are the evening's: Friday 27 Nov 2026's night runs into Saturday morning, Saturday evening isn't in.
        var friday = new RolloutWindow("22:00", "02:00", ["fri"]);
        Assert.AreEqual(DayOfWeek.Friday, day.DayOfWeek);
        Assert.IsTrue(RolloutRules.InWindow(friday, day.AddHours(23)));
        Assert.IsTrue(RolloutRules.InWindow(friday, day.AddDays(1).AddHours(1)), "Saturday 01:00 belongs to Friday's night");
        Assert.IsFalse(RolloutRules.InWindow(friday, day.AddDays(1).AddHours(23)), "Saturday's evening is another night");
        Assert.IsFalse(RolloutRules.InWindow(friday, day.AddHours(1)), "Friday 01:00 belongs to Thursday's night");
    }

    [TestMethod]
    public void TheWindowIsInEachServersZone()
    {
        var tokyo = ServerClock.Resolve("Asia/Tokyo", null);
        var newYork = ServerClock.Resolve("America/New_York", null);
        Assert.AreEqual("the server's", tokyo.Source);
        // 14:00 UTC is 23:00 in Tokyo, inside the night, and 09:00 in New York (EST), outside it; 04:00 UTC the other way round.
        var afternoon = new DateTime(2026, 11, 27, 14, 0, 0, DateTimeKind.Utc);
        Assert.IsTrue(RolloutRules.InWindow(Night, ServerClock.LocalNow(tokyo, afternoon)));
        Assert.IsFalse(RolloutRules.InWindow(Night, ServerClock.LocalNow(newYork, afternoon)));
        var morning = new DateTime(2026, 11, 28, 4, 0, 0, DateTimeKind.Utc);
        Assert.IsFalse(RolloutRules.InWindow(Night, ServerClock.LocalNow(tokyo, morning)));
        Assert.IsTrue(RolloutRules.InWindow(Night, ServerClock.LocalNow(newYork, morning)));
        // In summer New York is an hour on (EDT): 04:00 UTC is midnight there, still inside.
        Assert.IsTrue(RolloutRules.InWindow(Night, ServerClock.LocalNow(newYork, new DateTime(2026, 7, 15, 4, 0, 0, DateTimeKind.Utc))));
    }

    [TestMethod]
    public void AServersZoneIsItsOwnElseTheAgentsOffsetElsePnmts()
    {
        Assert.AreEqual("Europe/Zurich", ServerClock.Resolve("Europe/Zurich", null).Info.Id);
        // Windows reports its own ids; .NET reads them on Linux too.
        Assert.AreEqual(TimeSpan.FromHours(1), ServerClock.Resolve("W. Europe Standard Time", null).Info.GetUtcOffset(new DateTime(2026, 1, 10, 12, 0, 0, DateTimeKind.Utc)));
        var offset = ServerClock.Resolve("Mars/Olympus", new DateTimeOffset(2026, 11, 28, 4, 0, 0, TimeSpan.FromHours(-5)));
        Assert.AreEqual("UTC-05:00", offset.Name);
        Assert.AreEqual("the agent's offset", offset.Source);
        Assert.AreEqual(new DateTime(2026, 11, 27, 23, 0, 0), ServerClock.LocalNow(offset, new DateTime(2026, 11, 28, 4, 0, 0, DateTimeKind.Utc)));
        var pnmt = ServerClock.Resolve(null, null);
        Assert.AreEqual(Clock.TimeZone.Id, pnmt.Info.Id);
        Assert.AreEqual("PNMT's", pnmt.Source);
    }

    [TestMethod]
    public void TheCanaryGoesAloneThenTheWaves()
    {
        var o = new RolloutOptions(Canary: 1, WaveSize: 3);
        CollectionAssert.AreEqual(new[] { 1, 2, 2, 2, 3, 3, 3, 4 }, Enumerable.Range(0, 8).Select(i => RolloutRules.WaveOf(o, i, 8)).ToArray());
        Assert.AreEqual("Canary", RolloutRules.WaveLabel(o, 1));
        Assert.AreEqual("Wave 2", RolloutRules.WaveLabel(o, 2));
        var none = new RolloutOptions(Canary: 0, WaveSize: 2);
        CollectionAssert.AreEqual(new[] { 1, 1, 2, 2, 3 }, Enumerable.Range(0, 5).Select(i => RolloutRules.WaveOf(none, i, 5)).ToArray());
        Assert.AreEqual("Wave 1", RolloutRules.WaveLabel(none, 1));
        // 25 % of the 8 after the canary: waves of 2.
        var percent = new RolloutOptions(Canary: 1, WaveSize: 25, WavePercent: true);
        CollectionAssert.AreEqual(new[] { 1, 2, 2, 3, 3, 4, 4, 5, 5 }, Enumerable.Range(0, 9).Select(i => RolloutRules.WaveOf(percent, i, 9)).ToArray());
        Assert.AreEqual(1, RolloutRules.WaveOf(new RolloutOptions(Canary: 5), 0, 1), "a rollout of one is its canary");
    }

    [TestMethod]
    public void StopAfterCountsServersOrAShareOfThoseDone()
    {
        Assert.IsTrue(RolloutRules.Reached(new RolloutOptions(StopAfter: 1), 1, 1));
        Assert.IsFalse(RolloutRules.Reached(new RolloutOptions(StopAfter: 2), 1, 5));
        Assert.IsTrue(RolloutRules.Reached(new RolloutOptions(StopAfter: 2), 2, 5));
        Assert.IsFalse(RolloutRules.Reached(new RolloutOptions(StopAfter: 2), 0, 5));
        var share = new RolloutOptions(StopAfter: 20, StopAfterPercent: true);
        Assert.IsFalse(RolloutRules.Reached(share, 1, 10), "10 %");
        Assert.IsTrue(RolloutRules.Reached(share, 2, 10), "20 %");
    }

    [TestMethod]
    public void TheDefaultsAreThoseApprovedAndTheEstimateCountsWavesAndPauses()
    {
        var agent = RolloutOptions.Defaults(RolloutKind.AgentUpdate);
        Assert.AreEqual((1, 5, 2, 10, 5, 10, RolloutReboot.Never, 30, 1, RolloutOnFailure.Pause, RolloutOffline.WaitUntilEnd),
            (agent.Canary, agent.WaveSize, agent.Concurrency, agent.PauseMinutes, agent.BackMinutes, agent.StableMinutes, agent.Reboot, agent.QuietMinutes, agent.StopAfter,
                agent.OnFailure, agent.Offline));
        var os = RolloutOptions.Defaults(RolloutKind.OsUpdate);
        Assert.AreEqual((60, RolloutReboot.NextAllowed, true, 120, OsUpgradeMode(), true, false, false, true),
            (os.BackMinutes, os.Reboot, os.OnlyWhenNeeded, os.QuietMinutes, os.Mode, os.ListsFirst, os.IncludeRemovals, os.WarningsFail, os.ServicesCheck));
        // Canary 1, then 5 and 2: 1 + 3 + 1 rounds of 12 min (2 to update, 10 stable), and two pauses of 10.
        Assert.AreEqual(5 * 12 + 2 * 10, RolloutRules.EstimateMinutes(RolloutKind.AgentUpdate, agent, [1, 5, 2]));
    }

    private static Lib.Agent.OsUpgradeMode OsUpgradeMode() => Lib.Agent.OsUpgradeMode.Upgrade;
}
