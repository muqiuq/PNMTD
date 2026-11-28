// The Linux agent's code runs here on any OS: its parsers and the shared core's decisions.
#pragma warning disable CA1416
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Core.Reboot;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Core.Update;
using PNMTD.Sensor.Linux.Rights;

namespace PNMTD.Tests.Linux;

/// <summary>
/// Reboots and updates from PNMT on the agents (docs/fix-run1-plan.md §7.2, §8.2, §9, §13 step 6): config.yaml with and without its
/// <c>reboot</c> and <c>agent_update</c> blocks and refused, the template, the line-based writer keeping comments, the local times across
/// daylight saving time, days and a missed time, the reboot's decisions and refusals with their texts, the remote update's request, files,
/// outcome and hello, the signed request types, and the guard that only <c>RemoteUpdateFeature</c> starts the updater in the service.
/// </summary>
[TestClass]
public sealed class RemoteAgentTests
{
    private static readonly TimeZoneInfo Zurich = TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    // --- config.yaml ---------------------------------------------------------------------------------------------------------

    [TestMethod]
    public void RebootsAreOnAt4WithoutABlockAndUpdatesFromPnmtOff()
    {
        var none = ConfigYaml.Parse("ssh_keys:\n  remove: false\n").Rights;
        Assert.IsTrue(none.Reboot.Allowed, "§14.1, question 9: rebootable at 04:00 by default.");
        Assert.IsFalse(none.Reboot.Anytime);
        CollectionAssert.AreEqual(new[] { new TimeOnly(4, 0) }, none.Reboot.At.ToArray());
        Assert.AreEqual(0, none.Reboot.Days.Count, "Every day.");
        Assert.IsFalse(none.RemoteUpdate.Allowed, "§8.1: off by default.");
        Assert.IsTrue(AgentRights.Defaults.Reboot.Allowed, "No file: the defaults, rebootable at 04:00.");
        Assert.IsFalse(AgentRights.Defaults.RemoteUpdate.Allowed);
        StringAssert.EndsWith(none.Describe(), "; reboots at 04:00, every day; updates from PNMT off");

        var summary = none.Summary();
        Assert.AreEqual(new RemoteUpdateRightsSummary(false), summary.RemoteUpdate);
        Assert.IsTrue(summary.Reboot!.Allowed);
        CollectionAssert.AreEqual(new[] { "04:00" }, summary.Reboot.At.ToArray());
    }

    [TestMethod]
    public void TheRebootBlockSetsTimesDaysAnytimeOrOffAndAWrongValueTurnsItOff()
    {
        var off = ConfigYaml.Parse("reboot:\n  allowed: false\n").Rights;
        Assert.IsFalse(off.Reboot.Allowed);
        Assert.AreEqual("reboots off", off.Reboot.Describe());

        var anytime = ConfigYaml.Parse("reboot:\n  anytime: true\n").Rights.Reboot;
        Assert.IsTrue(anytime is { Allowed: true, Anytime: true });

        var weekend = ConfigYaml.Parse("reboot:\n  allowed: true\n  at: [\"22:30\", \"04:00\"]\n  days: [sun, sat]\n").Rights;
        CollectionAssert.AreEqual(new[] { new TimeOnly(4, 0), new TimeOnly(22, 30) }, weekend.Reboot.At.ToArray(), "Ordered.");
        CollectionAssert.AreEquivalent(new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }, weekend.Reboot.Days.ToArray());
        Assert.AreEqual("reboots at 04:00 and 22:30 on sat and sun", weekend.Reboot.Describe());
        CollectionAssert.AreEqual(new[] { "sat", "sun" }, weekend.Summary().Reboot!.Days.ToArray(), "Monday first.");
        Assert.AreEqual(0, weekend.Warnings.Count, string.Join("; ", weekend.Warnings));

        var unquoted = ConfigYaml.Parse("reboot:\n  at: 05:15\n").Rights.Reboot;
        CollectionAssert.AreEqual(new[] { new TimeOnly(5, 15) }, unquoted.At.ToArray(), "One time without brackets.");

        foreach (var (yaml, warning) in new[]
        {
            ("reboot:\n  at: [\"25:00\"]\n", "reboot.at"),
            ("reboot:\n  days: [someday]\n", "reboot.days"),
            ("reboot:\n  allowed: yes\n", "reboot.allowed"),
            ("reboot: true\n", "reboot"),
        })
        {
            var rights = ConfigYaml.Parse(yaml).Rights;
            Assert.IsFalse(rights.Reboot.Allowed, $"{yaml}: off, as a list that restricts must never widen.");
            Assert.IsTrue(rights.Warnings.Any(w => w.StartsWith(warning, StringComparison.Ordinal)), $"{yaml}: {string.Join("; ", rights.Warnings)}");
        }
        var noTime = ConfigYaml.Parse("reboot:\n  at: []\n").Rights;
        Assert.IsTrue(noTime.Reboot.Allowed);
        Assert.IsTrue(noTime.Warnings.Any(w => w.Contains("lists no time", StringComparison.Ordinal)));
        Assert.IsNotNull(RemoteRefusals.Reboot(noTime, AgentPlatform.Linux), "No time: a request is refused.");
    }

    [TestMethod]
    public void AgentUpdateRemoteIsOnOnlyWhenTrueAndARefusedFileGrantsNeither()
    {
        Assert.IsTrue(ConfigYaml.Parse("agent_update:\n  remote: true\n").Rights.RemoteUpdate.Allowed);
        var typo = ConfigYaml.Parse("agent_update:\n  remote: yes\n  channel: beta\n").Rights;
        Assert.IsFalse(typo.RemoteUpdate.Allowed);
        Assert.IsTrue(typo.Warnings.Any(w => w.StartsWith("agent_update.remote", StringComparison.Ordinal)));
        Assert.IsTrue(typo.Warnings.Any(w => w.StartsWith("agent_update.channel", StringComparison.Ordinal)));

        foreach (var refused in new[] { ConfigYaml.Parse("[").Rights, AgentRights.RefusedBecause("it is writable by others") })
        {
            Assert.AreEqual(AgentRights.Refused, refused.Source);
            Assert.IsFalse(refused.Reboot.Allowed, "A refused file grants nothing: no reboots.");
            Assert.IsFalse(refused.RemoteUpdate.Allowed);
            StringAssert.StartsWith(RemoteRefusals.Reboot(refused, AgentPlatform.Linux), "Not allowed on this server: /etc/pnmt-agent/config.yaml is refused");
        }
    }

    [TestMethod]
    public void TheTemplateHasBothBlocksAsTheDefaults()
    {
        var template = File.ReadAllText(Path.Combine(FindRepository(), "PNMTD.Sensor.Linux", "Rights", "config.yaml"));
        var rights = ConfigYaml.Parse(template).Rights;
        Assert.AreEqual(0, rights.Warnings.Count, string.Join("; ", rights.Warnings));
        Assert.IsTrue(rights.Reboot is { Allowed: true, Anytime: false });
        CollectionAssert.AreEqual(new[] { new TimeOnly(4, 0) }, rights.Reboot.At.ToArray());
        Assert.IsFalse(rights.RemoteUpdate.Allowed);
        StringAssert.Contains(template, "reboot:");
        StringAssert.Contains(template, "agent_update:");
    }

    // --- the line-based writer (§9.1) ---------------------------------------------------------------------------------------

    private static string Template() => File.ReadAllText(Path.Combine(FindRepository(), "PNMTD.Sensor.Linux", "Rights", "config.yaml"));

    [TestMethod]
    public void TheWriterChangesOneLineAndKeepsEveryCommentAndItsColumn()
    {
        var template = Template();
        var edited = ConfigYamlEdit.Set(template, "reboot", [("allowed", "false")], template);
        var before = template.Split('\n');
        var after = edited.Split('\n');
        Assert.AreEqual(before.Length, after.Length, "Nothing added or lost.");
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != after[i]).ToList();
        Assert.AreEqual(1, changed.Count, "Only allowed's line.");
        Assert.AreEqual("  allowed: false                # PNMT may reboot this server", after[changed[0]]);
        Assert.AreEqual(before[changed[0]].IndexOf('#'), after[changed[0]].IndexOf('#'), "The comment stays in its column.");
        Assert.IsFalse(ConfigYaml.Parse(edited).Rights.Reboot.Allowed);

        var times = ConfigYamlEdit.Set(edited, "reboot", [("allowed", "true"), ("anytime", "false"), ("at", ConfigYamlEdit.List(["04:00", "22:30"], quoted: true)),
            ("days", ConfigYamlEdit.List(["sat", "sun"], quoted: false))], template);
        StringAssert.Contains(times, "  at: [\"04:00\", \"22:30\"]        # local times a reboot PNMT asks for waits for\n");
        StringAssert.Contains(times, "  days: [sat, sun]              # only on these days, e.g. [sat, sun]; empty: every day\n");
        var rights = ConfigYaml.Parse(times).Rights;
        CollectionAssert.AreEqual(new[] { new TimeOnly(4, 0), new TimeOnly(22, 30) }, rights.Reboot.At.ToArray());
        Assert.AreEqual(2, rights.Reboot.Days.Count);
        foreach (var line in template.Split('\n').Where(l => l.TrimStart().StartsWith('#') || l.Contains("ssh_keys", StringComparison.Ordinal)))
        {
            StringAssert.Contains(times, line, "Every comment and every other block stays.");
        }

        var remote = ConfigYamlEdit.Set(times, "agent_update", [("remote", "true")], template);
        StringAssert.Contains(remote, "  remote: true                  # PNMT may update this agent");
        StringAssert.Contains(remote, "                                # and rolled back if it doesn't run within 30 seconds", "A continued comment stays.");
        Assert.IsTrue(ConfigYaml.Parse(remote).Rights.RemoteUpdate.Allowed);
    }

    [TestMethod]
    public void TheWriterAddsAMissingBlockOrSettingFromTheTemplateAndRewritesListsAndInlineValues()
    {
        var template = Template();
        const string own = "# Ansible manages this file.\nssh_keys:\n  remove: true     # for deploy\n  users: [deploy]\n";
        var added = ConfigYamlEdit.Set(own, "reboot", [("allowed", "true"), ("anytime", "true")], template);
        StringAssert.StartsWith(added, own + "\nreboot:                         # on unless set to false here");
        StringAssert.Contains(added, "  anytime: true                 # true: right away, with a minute's notice");
        StringAssert.Contains(added, "  at: [\"04:00\"]", "The template's other settings come with the block.");
        var rights = ConfigYaml.Parse(added).Rights;
        Assert.IsTrue(rights.Keys.Remove, "The file's own settings stay.");
        Assert.IsTrue(rights.Reboot.Anytime);

        var missingKey = ConfigYamlEdit.Set("reboot:\n    allowed: true\n", "reboot", [("anytime", "true")], template);
        Assert.AreEqual("reboot:\n    allowed: true\n    anytime: true                 # true: right away, with a minute's notice; false: only at the times below\n",
            missingKey, "The block's own indentation, the template's comment.");

        var inline = ConfigYamlEdit.Set("reboot: false   # never\nlog_level: info\n", "reboot", [("allowed", "true")], template);
        Assert.AreEqual("reboot:   # never\n  allowed: true                 # PNMT may reboot this server\nlog_level: info\n", inline);
        Assert.IsTrue(ConfigYaml.Parse(inline).Rights.Reboot.Allowed);

        const string listed = "reboot:\n  at:\n    - \"04:00\"\n    # the backup runs at 3\n    - \"05:00\"\n  days: []\n";
        var flow = ConfigYamlEdit.Set(listed, "reboot", [("at", ConfigYamlEdit.List(["22:30"], quoted: true))], template);
        Assert.AreEqual("reboot:\n  at: [\"22:30\"]\n    # the backup runs at 3\n  days: []\n", flow, "The list's items go, its comment stays.");
        CollectionAssert.AreEqual(new[] { new TimeOnly(22, 30) }, ConfigYaml.Parse(flow).Rights.Reboot.At.ToArray());
    }

    // --- local times (§7.2) ---------------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheNextTimeKeepsToTheDaysAndToDaylightSavingTime()
    {
        TimeOnly[] four = [new(4, 0)];
        var saturday = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.FromHours(1));
        Assert.AreEqual(new DateTimeOffset(2026, 11, 29, 4, 0, 0, TimeSpan.FromHours(1)), LocalSchedule.Next(four, [], saturday, Zurich), "Today's passed: tomorrow.");
        Assert.AreEqual(new DateTimeOffset(2026, 11, 28, 22, 30, 0, TimeSpan.FromHours(1)), LocalSchedule.Next([new(4, 0), new(22, 30)], [], saturday, Zurich));
        Assert.AreEqual(new DateTimeOffset(2026, 12, 2, 4, 0, 0, TimeSpan.FromHours(1)), LocalSchedule.Next(four, [DayOfWeek.Wednesday], saturday, Zurich));
        Assert.AreEqual(new DateTimeOffset(2026, 12, 5, 4, 0, 0, TimeSpan.FromHours(1)), LocalSchedule.Next(four, [DayOfWeek.Saturday], saturday, Zurich),
            "The only day is today, its time passed: a week on.");
        Assert.IsNull(LocalSchedule.Next([], [], saturday, Zurich));

        // Zurich springs forward on 29 March 2026: 02:30 doesn't exist and moves an hour on; 04:00 is summer time.
        var springEve = new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.FromHours(1));
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 3, 30, 0, TimeSpan.FromHours(2)), LocalSchedule.Next([new(2, 30)], [], springEve, Zurich));
        Assert.AreEqual(new DateTimeOffset(2026, 3, 29, 4, 0, 0, TimeSpan.FromHours(2)), LocalSchedule.Next(four, [], springEve, Zurich));
        // ... and falls back on 25 October: 02:30 happens twice, the standard time's is taken; 04:00 is 03:00 UTC.
        var fallEve = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.FromHours(2));
        Assert.AreEqual(new DateTimeOffset(2026, 10, 25, 2, 30, 0, TimeSpan.FromHours(1)), LocalSchedule.Next([new(2, 30)], [], fallEve, Zurich));
        Assert.AreEqual(new DateTime(2026, 10, 25, 3, 0, 0, DateTimeKind.Utc), LocalSchedule.Next(four, [], fallEve, Zurich)!.Value.UtcDateTime);
        // New York changes on other days: 8 March and 1 November.
        Assert.AreEqual(new DateTimeOffset(2026, 3, 8, 3, 30, 0, TimeSpan.FromHours(-4)),
            LocalSchedule.Next([new(2, 30)], [], new DateTimeOffset(2026, 3, 7, 12, 0, 0, TimeSpan.FromHours(-5)), NewYork));
        Assert.AreEqual(new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
            LocalSchedule.Next(four, [], new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.FromHours(-4)), NewYork)!.Value.UtcDateTime);
        // In whatever zone the tests run in (PNMTD_TEST_TZ): the next 04:00 is a 04:00 there.
        var next = LocalSchedule.Next(four, [], DateTimeOffset.UtcNow, PNMTD.Lib.Helper.Clock.TimeZone)!.Value;
        Assert.AreEqual(new TimeOnly(4, 0), TimeOnly.FromDateTime(next.DateTime));
        Assert.IsTrue(next > DateTimeOffset.UtcNow && next - DateTimeOffset.UtcNow <= TimeSpan.FromHours(25));

        Assert.AreEqual(DayOfWeek.Saturday, LocalSchedule.ParseDay("Saturday"));
        Assert.AreEqual(DayOfWeek.Saturday, LocalSchedule.ParseDay("sat"));
        Assert.IsNull(LocalSchedule.ParseDay("satx"));
        Assert.IsNull(LocalSchedule.ParseDay("sa"));
    }

    [TestMethod]
    public void AMissedTimeWaitsForTheNextOneAndABootSinceTheRequestEndsIt()
    {
        var rights = RebootRights.Default;
        var requested = new DateTimeOffset(2026, 11, 28, 15, 0, 0, TimeSpan.FromHours(1));
        var at = new DateTimeOffset(2026, 11, 29, 4, 0, 0, TimeSpan.FromHours(1));
        var pending = new PendingReboot(Guid.NewGuid(), at, "alice", requested);
        var boot = requested.AddDays(-3);
        Assert.AreEqual(RebootStep.Nothing, RebootFeature.Decide(null, rights, at, boot, Zurich).Step);
        Assert.AreEqual(RebootStep.Wait, RebootFeature.Decide(pending, rights, at.AddMinutes(-1), boot, Zurich).Step);
        Assert.AreEqual(RebootStep.Reboot, RebootFeature.Decide(pending, rights, at.AddSeconds(20), boot, Zurich).Step);
        Assert.AreEqual(RebootStep.Reboot, RebootFeature.Decide(pending, rights, at.AddMinutes(59), boot, Zurich).Step, "Within the hour: still now.");
        var moved = RebootFeature.Decide(pending, rights, at.AddMinutes(61), boot, Zurich);
        Assert.AreEqual(RebootStep.Moved, moved.Step, "Missed by more than an hour (the server was off): never at an hour nobody chose.");
        Assert.AreEqual(at.AddDays(1), moved.Pending!.At);
        Assert.AreEqual(RebootStep.Done, RebootFeature.Decide(pending, rights, at.AddMinutes(61), requested.AddHours(2), Zurich).Step, "It booted since: done.");
        Assert.AreEqual(RebootStep.Dropped, RebootFeature.Decide(pending, RebootRights.Off, at, boot, Zurich).Step, "Turned off on the server since.");
        var started = pending with { StartedAt = at };
        Assert.AreEqual(RebootStep.Wait, RebootFeature.Decide(started, rights, at.AddMinutes(5), boot, Zurich).Step, "shutdown counts down.");
        Assert.AreEqual(RebootStep.Lost, RebootFeature.Decide(started, rights, at.AddMinutes(11), boot, Zurich).Step);
    }

    // --- the reboot feature -------------------------------------------------------------------------------------------------

    private sealed class FakeRebooter(DateTimeOffset boot) : IRebooter
    {
        public DateTimeOffset Boot { get; set; } = boot;

        public List<string> Reboots { get; } = [];

        public int Cancels { get; private set; }

        public DateTimeOffset BootTime() => Boot;

        public string? Reboot(string message)
        {
            Reboots.Add(message);
            return null;
        }

        public string? Cancel()
        {
            Cancels++;
            return null;
        }
    }

    private sealed class FixedRights(AgentRights rights) : IAgentRightsSource
    {
        public AgentRights Current { get; set; } = rights;

        public int Version => 0;
    }

    private static string Folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "pnmt-remote-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [TestMethod]
    public void ARebootRequestIsRefusedWithItsTextOrWaitsForItsTimeThenRebootsOnce()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var rebooter = new FakeRebooter(time.GetUtcNow().AddDays(-3));
        var rights = new FixedRights(AgentRights.Defaults with { RebootOrNull = RebootRights.Off });
        var store = new RebootStore(Folder());
        var feature = new RebootFeature(rights, AgentPlatform.Linux, rebooter, NullLogger.Instance, store, time, Zurich);

        var refused = feature.Request("r1", new RebootRequest(Guid.NewGuid(), "Anna Muster (amuster)"));
        Assert.IsFalse(refused.Ok);
        Assert.AreEqual("Not allowed on this server: reboot.allowed is false in /etc/pnmt-agent/config.yaml.", refused.Error);
        var windows = new RebootFeature(rights, AgentPlatform.Windows, rebooter, NullLogger.Instance, store, time, Zurich).Request("r2", new RebootRequest(Guid.NewGuid(), "x"));
        Assert.AreEqual("Not allowed on this server: reboots from PNMT are not allowed in the PNMT Sensor window's Remote tab.", windows.Error);
        Assert.IsNull(store.Read());

        rights.Current = AgentRights.Defaults;
        var id = Guid.NewGuid();
        var ack = feature.Request("r3", new RebootRequest(id, "Anna Muster (amuster)", "kernel update"));
        Assert.IsTrue(ack.Ok);
        Assert.AreEqual(new DateTimeOffset(2026, 11, 29, 4, 0, 0, TimeSpan.FromHours(1)), ack.At, "The next 04:00, Zurich time, with its offset.");
        Assert.AreEqual(id, store.Read()!.RequestId);
        var heartbeat = feature.OnHeartbeat(new Heartbeat(time.GetUtcNow(), rebooter.Boot, null, null, null, null, [], false, new Dictionary<string, string>(), 1, "1", 0));
        Assert.AreEqual(id, heartbeat.PendingReboot?.RequestId, "The heartbeat carries it.");
        Assert.AreEqual(ack.At, heartbeat.NextRebootAt);

        Assert.AreEqual(RebootStep.Wait, feature.Step().Step);
        time.SetUtcNow(new DateTimeOffset(2026, 11, 29, 3, 0, 30, TimeSpan.Zero));
        Assert.AreEqual(RebootStep.Reboot, feature.Step().Step);
        Assert.AreEqual("PNMT: reboot requested by Anna Muster (amuster): kernel update", rebooter.Reboots.Single());
        Assert.IsNotNull(store.Read()!.StartedAt);
        Assert.AreEqual(RebootStep.Wait, feature.Step().Step, "Once: the countdown runs.");
        Assert.AreEqual(1, rebooter.Reboots.Count);
        Assert.AreEqual(ack.At, feature.Request("r4", new RebootRequest(Guid.NewGuid(), "bob")).At, "Asked again while it counts down: that time.");

        rebooter.Boot = time.GetUtcNow().AddMinutes(1);
        time.Advance(TimeSpan.FromMinutes(3));
        Assert.IsNull(feature.OnHeartbeat(heartbeat).PendingReboot, "Booted: nothing pending any more.");
        Assert.AreEqual(RebootStep.Done, feature.Step().Step);
        Assert.IsNull(store.Read());
    }

    [TestMethod]
    public void AnytimeRebootsAtOnceAndACancelStopsTheCountdown()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var rebooter = new FakeRebooter(time.GetUtcNow().AddDays(-1));
        var rights = new FixedRights(AgentRights.Defaults with { RebootOrNull = RebootRights.Default with { Anytime = true } });
        var store = new RebootStore(Folder());
        var feature = new RebootFeature(rights, AgentPlatform.Linux, rebooter, NullLogger.Instance, store, time, Zurich);
        var id = Guid.NewGuid();
        var ack = feature.Request("r1", new RebootRequest(id, "alice"));
        Assert.AreEqual(time.GetUtcNow(), ack.At!.Value.ToUniversalTime());
        Assert.IsNull(feature.OnHeartbeat(new Heartbeat(time.GetUtcNow(), rebooter.Boot, null, null, null, null, [], false, new Dictionary<string, string>(), 1, "1", 0))
            .NextRebootAt, "At any time: no next time to show.");
        Assert.AreEqual(RebootStep.Reboot, feature.Step().Step);

        var other = feature.Cancel("c1", new RebootCancelRequest(Guid.NewGuid(), "bob"));
        Assert.IsFalse(other.Ok, "Another request's id.");
        StringAssert.StartsWith(other.Error, "Another reboot is pending, asked for by alice");
        Assert.IsTrue(feature.Cancel("c2", new RebootCancelRequest(id, "bob")).Ok);
        Assert.AreEqual(1, rebooter.Cancels, "shutdown -c, as it counted down.");
        Assert.IsNull(store.Read());
        Assert.IsTrue(feature.Cancel("c3", new RebootCancelRequest(null, "bob")).Ok, "Nothing pending: fine.");
    }

    // --- updates from PNMT --------------------------------------------------------------------------------------------------

    private sealed class FakeLauncher : IUpdateLauncher
    {
        public List<Guid> Started { get; } = [];

        public string? Refuse { get; set; }

        public string? Start(Guid requestId)
        {
            Started.Add(requestId);
            return Refuse;
        }

        public bool? Running(Guid requestId) => false;
    }

    private static UpdateOffer Offer(string version) =>
        new(version, false, AgentDownloadAssets.LinuxX64, new DownloadAsset(AgentDownloadAssets.LinuxX64, 1000, new string('a', 64)), true, false);

    [TestMethod]
    public async Task AnUpdateRequestIsRefusedWithItsTextsOrKeptAndTheUpdaterStarted()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var rights = new FixedRights(AgentRights.Defaults);
        var launcher = new FakeLauncher();
        var files = new RemoteUpdateFiles(Folder());
        var offered = "1.34.0";
        var feature = new RemoteUpdateFeature(rights, AgentPlatform.Linux, "1.33.0", launcher, _ => Task.FromResult(Offer(offered)), files, time, NullLogger.Instance);
        Assert.AreEqual(AgentCapabilities.RemoteUpdate, feature.Capabilities.Single());

        async Task<Ack> Ask(string version) => await feature.RequestAsync("r", new AgentUpdateRequest(Guid.NewGuid(), version, "alice"), CancellationToken.None);
        Assert.AreEqual("Not allowed on this server: agent_update.remote is false in /etc/pnmt-agent/config.yaml.", (await Ask("1.34.0")).Error);
        var windows = new RemoteUpdateFeature(rights, AgentPlatform.Windows, "1.33.0", launcher, _ => Task.FromResult(Offer(offered)), files, time, NullLogger.Instance);
        Assert.AreEqual("Not allowed on this server: updates from PNMT are not allowed in the PNMT Sensor window's Remote tab.",
            (await windows.RequestAsync("r", new AgentUpdateRequest(Guid.NewGuid(), "1.34.0", "alice"), CancellationToken.None)).Error);

        rights.Current = AgentRights.Defaults with { RemoteUpdateOrNull = RemoteUpdateRights.On };
        Assert.AreEqual("This agent runs 1.33.0 already.", (await Ask("1.33.0")).Error);
        offered = "1.35.0";
        Assert.AreEqual("PNMT offers 1.35.0 to Linux agents now, not 1.34.0: the request is out of date.", (await Ask("1.34.0")).Error, "§8.2: the offer changed in between.");
        Assert.AreEqual(0, launcher.Started.Count);
        Assert.IsNull(files.ReadRequest());

        offered = "1.34.0";
        var id = Guid.NewGuid();
        var ack = await feature.RequestAsync("r", new AgentUpdateRequest(id, "1.34.0", "alice"), CancellationToken.None);
        Assert.IsTrue(ack.Ok, ack.Error);
        Assert.AreEqual(id, launcher.Started.Single());
        Assert.AreEqual(new RemoteUpdateRequestFile(id, "1.33.0", "1.34.0", "alice", time.GetUtcNow()), files.ReadRequest());
        StringAssert.StartsWith((await Ask("1.34.0")).Error, "An update to 1.34.0 is running already, asked for by alice");

        launcher.Refuse = "systemd-run is not installed";
        files.DeleteRequest();
        Assert.AreEqual("The update could not start: systemd-run is not installed", (await Ask("1.34.0")).Error);
        Assert.IsNull(files.ReadRequest(), "Nothing started: nothing kept.");
    }

    [TestMethod]
    public async Task TheUpdaterRecordsItsStepsAndOutcomeAndTheNewVersionItsSuccess()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.Zero));
        var files = new RemoteUpdateFiles(Folder());
        var id = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(id, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        Assert.AreEqual(2, (await RemoteUpdateRun.RunAsync(files, Guid.NewGuid(), (_, _) => Task.FromResult("1.34.0"), time)).ExitCode, "Another request's id.");

        var seen = new List<string>();
        var (code, line) = await RemoteUpdateRun.RunAsync(files, id, (version, stage) =>
        {
            Assert.AreEqual("1.34.0", version, "The version PNMT asked for.");
            foreach (var step in AgentUpdateSteps.All)
            {
                stage(step);
                seen.Add(files.ReadProgress()!.Step);
            }
            return Task.FromResult(version);
        }, time);
        Assert.AreEqual(0, code, line);
        CollectionAssert.AreEqual(AgentUpdateSteps.All.ToArray(), seen.ToArray());
        Assert.AreEqual(new AgentLastUpdate(id, "1.33.0", "1.34.0", AgentUpdateOutcome.Updated, null, time.GetUtcNow()), files.ReadLast());
        Assert.IsNull(files.ReadRequest());
        Assert.IsNull(files.ReadProgress());

        var rolledBack = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(rolledBack, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        var result = await RemoteUpdateRun.RunAsync(files, rolledBack, (_, _) => throw new RolledBackException("1.34.0 did not start: back on 1.33.0."), time);
        Assert.AreEqual(AgentUpdate.RolledBackExitCode, result.ExitCode);
        Assert.AreEqual(AgentUpdateOutcome.RolledBack, files.ReadLast()!.Outcome);
        Assert.AreEqual("1.34.0 did not start: back on 1.33.0.", files.ReadLast()!.Reason);

        var failed = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(failed, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        Assert.AreEqual(1, (await RemoteUpdateRun.RunAsync(files, failed, (_, _) => throw new InvalidOperationException("PNMT's manifest is not signed with the key pinned at the join: refused."), time)).ExitCode);
        Assert.AreEqual(new AgentLastUpdate(failed, "1.33.0", "1.34.0", AgentUpdateOutcome.Failed, "PNMT's manifest is not signed with the key pinned at the join: refused.", time.GetUtcNow()),
            files.ReadLast());

        // The new version records its own success at start, so its first hello says so; the updater's later "updated" keeps it.
        var settled = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(settled, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        var feature = new RemoteUpdateFeature(new FixedRights(AgentRights.Defaults), AgentPlatform.Linux, "1.34.0", new FakeLauncher(), _ => Task.FromResult(Offer("1.34.0")),
            files, time, NullLogger.Instance);
        Assert.AreEqual(new AgentLastUpdate(settled, "1.33.0", "1.34.0", AgentUpdateOutcome.Updated, null, time.GetUtcNow()), feature.LastUpdate);
        Assert.AreEqual(0, feature.HelloVersion);
        files.Finish(new RemoteUpdateRequestFile(settled, "1.33.0", "1.34.0", "alice", time.GetUtcNow()), AgentUpdateOutcome.Updated, null, time.GetUtcNow().AddMinutes(1));
        Assert.AreEqual(time.GetUtcNow(), files.ReadLast()!.At, "Recorded once.");

        // The old version, when it runs again after a rollback: the outcome arrives later, and the hello changes (a reconnect).
        var old = new RemoteUpdateFeature(new FixedRights(AgentRights.Defaults), AgentPlatform.Linux, "1.33.0", new FakeLauncher(), _ => Task.FromResult(Offer("1.34.0")),
            files, time, NullLogger.Instance);
        var again = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(again, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        old.Look();
        Assert.AreEqual(0, old.HelloVersion, "Still running: nothing new.");
        files.Finish(files.ReadRequest()!, AgentUpdateOutcome.RolledBack, "it did not run within 30 seconds", time.GetUtcNow());
        old.Look();
        Assert.AreEqual(1, old.HelloVersion);
        Assert.AreEqual(AgentUpdateOutcome.RolledBack, old.LastUpdate!.Outcome);

        // An updater that never reports: failed after 30 minutes.
        var lost = Guid.NewGuid();
        files.WriteRequest(new RemoteUpdateRequestFile(lost, "1.33.0", "1.34.0", "alice", time.GetUtcNow()));
        time.Advance(TimeSpan.FromMinutes(31));
        old.Look();
        Assert.AreEqual(AgentUpdateOutcome.Failed, files.ReadLast()!.Outcome);
        Assert.AreEqual(lost, files.ReadLast()!.RequestId);
    }

    // --- the protocol and the guard --------------------------------------------------------------------------------------------

    [TestMethod]
    public void TheNewRequestsAreSignedRequestsAndTheProgressIsNot()
    {
        foreach (var type in new[] { AgentMessageTypes.RebootRequest, AgentMessageTypes.RebootCancel, AgentMessageTypes.AgentUpdate })
        {
            Assert.IsTrue(AgentMessageTypes.SignedRequests.Contains(type), $"{type}: without it, the agent ignores the request.");
        }
        Assert.IsFalse(AgentMessageTypes.SignedRequests.Contains(AgentMessageTypes.AgentUpdateProgress), "The agent sends it.");
        Assert.AreEqual("reboot.v1", AgentCapabilities.Reboot);
        Assert.AreEqual("update.remote.v1", AgentCapabilities.RemoteUpdate);
    }

    /// <summary>
    /// docs/agent-update-plan.md §7 (R4), with docs/fix-run1-plan.md §8.1's exception: in the agents, only the command lines, the window and
    /// the updaters themselves install anything; the service starts the updater only through <see cref="IUpdateLauncher"/>, and only
    /// <c>RemoteUpdateFeature</c> calls a launcher.
    /// </summary>
    [TestMethod]
    public void OnlyRemoteUpdateFeatureStartsTheUpdaterFromTheService()
    {
        var root = FindRepository();
        var installing = new Regex(@"\bUpdater\.(UpdateAsync|InstallSelf|Rollback)\b|\bAgentUpdate\.DownloadAsync\b|""update-install""|RemoteUpdateRun\.RunAsync");
        var launching = new Regex(@"\.Start\(\s*request\.RequestId\s*\)|\bIUpdateLauncher\b|\b(SystemdUpdateLauncher|TaskUpdateLauncher)\b");
        string[] mayInstall =
        [
            "PNMTD.Sensor.Linux/Program.cs", "PNMTD.Sensor.Windows/Program.cs", "PNMTD.Sensor.Linux/Update/Updater.cs", "PNMTD.Sensor.Windows/Service/Updater.cs",
            "PNMTD.Sensor.Windows/Ui/StatusView.cs", "PNMTD.Sensor.Core/Update/AgentUpdate.cs", "PNMTD.Sensor.Core/Update/RemoteUpdateFeature.cs",
        ];
        string[] mayLaunch =
        [
            "PNMTD.Sensor.Core/Update/RemoteUpdateFeature.cs", "PNMTD.Sensor.Linux/Platform/LinuxRemote.cs", "PNMTD.Sensor.Windows/Service/WindowsRemote.cs",
            // The registrations, and the uninstaller's clean-up of finished tasks.
            "PNMTD.Sensor.Linux/Program.cs", "PNMTD.Sensor.Windows/Program.cs", "PNMTD.Sensor.Windows/Join/Uninstaller.cs",
        ];
        var offenders = new List<string>();
        foreach (var project in new[] { "PNMTD.Sensor.Core", "PNMTD.Sensor.Linux", "PNMTD.Sensor.Windows" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                var text = File.ReadAllText(file);
                if (installing.IsMatch(text) && !mayInstall.Contains(relative))
                {
                    offenders.Add($"{relative} installs: {installing.Match(text).Value}");
                }
                if (launching.IsMatch(text) && !mayLaunch.Contains(relative))
                {
                    offenders.Add($"{relative} launches: {launching.Match(text).Value}");
                }
            }
        }
        Assert.AreEqual(0, offenders.Count, string.Join("\n", offenders));
        // And in the feature, the launcher starts only after the machine's rights were checked.
        var feature = File.ReadAllText(Path.Combine(root, "PNMTD.Sensor.Core", "Update", "RemoteUpdateFeature.cs"));
        Assert.IsTrue(feature.IndexOf("RemoteRefusals.Update(Rights", StringComparison.Ordinal) < feature.IndexOf("launcher.Start(", StringComparison.Ordinal));
        Assert.AreEqual(1, Regex.Matches(feature, @"launcher\.Start\(").Count);
    }

    private static string FindRepository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PNMTD.slnx")))
        {
            folder = folder.Parent;
        }
        return folder?.FullName ?? throw new InvalidOperationException("The repository wasn't found.");
    }
}
