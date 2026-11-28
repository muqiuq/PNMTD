using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Agents;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;
using PNMTD.Rollouts;
using PNMTD.Services.Events;
using PNMTD.Tests.Agents;
using PNMTD.Cli;

namespace PNMTD.Tests.Rollouts;

/// <summary>
/// Rollouts (docs/fix-run1-plan.md §8.4, §13 step 7), with simulated agents and a fake clock (whole seconds, six hours back, so nothing is left in
/// the future), the worker's rounds run by the tests: canary, waves, <i>At the same time</i> and the pause between waves; the window in each
/// server's zone; each failing check and <i>Stop after</i>, with 935 and 435 on the system sensor; offline servers under each option; the version
/// changing; reboots, only when needed; quiet while updating; a restart of PNMTD; the OS updates' cases; never together; the rights per kind.
/// </summary>
[TestClass]
public sealed class RolloutTests
{
    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["Agents:JoinRateLimitPerMinute"] = "1000",
        ["Agents:HelloTimeoutSeconds"] = "2",
        ["Agents:AgentDownloadBaseUrl"] = "http://127.0.0.1:9/releases/download",
    };

    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static Guid hostId;
    private static readonly List<Guid> Created = [];

    /// <summary>Each test's clock starts after the last one's: the system sensor's newest event is the newest test's.</summary>
    private static DateTimeOffset latest;

    private FakeTimeProvider clock = null!;

    private static string Version => ServerInfo.Version;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: Settings);
        admin = app.Client(Roles.Admin);
        hostId = await AgentHarness.CreateHostAsync(admin, "rollout-tests");
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await db.Hosts.Where(h => h.Id == hostId).ExecuteUpdateAsync(u => u.SetProperty(h => h.Enabled, false));
        }
        app.Dispose();
    }

    [TestInitialize]
    public void Freeze()
    {
        var now = DateTimeOffset.UtcNow.AddHours(-6);
        var start = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        clock = new FakeTimeProvider(start > latest ? start : latest.AddSeconds(1));
        Clock.Provider = clock;
    }

    /// <summary>Nothing of a test waits for a person afterwards, or is followed by the next test's rounds.</summary>
    [TestCleanup]
    public async Task Thaw()
    {
        if (clock.GetUtcNow() > latest)
        {
            latest = clock.GetUtcNow();
        }
        Clock.Provider = TimeProvider.System;
        // A local list: EF inlines a static readonly one into the query it caches.
        var mine = Created.ToList();
        await using var db = app.NewDb();
        await db.RolloutTargets.Where(t => mine.Contains(t.RolloutId) && RolloutWorker.OnTheWay.Contains(t.State))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.State, RolloutTargetState.Skipped).SetProperty(t => t.QuietUntil, (DateTime?)null));
        await db.RolloutTargets.Where(t => mine.Contains(t.RolloutId) && t.State == RolloutTargetState.Waiting)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.State, RolloutTargetState.Skipped));
        await db.Rollouts.Where(r => mine.Contains(r.Id) && (r.State != RolloutState.Done || r.NeedsPerson))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, RolloutState.Stopped).SetProperty(r => r.NeedsPerson, false));
        await db.AgentRemoteUpdates.Where(u => u.FinishedAt == null && db.RolloutTargets.Any(t => mine.Contains(t.RolloutId) && t.SensorId == u.SensorId))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.FinishedAt, DateTime.UtcNow.AddHours(-7)).SetProperty(x => x.State, AgentRemoteUpdateState.Lost));
    }

    private DateTimeOffset Now => clock.GetUtcNow();

    private void Advance(TimeSpan by) => clock.Advance(by);

    private static RolloutWorker Worker => app.Services.GetRequiredService<RolloutWorker>();

    /// <summary>A round, a second on: what it writes comes after what came before, as with a real clock.</summary>
    private async Task RoundAsync()
    {
        Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(await Worker.RoundAsync(CancellationToken.None));
    }

    // --- simulated servers -------------------------------------------------------------------------------------------------------

    private static AgentRightsSummary Rights(bool update = true, bool reboot = true, bool upgrade = true, bool fullUpgrade = true, bool lists = true) =>
        new("config.yaml", null, false, [], 0, [], false, [], 0, 60, false, false, null, new OsUpdatesRightsSummary(lists, upgrade, fullUpgrade, true),
            new RebootRightsSummary(reboot, true, ["04:00"], []), new RemoteUpdateRightsSummary(update));

    private static readonly IReadOnlyList<string> Capabilities =
        [AgentCapabilities.Collect, AgentCapabilities.Reboot, AgentCapabilities.RemoteUpdate, AgentCapabilities.OsUpdates];

    /// <summary>An agent that records PNMTD's requests and answers them: an update, a run, a reboot within a minute, or the refusal set for its type.</summary>
    private sealed class Handler(Func<DateTimeOffset> now) : IAgentSessionHandler
    {
        public ConcurrentQueue<(string Type, JsonElement Body)> Requests { get; } = new();

        public ConcurrentDictionary<string, string> Refuse { get; } = new();

        public Task OnConfigAsync(AgentConfig config, CancellationToken ct) => Task.CompletedTask;

        public Task<Ack> OnRequestAsync(AgentSession session, SignedContent request, CancellationToken ct)
        {
            Requests.Enqueue((request.Type, request.Body));
            return Task.FromResult(Refuse.TryGetValue(request.Type, out var why) ? new Ack(request.RequestId, false, why)
                : request.Type == AgentMessageTypes.RebootRequest ? new Ack(request.RequestId, true, null, now().AddMinutes(1))
                : new Ack(request.RequestId, true));
        }

        public void OnIgnored(string type, string reason)
        {
        }
    }

    private sealed class Sim(AgentHarness.Joined joined, Handler handler, AgentRightsSummary rights) : IAsyncDisposable
    {
        private AgentSession? session;
        private CancellationTokenSource? stop;
        private Task? receiving;

        public AgentHarness.Joined Joined { get; } = joined;

        public Handler Handler { get; } = handler;

        public AgentRightsSummary Rights { get; set; } = rights;

        public string Version { get; set; } = "1.2.0";

        public DateTimeOffset Boot { get; set; } = Clock.Provider.GetUtcNow().AddDays(-3);

        public DateTimeOffset? NextRebootAt { get; set; }

        public Guid Id => Joined.Grant.SensorId;

        public AgentSession Session => session ?? throw new InvalidOperationException("Offline.");

        public async Task ConnectAsync(AgentLastUpdate? last = null)
        {
            session = await AgentHarness.OpenAsync(app, Joined, rights: Rights, capabilities: Capabilities, version: Version, lastUpdate: last);
            stop = new CancellationTokenSource();
            receiving = session.RunAsync(Handler, stop.Token);
            await AgentHarness.EventuallyAsync(() => Task.FromResult(app.Services.GetRequiredService<AgentHub>().IsConnected(Id)));
        }

        /// <summary>The agent goes away (offline, or its updater stopped it).</summary>
        public async Task GoneAsync()
        {
            if (session is null)
            {
                return;
            }
            await stop!.CancelAsync();
            try
            {
                await receiving!;
            }
            catch (Exception)
            {
            }
            await session.DisposeAsync();
            stop.Dispose();
            session = null;
            await AgentHarness.EventuallyAsync(() => Task.FromResult(!app.Services.GetRequiredService<AgentHub>().IsConnected(Id)));
        }

        /// <summary>A heartbeat a second on (the hello sets the time seen too), with the agent's version, processed.</summary>
        public async Task BeatAsync()
        {
            ((FakeTimeProvider)Clock.Provider).Advance(TimeSpan.FromSeconds(1));
            var now = Clock.Provider.GetUtcNow();
            await Session.SendAsync(AgentMessageTypes.Heartbeat, AgentHarness.Heartbeat(Session, Boot) with
            {
                AgentTime = now, AgentVersion = Version, NextRebootAt = NextRebootAt,
            }, CancellationToken.None);
            await AgentHarness.EventuallyAsync(async () =>
            {
                await using var db = app.NewDb();
                return await db.Agents.AnyAsync(a => a.SensorId == Id && a.LastSeenAt == now.UtcDateTime);
            });
        }

        public async Task SendAsync<T>(string name, T section)
        {
            var message = AgentHarness.Section(name, section);
            await Session.SendAsync(AgentMessageTypes.Section, message, CancellationToken.None);
            await AgentHarness.EventuallyAsync(async () =>
            {
                await using var db = app.NewDb();
                return await db.AgentSections.AnyAsync(s => s.SensorId == Id && s.Section == name && s.Hash == message.Hash);
            });
        }

        public Guid LastUpdateRequest() => AgentJson.Deserialize<AgentUpdateRequest>(Handler.Requests.Last(r => r.Type == AgentMessageTypes.AgentUpdate).Body)!.RequestId;

        public int Count(string type) => Handler.Requests.Count(r => r.Type == type);

        /// <summary>The updater ran: the agent comes back with its outcome (the new version when it worked).</summary>
        public async Task UpdatedAsync(string version, AgentUpdateOutcome outcome = AgentUpdateOutcome.Updated, string? reason = null)
        {
            var id = LastUpdateRequest();
            var from = Version;
            await GoneAsync();
            if (outcome == AgentUpdateOutcome.Updated)
            {
                Version = version;
            }
            await ConnectAsync(new AgentLastUpdate(id, from, version, outcome, reason, Clock.Provider.GetUtcNow()));
            await AgentHarness.EventuallyAsync(async () => (await app.Services.GetRequiredService<AgentRemoteUpdates>().FindAsync(id, CancellationToken.None))?.Finished == true);
            await BeatAsync();
        }

        public OsUpdateRunRequest LastRun(OsUpdateKind kind) => Handler.Requests.Where(r => r.Type == AgentMessageTypes.OsUpdateRun)
            .Select(r => AgentJson.Deserialize<OsUpdateRunRequest>(r.Body)!).Last(r => r.Kind == kind);

        /// <summary>The agent reports the end of PNMT's last run of that kind.</summary>
        public async Task RunEndsAsync(OsUpdateKind kind, OsUpdateState state, bool rebootRequired = false, string? message = null)
        {
            var run = LastRun(kind);
            var now = Clock.Provider.GetUtcNow();
            var summary = OsUpdateSummary.Empty with
            {
                Upgraded = kind == OsUpdateKind.Upgrade ? [new PackageChange("libssl3", "amd64", "3.0.20", "3.0.22")] : [], RebootRequired = rebootRequired,
                ServicesToRestart = rebootRequired ? ["nginx.service"] : [],
            };
            await Session.SendAsync(AgentMessageTypes.OsUpdateResult, new OsUpdateResultMessage(run.RunId, kind, run.Mode, OsUpdateTrigger.Person, run.RequestedByName, state,
                state == OsUpdateState.Failed ? 100 : 0, summary, message, now.AddMinutes(-1), now, 0, ""), CancellationToken.None);
            await AgentHarness.EventuallyAsync(async () =>
            {
                await using var db = app.NewDb();
                return await db.OsUpdateRuns.AnyAsync(r => r.Id == run.RunId && r.State == state);
            });
        }

        public async ValueTask DisposeAsync() => await GoneAsync();
    }

    private async Task<Sim> JoinAsync(string hostname, AgentRightsSummary? rights = null)
    {
        var name = $"{hostname}-{Guid.NewGuid():N}"[..(hostname.Length + 7)];
        var token = await AgentHarness.TokenAsync(admin, hostId, name, AgentPlatform.Linux);
        var joined = await AgentHarness.JoinAsync(app, token.Token, name, AgentPlatform.Linux);
        var sim = new Sim(joined, new Handler(() => Clock.Provider.GetUtcNow()), rights ?? Rights());
        await sim.ConnectAsync();
        await sim.BeatAsync();
        return sim;
    }

    /// <summary>Pending packages, so an OS update takes the server; a full upgrade would remove <paramref name="removals"/>.</summary>
    private static OsUpdatesSection Pending(params string[] removals)
    {
        var packages = new[] { new PendingPackage("libssl3", "amd64", "3.0.20", "3.0.22", "openssl", "3.0.22", "3.0.20", "Debian-Security:12/oldstable-security", true, true) };
        return new OsUpdatesSection("debian:bookworm", DateTimeOffset.UtcNow.AddHours(-1), null, packages, 1, new AptPlan(1, 0, 0, 0, 1000, 100, [], AptPlan.HashOf([])),
            new AptPlan(1, 0, removals.Length, 0, 1000, 100, removals, AptPlan.HashOf(removals)), false, [], null, false, [], null, null, []);
    }

    private async Task<Sim> JoinLinuxAsync(string hostname, AgentRightsSummary? rights = null, params string[] removals)
    {
        var sim = await JoinAsync(hostname, rights);
        await sim.SendAsync(SectionNames.OsUpdates, Pending(removals));
        await AgentHarness.EventuallyAsync(async () =>
        {
            await using var db = app.NewDb();
            return await db.Agents.AnyAsync(a => a.SensorId == sim.Id && a.PendingUpdates > 0);
        });
        return sim;
    }

    // --- the API -----------------------------------------------------------------------------------------------------------------

    /// <summary>A rollout of these servers; <paramref name="name"/> "": the name PNMT makes.</summary>
    private static async Task<RolloutDetail> CreateAsync(RolloutKind kind, RolloutOptions? options, IEnumerable<Sim> servers, string? name = null, HttpClient? client = null)
    {
        var detail = await (await (client ?? admin).PostJsonAsync("/api/v1/rollouts",
            new RolloutRequest(kind, name == "" ? null : name ?? $"test-{Guid.NewGuid():N}"[..13], new RolloutServers(servers.Select(s => s.Id).ToList()), options)))
            .ReadAsync<RolloutDetail>();
        Created.Add(detail.Rollout.Id);
        return detail;
    }

    private static async Task<RolloutDetail> DetailAsync(Guid id) => await (await admin.GetAsync($"/api/v1/rollouts/{id}")).ReadAsync<RolloutDetail>();

    private static RolloutTargetView Target(RolloutDetail detail, Sim sim) => detail.Targets.Single(t => t.SensorId == sim.Id);

    private async Task<RolloutDetail> ActAsync(Guid id, string action)
    {
        Advance(TimeSpan.FromSeconds(1));
        return await (await admin.PostJsonAsync($"/api/v1/rollouts/{id}/{action}", new { })).ReadAsync<RolloutDetail>();
    }

    private static async Task<EventEntity?> SensorAsync()
    {
        await using var db = app.NewDb();
        var id = await db.Sensors.Where(s => s.Type == Lib.Models.Enum.SensorType.SYSTEM && s.Parameters == SystemSensorKeys.Rollouts).Select(s => (Guid?)s.Id).SingleOrDefaultAsync();
        return id is null ? null : await db.Events.AsNoTracking().Where(e => e.SensorId == id).OrderByDescending(e => e.Created).FirstOrDefaultAsync();
    }

    /// <summary>Agent updates: back within 5 minutes, then stable for 2.</summary>
    private static RolloutOptions Agents(int canary = 1, int waveSize = 5, int concurrency = 2, int pause = 10) =>
        RolloutOptions.Defaults(RolloutKind.AgentUpdate) with { Canary = canary, WaveSize = waveSize, Concurrency = concurrency, PauseMinutes = pause, StableMinutes = 2 };

    private static RolloutOptions Os() => RolloutOptions.Defaults(RolloutKind.OsUpdate) with { ListsFirst = false, StableMinutes = 2, Reboot = RolloutReboot.Never };

    /// <summary>The server came back on its version and stays stable: heartbeats through its stable period.</summary>
    private async Task StableAsync(params Sim[] sims)
    {
        await RoundAsync();
        Advance(TimeSpan.FromMinutes(1));
        foreach (var s in sims)
        {
            await s.BeatAsync();
        }
        Advance(TimeSpan.FromMinutes(1));
        foreach (var s in sims)
        {
            await s.BeatAsync();
        }
        await RoundAsync();
    }

    // --- canary, waves, concurrency, the pause ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheCanaryGoesAloneThenWavesTwoAtATimeAfterTheirPause()
    {
        var sims = new List<Sim>();
        for (var i = 1; i <= 5; i++)
        {
            sims.Add(await JoinAsync($"rl-wave{i}"));
        }
        try
        {
            var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(canary: 1, waveSize: 3, concurrency: 2, pause: 10), sims);
            CollectionAssert.AreEqual(new[] { 1, 2, 2, 2, 3 }, sims.Select(s => Target(detail, s).Wave).ToArray(), "the canary, a wave of 3, then the rest");
            Assert.AreEqual(Version, detail.LinuxVersion, "pinned at the start");

            await RoundAsync();
            Assert.AreEqual(1, sims[0].Count(AgentMessageTypes.AgentUpdate), "the canary first");
            Assert.IsTrue(sims.Skip(1).All(s => s.Count(AgentMessageTypes.AgentUpdate) == 0), "alone");
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutTargetState.Requested, Target(detail, sims[0]).State);
            Assert.AreEqual(RolloutState.Running, detail.Rollout.State);

            await sims[0].UpdatedAsync(Version);
            await RoundAsync();
            Assert.AreEqual(RolloutTargetState.Stable, Target(await DetailAsync(detail.Rollout.Id), sims[0]).State);
            await StableAsync(sims[0]);
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutTargetState.Done, Target(detail, sims[0]).State);
            Assert.IsTrue(sims.Skip(1).All(s => s.Count(AgentMessageTypes.AgentUpdate) == 0), "10 min between waves");

            Advance(TimeSpan.FromMinutes(10));
            foreach (var s in sims)
            {
                await s.BeatAsync();
            }
            await RoundAsync();
            Assert.AreEqual(1, sims[1].Count(AgentMessageTypes.AgentUpdate));
            Assert.AreEqual(1, sims[2].Count(AgentMessageTypes.AgentUpdate));
            Assert.AreEqual(0, sims[3].Count(AgentMessageTypes.AgentUpdate), "two at a time");
            Assert.AreEqual(RolloutTargetState.Waiting, Target(await DetailAsync(detail.Rollout.Id), sims[3]).State);

            await sims[1].UpdatedAsync(Version);
            await sims[2].UpdatedAsync(Version);
            await StableAsync(sims[1], sims[2]);
            Assert.AreEqual(1, sims[3].Count(AgentMessageTypes.AgentUpdate), "the wave's third once a place is free, without a pause");
            Assert.AreEqual(0, sims[4].Count(AgentMessageTypes.AgentUpdate));
            await sims[3].UpdatedAsync(Version);
            await StableAsync(sims[3]);
            Assert.AreEqual(0, sims[4].Count(AgentMessageTypes.AgentUpdate), "the next pause");
            Advance(TimeSpan.FromMinutes(10));
            await sims[4].BeatAsync();
            await RoundAsync();
            await sims[4].UpdatedAsync(Version);
            await StableAsync(sims[4]);

            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutState.Done, detail.Rollout.State);
            Assert.AreEqual(5, detail.Rollout.Counts.Done);
            var timeline = detail.Timeline.Select(l => l.Message).ToList();
            CollectionAssert.IsSubsetOf(new[] { "Canary started.", "Wave 2 started.", "Wave 3 started." }, timeline);
            Assert.IsTrue(timeline.Any(m => m.StartsWith("Done: 5 of 5 updated", StringComparison.Ordinal)));
            Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, (await SensorAsync())!.Code);
            await using var db = app.NewDb();
            Assert.AreEqual(1, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.RolloutStarted && a.TargetId == detail.Rollout.Id.ToString()));
        }
        finally
        {
            foreach (var s in sims)
            {
                await s.DisposeAsync();
            }
        }
    }

    // --- the window, in each server's zone --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheWindowAcrossMidnightIsEachServersOwn()
    {
        // 14:00 UTC: 23:00 in Tokyo, 09:00 or 10:00 in New York. The night window 22:00–02:00 is open in Tokyo only.
        clock = new FakeTimeProvider(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-2).AddHours(14), TimeSpan.Zero));
        Clock.Provider = clock;
        await using var tokyo = await JoinAsync("rl-tokyo");
        await using var newYork = await JoinAsync("rl-nyc");
        await tokyo.SendAsync(SectionNames.System, SimulatedLinux.System("rl-tokyo") with { Time = new LinuxTimeInfo("Asia/Tokyo", true, true, "chrony") });
        // New York's agent reports no zone: the offset of its next reboot (the agent's own computation) says it.
        newYork.NextRebootAt = new DateTimeOffset(DateTime.SpecifyKind(Now.UtcDateTime.AddHours(-5).Date.AddDays(1).AddHours(4), DateTimeKind.Unspecified),
            TimeSpan.FromHours(-5));
        await newYork.BeatAsync();
        var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(canary: 0, waveSize: 5) with { Window = new RolloutWindow("22:00", "02:00", []) }, [tokyo, newYork]);

        await RoundAsync();
        Assert.AreEqual(1, tokyo.Count(AgentMessageTypes.AgentUpdate), "23:00 in Tokyo");
        Assert.AreEqual(0, newYork.Count(AgentMessageTypes.AgentUpdate), "the morning in New York");
        detail = await DetailAsync(detail.Rollout.Id);
        StringAssert.Contains(Target(detail, newYork).Reason, "Waits for its window, 22:00–02:00 server time (UTC-05:00)");
        await tokyo.UpdatedAsync(Version);
        await StableAsync(tokyo);

        // 04:00 UTC the next day: 23:00 in New York.
        Advance(TimeSpan.FromHours(14) - TimeSpan.FromMinutes(2));
        await newYork.BeatAsync();
        await RoundAsync();
        Assert.AreEqual(1, newYork.Count(AgentMessageTypes.AgentUpdate), "now New York's night");
    }

    // --- failures, Stop after, 935 and 435 --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task NotBackInTimePausesWith935AndRetryTakesItAgain()
    {
        await using var first = await JoinAsync("rl-late");
        await using var second = await JoinAsync("rl-next");
        var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(canary: 1, pause: 0), [first, second], "late canary");
        await RoundAsync();
        Advance(TimeSpan.FromMinutes(6));
        await RoundAsync();

        detail = await DetailAsync(detail.Rollout.Id);
        var target = Target(detail, first);
        Assert.AreEqual(RolloutTargetState.Failed, target.State);
        Assert.AreEqual($"Not back on {Version} within 5 min.", target.Reason);
        Assert.AreEqual(RolloutState.Paused, detail.Rollout.State, "stop and pause after 1 failure (§14.2)");
        Assert.IsTrue(detail.Rollout.NeedsPerson);
        Assert.AreEqual(0, second.Count(AgentMessageTypes.AgentUpdate), "none starts");
        var sensor = (await SensorAsync())!;
        Assert.AreEqual(PNMTStatusCodes.ROLLOUT_PAUSED, sensor.Code, "a warning");
        StringAssert.Contains(sensor.Message, "Rollout \"late canary\" (agent update) paused and waits for a person: After 1 failure: ");
        StringAssert.Contains(sensor.Message, "rl-late", "its servers");

        // The update arrives late; Retry failed takes the server once more, and the rollout goes on.
        await first.UpdatedAsync(Version);
        detail = await ActAsync(detail.Rollout.Id, "retry");
        Assert.AreEqual(RolloutState.Running, detail.Rollout.State);
        Assert.AreEqual(RolloutTargetState.Waiting, Target(detail, first).State);
        var after = (await SensorAsync())!;
        Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, after.Code, $"a person acted: {after.Message} at {after.Created:O}, now {Now:O}");
        await RoundAsync();
        Assert.AreEqual(RolloutTargetState.Skipped, Target(await DetailAsync(detail.Rollout.Id), first).State, "it runs the version already");
        await RoundAsync();
        Assert.AreEqual(1, second.Count(AgentMessageTypes.AgentUpdate), "the next wave");
        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RolloutResumed && a.TargetId == detail.Rollout.Id.ToString() && a.Detail!.Contains("retry failed")));
    }

    [TestMethod]
    public async Task AnUnstableAWorseAndARolledBackServerEachFail()
    {
        await using var unstable = await JoinAsync("rl-unstable");
        await using var worse = await JoinAsync("rl-worse");
        await using var back = await JoinAsync("rl-back");
        var options = Agents(canary: 0, waveSize: 5, concurrency: 3) with { OnFailure = RolloutOnFailure.GoOn, StopAfter = 5 };
        var detail = await CreateAsync(RolloutKind.AgentUpdate, options, [unstable, worse, back]);
        await RoundAsync();
        await unstable.UpdatedAsync(Version);
        await worse.UpdatedAsync(Version);
        await back.UpdatedAsync(Version, AgentUpdateOutcome.RolledBack, $"{Version} did not start: back on 1.2.0.");
        await RoundAsync();

        // An agent problem while stable; a warning the server didn't have before.
        Advance(TimeSpan.FromMinutes(1));
        PNMTD.Tests.Api.V1.V1.AddEvents(app, unstable.Id, (Now.UtcDateTime, PNMTStatusCodes.LINUX_AGENT_PROBLEM, "the clock is off by 200 s"));
        await worse.BeatAsync();
        Advance(TimeSpan.FromMinutes(1));
        await worse.BeatAsync();
        Advance(TimeSpan.FromSeconds(1));
        PNMTD.Tests.Api.V1.V1.AddEvents(app, worse.Id, (Now.UtcDateTime, PNMTStatusCodes.LINUX_LOGIN_FAILURES + StatusCodeRules.WarningOffset, "3 failed logins for root"));
        await RoundAsync();

        detail = await DetailAsync(detail.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Failed, Target(detail, unstable).State);
        StringAssert.StartsWith(Target(detail, unstable).Reason, "An agent problem (461) since it came back: the clock is off");
        Assert.AreEqual(RolloutTargetState.Failed, Target(detail, worse).State);
        StringAssert.StartsWith(Target(detail, worse).Reason, "Worse than before its update: 964");
        Assert.AreEqual(RolloutTargetState.RolledBack, Target(detail, back).State);
        StringAssert.Contains(Target(detail, back).Reason, "did not start: back on 1.2.0");
        Assert.AreEqual(3, detail.Rollout.Counts.Failed);
        Assert.AreEqual(RolloutState.Done, detail.Rollout.State, "going on below Stop after, nothing left");
    }

    [TestMethod]
    public async Task GoingOnStopsAfterNFailuresWith435UntilMarkedHandled()
    {
        var sims = new List<Sim>();
        for (var i = 1; i <= 4; i++)
        {
            sims.Add(await JoinAsync($"rl-stop{i}"));
        }
        try
        {
            sims[0].Handler.Refuse[AgentMessageTypes.AgentUpdate] = "Not allowed on this server: agent_update.remote is false.";
            sims[1].Handler.Refuse[AgentMessageTypes.AgentUpdate] = "Not allowed on this server: agent_update.remote is false.";
            var options = Agents(canary: 0, waveSize: 1, concurrency: 1, pause: 0) with { OnFailure = RolloutOnFailure.GoOn, StopAfter = 2 };
            var detail = await CreateAsync(RolloutKind.AgentUpdate, options, sims, "stops after two");
            await RoundAsync();
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutTargetState.Refused, Target(detail, sims[0]).State);
            Assert.AreEqual(RolloutState.Running, detail.Rollout.State, "1 of 2: it goes on");
            await RoundAsync();
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutTargetState.Refused, Target(detail, sims[1]).State);
            Assert.AreEqual(RolloutState.Stopped, detail.Rollout.State);
            Assert.IsTrue(sims.Skip(2).All(s => Target(detail, s).State == RolloutTargetState.Skipped && s.Count(AgentMessageTypes.AgentUpdate) == 0));
            var sensor = (await SensorAsync())!;
            Assert.AreEqual(PNMTStatusCodes.ROLLOUT_STOPPED, sensor.Code);
            StringAssert.Contains(sensor.Message, "Rollout \"stops after two\" (agent update) stopped: After 2 failures:");

            detail = await ActAsync(detail.Rollout.Id, "stop");
            Assert.IsFalse(detail.Rollout.NeedsPerson, "marked handled");
            Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, (await SensorAsync())!.Code);
        }
        finally
        {
            foreach (var s in sims)
            {
                await s.DisposeAsync();
            }
        }
    }

    // --- offline servers ----------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task OfflineServersAreSkippedWaitedForUntilTheEndOrForHours()
    {
        foreach (var (choice, hours) in new[] { (RolloutOffline.Skip, 0), (RolloutOffline.WaitUntilEnd, 0), (RolloutOffline.WaitHours, 1) })
        {
            await using var online = await JoinAsync("rl-on");
            await using var offline = await JoinAsync("rl-off");
            await offline.GoneAsync();
            var options = Agents(canary: 0, waveSize: 5) with { Offline = choice, OfflineHours = Math.Max(1, hours) };
            var detail = await CreateAsync(RolloutKind.AgentUpdate, options, [offline, online]);
            await RoundAsync();
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(choice == RolloutOffline.Skip ? RolloutTargetState.Offline : RolloutTargetState.Waiting, Target(detail, offline).State, choice.ToString());
            Assert.AreEqual(RolloutTargetState.Requested, Target(detail, online).State, $"{choice}: the others go on");
            await online.UpdatedAsync(Version);
            await StableAsync(online);
            detail = await DetailAsync(detail.Rollout.Id);
            if (choice == RolloutOffline.WaitHours)
            {
                Assert.AreEqual(RolloutState.Running, detail.Rollout.State, "it waits for the offline one");
                Advance(TimeSpan.FromMinutes(61));
                await RoundAsync();
                detail = await DetailAsync(detail.Rollout.Id);
                Assert.AreEqual("Offline for more than 1 h.", Target(detail, offline).Reason);
            }
            Assert.AreEqual(RolloutTargetState.Offline, Target(detail, offline).State, choice.ToString());
            Assert.AreEqual(RolloutState.Done, detail.Rollout.State, choice.ToString());
            if (choice == RolloutOffline.WaitUntilEnd)
            {
                Assert.AreEqual("Still offline when the others were done.", Target(detail, offline).Reason);
            }
        }

        // Back before the end: taken.
        await using var slow = await JoinAsync("rl-slow");
        await using var returning = await JoinAsync("rl-ret");
        await returning.GoneAsync();
        var waiting = await CreateAsync(RolloutKind.AgentUpdate, Agents(canary: 0, waveSize: 5), [returning, slow]);
        await RoundAsync();
        await returning.ConnectAsync();
        await returning.BeatAsync();
        await RoundAsync();
        Assert.AreEqual(1, returning.Count(AgentMessageTypes.AgentUpdate), "back while the rollout runs");
        Assert.AreEqual(RolloutTargetState.Requested, Target(await DetailAsync(waiting.Rollout.Id), returning).State);
    }

    // --- the version changing -----------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AChangedVersionPausesTheRolloutAndResumeTakesIt()
    {
        await using var first = await JoinAsync("rl-ver1");
        await using var second = await JoinAsync("rl-ver2");
        var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(canary: 1, pause: 10), [first, second], "pinned");
        await RoundAsync();
        await first.UpdatedAsync(Version);
        await StableAsync(first);
        try
        {
            await using (var db = app.NewDb())
            {
                await db.AgentSettings.Where(s => s.Id == AgentSettingsEntity.SingletonId).ExecuteUpdateAsync(u => u.SetProperty(s => s.LinuxAgentVersion, "9.9.9"));
            }
            await RoundAsync();
            detail = await DetailAsync(detail.Rollout.Id);
            Assert.AreEqual(RolloutState.Paused, detail.Rollout.State);
            Assert.AreEqual($"PNMT offers 9.9.9 to Linux agents now, not {Version}. Resume takes the new version.", detail.Rollout.Reason);
            Assert.AreEqual(0, second.Count(AgentMessageTypes.AgentUpdate));
            Assert.AreEqual(PNMTStatusCodes.ROLLOUT_PAUSED, (await SensorAsync())!.Code);

            detail = await ActAsync(detail.Rollout.Id, "resume");
            Assert.AreEqual("9.9.9", detail.LinuxVersion);
            Advance(TimeSpan.FromMinutes(10));
            await second.BeatAsync();
            await RoundAsync();
            Assert.AreEqual("9.9.9", AgentJson.Deserialize<AgentUpdateRequest>(second.Handler.Requests.Single(r => r.Type == AgentMessageTypes.AgentUpdate).Body)!.Version);
            StringAssert.Contains((await DetailAsync(detail.Rollout.Id)).Timeline.Select(l => l.Message).First(m => m.StartsWith("Resumed", StringComparison.Ordinal)),
                $"Linux agents now get 9.9.9 (was {Version})");
        }
        finally
        {
            await using var db = app.NewDb();
            await db.AgentSettings.Where(s => s.Id == AgentSettingsEntity.SingletonId).ExecuteUpdateAsync(u => u.SetProperty(s => s.LinuxAgentVersion, (string?)null));
        }
    }

    // --- reboots, only when needed ----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task OnlyTheServersThatNeedOneRebootAndAreCheckedAgain()
    {
        await using var needs = await JoinLinuxAsync("rl-reboot");
        await using var fine = await JoinLinuxAsync("rl-noreboot");
        var options = Os() with { Canary = 0, Reboot = RolloutReboot.AsSoonAsAllowed, OnlyWhenNeeded = true };
        var detail = await CreateAsync(RolloutKind.OsUpdate, options, [needs, fine]);
        await RoundAsync();
        Assert.AreEqual(OsUpgradeMode.Upgrade, needs.LastRun(OsUpdateKind.Upgrade).Mode);
        StringAssert.StartsWith(needs.LastRun(OsUpdateKind.Upgrade).RequestedByName, $"rollout \"{detail.Rollout.Name}\", started by ");
        await needs.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Succeeded, rebootRequired: true);
        await fine.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Succeeded);
        await StableAsync(needs, fine);

        detail = await DetailAsync(detail.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Rebooting, Target(detail, needs).State);
        Assert.AreEqual("reboots within a minute", Target(detail, needs).Reboot);
        Assert.IsTrue(Target(detail, needs).RebootNeeded);
        Assert.AreEqual(RolloutTargetState.Done, Target(detail, fine).State, "no /run/reboot-required: no reboot");
        Assert.AreEqual(1, needs.Count(AgentMessageTypes.RebootRequest));
        Assert.AreEqual(0, fine.Count(AgentMessageTypes.RebootRequest));
        Assert.AreEqual(RolloutState.Running, detail.Rollout.State, "as soon as allowed: it waits for the boot");

        // The boot: its time moves, the checks run again.
        Advance(TimeSpan.FromMinutes(2));
        await needs.GoneAsync();
        needs.Boot = Now.AddSeconds(-40);
        await needs.ConnectAsync();
        await needs.BeatAsync();
        await RoundAsync();
        detail = await DetailAsync(detail.Rollout.Id);
        await using (var db = app.NewDb())
        {
            var row = await db.RolloutTargets.AsNoTracking().SingleAsync(t => t.RolloutId == detail.Rollout.Id && t.SensorId == needs.Id);
            var agent = await db.Agents.AsNoTracking().SingleAsync(a => a.SensorId == needs.Id);
            Assert.AreEqual(RolloutTargetState.Stable, Target(detail, needs).State,
                $"requested {row.RebootRequestedAt:O}, boot {agent.BootTime:O}, pending {agent.PendingReboot}, now {Now:O}, reason {row.Reason}");
        }
        StringAssert.StartsWith(Target(detail, needs).Reboot, "rebooted ");
        await StableAsync(needs);
        detail = await DetailAsync(detail.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Done, Target(detail, needs).State);
        Assert.AreEqual("Rebooted and checked again.", Target(detail, needs).Reason);
        Assert.AreEqual(RolloutState.Done, detail.Rollout.State);
    }

    // --- quiet while updating ------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheServersSensorIsQuietWhileItIsUpdated()
    {
        await using var sim = await JoinAsync("rl-quiet");
        using (var rule = await admin.PostJsonAsync("/api/v1/notification-rules", new
        {
            name = $"rollout-quiet-{Guid.NewGuid():N}", recipient = "pushover://uQiRzpo4DXghDmr9QzzfQu27cmVRs9", type = Lib.Models.Enum.NotificationRuleType.ALWAYS, enabled = true,
        }))
        {
            var created = await rule.ReadAsync<NotificationRuleDetail>();
            Assert.AreEqual(HttpStatusCode.NoContent, (await admin.PutAsync($"/api/v1/notification-rules/{created.Id}/sensors/{sim.Id}", null)).StatusCode);
        }
        try
        {
            var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(), [sim]);
            await RoundAsync();
            Assert.IsNotNull(Target(await DetailAsync(detail.Rollout.Id), sim).StartedAt);
            Advance(TimeSpan.FromSeconds(1));
            PNMTD.Tests.Api.V1.V1.AddEvents(app, sim.Id, (Now.UtcDateTime, PNMTStatusCodes.HEARTBEAT_MISSING, "no heartbeat while it updates"));
            ActivatorUtilities.CreateInstance<PNMTD.Tasks.NotificationTask>(app.Services).RunOnce();
            Assert.IsTrue(await NoActionAsync(sim.Id, PNMTStatusCodes.HEARTBEAT_MISSING), "quiet: the event is written, nothing is sent");

            await sim.UpdatedAsync(Version);
            await StableAsync(sim);
            Assert.AreEqual(RolloutTargetState.Done, Target(await DetailAsync(detail.Rollout.Id), sim).State);
            Advance(TimeSpan.FromSeconds(1));
            PNMTD.Tests.Api.V1.V1.AddEvents(app, sim.Id, (Now.UtcDateTime, PNMTStatusCodes.LINUX_AGENT_PROBLEM, "after its update"));
            ActivatorUtilities.CreateInstance<PNMTD.Tasks.NotificationTask>(app.Services).RunOnce();
            Assert.IsFalse(await NoActionAsync(sim.Id, PNMTStatusCodes.LINUX_AGENT_PROBLEM), "done: notifications again");
        }
        finally
        {
            await using var db = app.NewDb();
            await db.NotificationRules.Where(r => r.Name.StartsWith("rollout-quiet-")).ExecuteDeleteAsync();
        }
    }

    private static async Task<bool> NoActionAsync(Guid sensorId, int code)
    {
        await using var db = app.NewDb();
        return await db.NotificationRuleEvents.Where(n => n.Event.SensorId == sensorId && n.Event.Code == code).Select(n => n.NoAction).SingleAsync();
    }

    // --- a restart of PNMTD -------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ARestartOfPnmtdGoesOnWhereTheRolloutWas()
    {
        var sim = await JoinAsync("rl-restart");
        var detail = await CreateAsync(RolloutKind.AgentUpdate, Agents(), [sim]);
        await RoundAsync();
        var request = sim.LastUpdateRequest();
        await sim.GoneAsync();

        // PNMTD restarts; the agent comes back on the new version, to the new process.
        app.Dispose();
        app = new TestApp(settings: Settings);
        admin = app.Client(Roles.Admin);
        sim.Version = Version;
        await sim.ConnectAsync(new AgentLastUpdate(request, "1.2.0", Version, AgentUpdateOutcome.Updated, null, Now));
        await sim.BeatAsync();
        await StableAsync(sim);
        detail = await DetailAsync(detail.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Done, Target(detail, sim).State);
        Assert.AreEqual(RolloutState.Done, detail.Rollout.State);
        await sim.DisposeAsync();
    }

    // --- OS updates ---------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task OsUpdatesNotAllowedForTheModeOrWithChangedRemovalsAreRefused()
    {
        await using var noFull = await JoinLinuxAsync("rl-nofull", Rights(fullUpgrade: false));
        await using var removes = await JoinLinuxAsync("rl-removes", null, "libold1");
        await using var changed = await JoinLinuxAsync("rl-changed", null, "libold2");
        await using var refuses = await JoinLinuxAsync("rl-refuses");
        var options = Os() with { Mode = OsUpgradeMode.FullUpgrade, Canary = 0, Concurrency = 5 };
        var preview = await (await admin.PostJsonAsync("/api/v1/rollouts/preview",
            new RolloutRequest(RolloutKind.OsUpdate, null, new RolloutServers([noFull.Id, removes.Id, changed.Id, refuses.Id]), options))).ReadAsync<RolloutPreview>();
        StringAssert.Contains(preview.Skipped.Single(s => s.SensorId == noFull.Id).Reason, "os_updates.full_upgrade");
        StringAssert.Contains(preview.Skipped.Single(s => s.SensorId == removes.Id).Reason, "Its full upgrade would remove libold1");
        Assert.AreEqual(1, preview.Waves.SelectMany(w => w.Servers).Count(), "skip those that remove packages (the default)");

        // Taken with their removals; the agents refuse, one for its removals, one for the mode.
        changed.Handler.Refuse[AgentMessageTypes.OsUpdateRun] = "The plan changed since you looked at it (other packages would be removed): review it again.";
        refuses.Handler.Refuse[AgentMessageTypes.OsUpdateRun] = "Not allowed on this server: os_updates.full_upgrade is false in /etc/pnmt-agent/config.yaml.";
        var detail = await CreateAsync(RolloutKind.OsUpdate, options with { IncludeRemovals = true, OnFailure = RolloutOnFailure.GoOn, StopAfter = 5 },
            [noFull, removes, changed, refuses]);
        Assert.AreEqual(RolloutTargetState.Skipped, Target(detail, noFull).State);
        await RoundAsync();
        Assert.AreEqual(AptPlan.HashOf(["libold2"]), changed.LastRun(OsUpdateKind.Upgrade).RemovalsHash, "the preview's removals go along");
        detail = await DetailAsync(detail.Rollout.Id);
        var removalsChanged = Target(detail, changed);
        Assert.AreEqual(RolloutTargetState.Refused, removalsChanged.State);
        StringAssert.StartsWith(removalsChanged.Reason, "Refused (removals changed):");
        Assert.IsFalse(removalsChanged.Failure, "not a failure");
        Assert.AreEqual(RolloutTargetState.Refused, Target(detail, refuses).State);
        Assert.IsTrue(Target(detail, refuses).Failure);
        Assert.AreEqual(1, detail.Rollout.Counts.Failed);
        Assert.AreEqual(RolloutTargetState.Running, Target(detail, removes).State);
    }

    [TestMethod]
    public async Task FailedLostAndWarningsRunsAndTheTimeLimitWhileTheRunGoesOn()
    {
        await using var failed = await JoinLinuxAsync("rl-failed");
        await using var lost = await JoinLinuxAsync("rl-lost");
        await using var warns = await JoinLinuxAsync("rl-warns");
        await using var warnsFail = await JoinLinuxAsync("rl-warnsf");
        await using var slow = await JoinLinuxAsync("rl-slowrun");
        var goOn = Os() with { Canary = 0, Concurrency = 5, OnFailure = RolloutOnFailure.GoOn, StopAfter = 10 };
        var first = await CreateAsync(RolloutKind.OsUpdate, goOn, [failed, lost, warns, slow]);
        var second = await CreateAsync(RolloutKind.OsUpdate, goOn with { WarningsFail = true }, [warnsFail]);
        await RoundAsync();
        await failed.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Failed, message: "dpkg returned an error code (1)");
        await warns.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Warnings, message: "W: some index files failed to download");
        await warnsFail.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Warnings, message: "W: some index files failed to download");
        await using (var db = app.NewDb())
        {
            // The hourly sweep gave up on it.
            var run = lost.LastRun(OsUpdateKind.Upgrade).RunId;
            await db.OsUpdateRuns.Where(r => r.Id == run).ExecuteUpdateAsync(u => u.SetProperty(r => r.State, OsUpdateState.Lost).SetProperty(r => r.FinishedAt, Now.UtcDateTime)
                .SetProperty(r => r.Message, "The server didn't report back."));
        }
        await StableAsync(failed, lost, warns, warnsFail, slow);

        var detail = await DetailAsync(first.Rollout.Id);
        StringAssert.StartsWith(Target(detail, failed).Reason, "The run failed: dpkg returned an error code (1)");
        Assert.AreEqual(RolloutTargetState.Failed, Target(detail, lost).State);
        StringAssert.StartsWith(Target(detail, lost).Reason, "The run was lost");
        Assert.AreEqual(RolloutTargetState.Done, Target(detail, warns).State, "Warnings counts as done (the default)");
        Assert.AreEqual(OsUpdateState.Warnings, Target(detail, warns).Outcome);
        Assert.AreEqual(1, Target(detail, warns).Upgraded);
        Assert.AreEqual(RolloutTargetState.Running, Target(detail, slow).State);
        var other = await DetailAsync(second.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Failed, Target(other, warnsFail).State, "or as failed");

        Advance(TimeSpan.FromMinutes(59));
        await RoundAsync();
        detail = await DetailAsync(first.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Failed, Target(detail, slow).State);
        StringAssert.Contains(Target(detail, slow).Reason, "didn't end within 60 min; it goes on on the server");
        await using (var db = app.NewDb())
        {
            var run = slow.LastRun(OsUpdateKind.Upgrade).RunId;
            Assert.AreEqual(OsUpdateState.Running, await db.OsUpdateRuns.Where(r => r.Id == run).Select(r => r.State).SingleAsync(), "never killed");
        }
    }

    [TestMethod]
    public async Task TheListsGoFirstAndAServiceThatStoppedFailsTheServer()
    {
        await using var sim = await JoinLinuxAsync("rl-services");
        var services = SimulatedLinux.Services();
        await sim.SendAsync(SectionNames.Services, services);
        var detail = await CreateAsync(RolloutKind.OsUpdate, Os() with { ListsFirst = true }, [sim]);
        await RoundAsync();
        Assert.AreEqual(RolloutTargetState.Lists, Target(await DetailAsync(detail.Rollout.Id), sim).State, "apt-get update first");
        Assert.AreEqual(0, sim.Handler.Requests.Count(r => r.Type == AgentMessageTypes.OsUpdateRun && AgentJson.Deserialize<OsUpdateRunRequest>(r.Body)!.Kind == OsUpdateKind.Upgrade));
        await sim.RunEndsAsync(OsUpdateKind.Update, OsUpdateState.Succeeded);
        await RoundAsync();
        Assert.AreEqual(RolloutTargetState.Running, Target(await DetailAsync(detail.Rollout.Id), sim).State, "then the upgrade");
        await sim.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Succeeded);
        var stopped = services.Services.First(s => s.ActiveState == "active" && s.SubState == "running" && s.Class != LinuxServiceClass.Pnmt);
        await sim.SendAsync(SectionNames.Services, services with
        {
            Services = services.Services.Select(s => s.Name == stopped.Name ? s with { ActiveState = "failed", SubState = "failed", Pid = null } : s).ToList(),
        });
        await StableAsync(sim);
        detail = await DetailAsync(detail.Rollout.Id);
        Assert.AreEqual(RolloutTargetState.Failed, Target(detail, sim).State);
        Assert.AreEqual($"Ran before its update and doesn't now: {stopped.Name}.", Target(detail, sim).Reason);
        Assert.AreEqual(RolloutState.Paused, detail.Rollout.State);
    }

    // --- never together ---------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnAgentUpdateWaitsForAnOsUpdateAndTheOtherWayRound()
    {
        await using var sim = await JoinLinuxAsync("rl-together");
        // A person's run.
        var started = await (await admin.PostJsonAsync($"/api/v1/linux/servers/{sim.Id}/os-updates/upgrade", new OsUpdateUpgradeRequest(OsUpgradeMode.Upgrade, null)))
            .ReadAsync<OsUpdateStarted>();
        Assert.AreEqual(OsUpdateState.Running, started.State);
        var agents = await CreateAsync(RolloutKind.AgentUpdate, Agents(), [sim]);
        await RoundAsync();
        Assert.AreEqual(0, sim.Count(AgentMessageTypes.AgentUpdate));
        Assert.AreEqual("Waits for the OS update that runs on it.", Target(await DetailAsync(agents.Rollout.Id), sim).Reason);

        // A second rollout can't take a server that's in one.
        var conflict = await admin.PostJsonAsync("/api/v1/rollouts", new RolloutRequest(RolloutKind.OsUpdate, null, new RolloutServers([sim.Id]), Os()));
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        StringAssert.Contains(await conflict.Content.ReadAsStringAsync(), "a server is in one rollout at a time");

        await sim.RunEndsAsync(OsUpdateKind.Upgrade, OsUpdateState.Succeeded);
        await RoundAsync();
        Assert.AreEqual(1, sim.Count(AgentMessageTypes.AgentUpdate), "the run ended: now the agent");

        // And the other way round: a person's OS update while the agent updates.
        var refused = await admin.PostJsonAsync($"/api/v1/linux/servers/{sim.Id}/os-updates/upgrade", new OsUpdateUpgradeRequest(OsUpgradeMode.Upgrade, null));
        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
        StringAssert.Contains(await refused.Content.ReadAsStringAsync(), "agent_updating");
        await sim.UpdatedAsync(Version);
        await StableAsync(sim);
        Assert.AreEqual(RolloutState.Done, (await DetailAsync(agents.Rollout.Id)).Rollout.State);

        // An OS rollout waits while an agent update (not a rollout's) runs.
        await using var other = await JoinLinuxAsync("rl-together2");
        await using (var db = app.NewDb())
        {
            db.AgentRemoteUpdates.Add(new AgentRemoteUpdateEntity
            {
                Id = Guid.NewGuid(), SensorId = other.Id, FromVersion = "1.2.0", ToVersion = Version, RequestedByName = "someone", RequestedAt = Now.UtcDateTime,
                State = AgentRemoteUpdateState.Installing, StateAt = Now.UtcDateTime,
            });
            await db.SaveChangesAsync();
        }
        var os = await CreateAsync(RolloutKind.OsUpdate, Os(), [other]);
        await RoundAsync();
        Assert.AreEqual("Waits: its agent is updating.", Target(await DetailAsync(os.Rollout.Id), other).Reason);
        Assert.AreEqual(0, other.Count(AgentMessageTypes.OsUpdateRun));
    }

    // --- rights, presets, a single server's button ------------------------------------------------------------------------------

    [TestMethod]
    public async Task ServersRunStartsOsUpdateRolloutsAndOnlyManageAgentUpdateOnes()
    {
        await using var sim = await JoinLinuxAsync("rl-rights");
        var run = app.ClientWithRights("Servers:Run");
        var agentRequest = new RolloutRequest(RolloutKind.AgentUpdate, null, new RolloutServers([sim.Id]));
        var denied = await run.PostJsonAsync("/api/v1/rollouts", agentRequest);
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.AreEqual("missing_right", await PNMTD.Tests.Api.V1.V1.CodeOf(denied));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await run.PostJsonAsync("/api/v1/rollouts/preview", agentRequest)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await run.PostJsonAsync("/api/v1/rollouts/presets",
            new RolloutPresetRequest(RolloutKind.AgentUpdate, "night", RolloutOptions.Defaults(RolloutKind.AgentUpdate)))).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Monitoring:Edit").PostJsonAsync("/api/v1/rollouts",
            new RolloutRequest(RolloutKind.OsUpdate, null, new RolloutServers([sim.Id])))).StatusCode);

        var os = await CreateAsync(RolloutKind.OsUpdate, Os(), [sim], client: run);
        Assert.IsTrue(os.CanAct);
        var paused = await (await run.PostJsonAsync($"/api/v1/rollouts/{os.Rollout.Id}/pause", new { })).ReadAsync<RolloutDetail>();
        Assert.AreEqual(RolloutState.Paused, paused.Rollout.State);
        await (await run.PostJsonAsync($"/api/v1/rollouts/{os.Rollout.Id}/stop", new { })).ReadAsync<RolloutDetail>();

        // The single server's button (§8.3): an agent-update rollout of one with the preset Default, for Servers: Manage.
        var manage = app.ClientWithRights("Servers:Manage");
        var single = await CreateAsync(RolloutKind.AgentUpdate, null, [sim], "", manage);
        Assert.AreEqual(1, single.Targets.Count);
        StringAssert.EndsWith(single.Rollout.Name, $" to {Version}");
        Assert.AreEqual(RolloutRules.ForKind(RolloutKind.AgentUpdate, RolloutOptions.Defaults(RolloutKind.AgentUpdate)), single.Options, "the Default preset");
        var forbidden = await run.PostJsonAsync($"/api/v1/rollouts/{single.Rollout.Id}/pause", new { });
        Assert.AreEqual(HttpStatusCode.Forbidden, forbidden.StatusCode, "pausing an agent update needs Manage too");
        Assert.IsFalse((await (await run.GetAsync($"/api/v1/rollouts/{single.Rollout.Id}")).ReadAsync<RolloutDetail>()).CanAct);

        await using var db = app.NewDb();
        var audit = await db.AuditLog.AsNoTracking().Where(a => a.EventType == AuditEvents.RolloutStarted && (a.TargetId == os.Rollout.Id.ToString() || a.TargetId == single.Rollout.Id.ToString()))
            .Select(a => a.Detail).ToListAsync();
        Assert.IsTrue(audit.Any(d => d!.StartsWith("OS update \"", StringComparison.Ordinal)) && audit.Any(d => d!.StartsWith("agent update \"", StringComparison.Ordinal)), "with the kind");
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RolloutPaused && a.TargetId == os.Rollout.Id.ToString() && a.Outcome == AuditOutcome.Succeeded));
    }

    [TestMethod]
    public async Task EachKindHasItsDefaultPresetAndPresetsAreTheKindsToChange()
    {
        var presets = await (await admin.GetAsync("/api/v1/rollouts/presets")).ReadAsync<List<RolloutPresetItem>>();
        foreach (var kind in Enum.GetValues<RolloutKind>())
        {
            var preset = presets.Single(p => p.Kind == kind && p.IsDefault);
            Assert.AreEqual("Default", preset.Name);
            Assert.AreEqual(RolloutRules.ForKind(kind, RolloutOptions.Defaults(kind)), preset.Options, $"the migration's {kind} is §14.2's");
        }
        var run = app.ClientWithRights("Servers:Run");
        var name = $"Night {Guid.NewGuid():N}"[..14];
        var night = await (await run.PostJsonAsync("/api/v1/rollouts/presets", new RolloutPresetRequest(RolloutKind.OsUpdate, name,
            RolloutOptions.Defaults(RolloutKind.OsUpdate) with { Window = new RolloutWindow("22:00", "04:00", ["sat", "sun"]) }))).ReadAsync<RolloutPresetItem>();
        Assert.AreEqual("22:00", night.Options.Window!.From);
        var duplicate = await run.PostJsonAsync("/api/v1/rollouts/presets", new RolloutPresetRequest(RolloutKind.OsUpdate, name, RolloutOptions.Defaults(RolloutKind.OsUpdate)));
        Assert.AreEqual(HttpStatusCode.Conflict, duplicate.StatusCode);
        var defaultId = presets.Single(p => p.Kind == RolloutKind.OsUpdate && p.IsDefault).Id;
        Assert.AreEqual(HttpStatusCode.Conflict, (await run.DeleteAsync($"/api/v1/rollouts/presets/{defaultId}")).StatusCode, "the Default stays");
        Assert.AreEqual(HttpStatusCode.NoContent, (await run.DeleteAsync($"/api/v1/rollouts/presets/{night.Id}")).StatusCode);
        await using var db = app.NewDb();
        Assert.AreEqual(2, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.RolloutPresetChanged && a.Detail!.Contains(name)));
    }
}
