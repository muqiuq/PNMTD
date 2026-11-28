using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Agents;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Agents;

/// <summary>
/// Reboots and agent updates PNMT asks for (docs/fix-run1-plan.md §7.3, §8.2, §8.3, §13 step 6), with simulated agents: a reboot asked for,
/// its time from the agent, kept and shown, cancelled, and the restart after it naming who asked; an update asked for, followed by its steps
/// and ended by the next hello's outcome (updated, rolled back); each refused with its reason for an older agent, a machine that doesn't
/// allow it, an offline agent and the agent's own refusal; the rights (Servers: Run, Servers: Manage) and the audit and agent log entries.
/// </summary>
[TestClass]
public sealed class AgentRemoteTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static Guid hostId;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>
        {
            ["Agents:JoinRateLimitPerMinute"] = "1000",
            ["Agents:HelloTimeoutSeconds"] = "2",
            ["Agents:AgentDownloadBaseUrl"] = "http://127.0.0.1:9/releases/download",
        });
        admin = app.Client(Roles.Admin);
        hostId = await AgentHarness.CreateHostAsync(admin, "agent-remote-tests");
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

    private static readonly IReadOnlyList<string> Remote = [AgentCapabilities.Collect, AgentCapabilities.Reboot, AgentCapabilities.RemoteUpdate];

    private static AgentRightsSummary Rights(bool reboot = true, bool update = true, bool anytime = false) => new("config.yaml", null, false, [], 0, [], false, [], 0, 60,
        false, false, null, new OsUpdatesRightsSummary(true, true, true, true), new RebootRightsSummary(reboot, anytime, ["04:00"], []), new RemoteUpdateRightsSummary(update));

    /// <summary>An agent that records PNMTD's requests and answers them: a reboot at <see cref="At"/>, or <see cref="Refuse"/>'s reason.</summary>
    private sealed class Handler : IAgentSessionHandler
    {
        public ConcurrentQueue<(string Type, JsonElement Body)> Requests { get; } = new();

        public string? Refuse { get; set; }

        public DateTimeOffset At { get; set; } = new(DateTime.UtcNow.Date.AddDays(1).AddHours(4), TimeSpan.Zero);

        public Task OnConfigAsync(AgentConfig config, CancellationToken ct) => Task.CompletedTask;

        public Task<Ack> OnRequestAsync(AgentSession session, SignedContent request, CancellationToken ct)
        {
            Requests.Enqueue((request.Type, request.Body));
            return Task.FromResult(Refuse is { } why ? new Ack(request.RequestId, false, why)
                : request.Type == AgentMessageTypes.RebootRequest ? new Ack(request.RequestId, true, null, At)
                : new Ack(request.RequestId, true));
        }

        public void OnIgnored(string type, string reason)
        {
        }
    }

    private sealed record Server(AgentHarness.Joined Joined, AgentSession Session, Handler Handler, CancellationTokenSource Stop, Task Receiving) : IAsyncDisposable
    {
        private bool disposed;

        public Guid Id => Joined.Grant.SensorId;

        /// <summary>The agent goes away (offline, or its updater stopped it); twice is fine.</summary>
        public async ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            await Stop.CancelAsync();
            try
            {
                await Receiving;
            }
            catch (Exception)
            {
            }
            await Session.DisposeAsync();
            Stop.Dispose();
        }
    }

    private static async Task<Server> OpenAsync(AgentHarness.Joined joined, AgentRightsSummary? rights, IReadOnlyList<string>? capabilities = null, string version = "1.2.0",
        AgentLastUpdate? last = null)
    {
        var session = await AgentHarness.OpenAsync(app, joined, rights: rights, capabilities: capabilities ?? Remote, version: version, lastUpdate: last);
        var handler = new Handler();
        var stop = new CancellationTokenSource();
        return new Server(joined, session, handler, stop, session.RunAsync(handler, stop.Token));
    }

    private static async Task<Server> JoinAsync(string hostname, AgentRightsSummary? rights, IReadOnlyList<string>? capabilities = null,
        AgentPlatform platform = AgentPlatform.Linux)
    {
        var token = await AgentHarness.TokenAsync(admin, hostId, null, platform);
        var joined = await AgentHarness.JoinAsync(app, token.Token, hostname, platform);
        return await OpenAsync(joined, rights, capabilities);
    }

    private static async Task<AgentServerDetail> DetailAsync(Guid id) => await (await admin.GetAsync($"/api/v1/agents/servers/{id}")).ReadAsync<AgentServerDetail>();

    private static async Task<(HttpStatusCode Status, string Code, string Detail)> ProblemAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return (response.StatusCode, json.TryGetProperty("code", out var code) ? code.GetString() ?? "" : "", json.TryGetProperty("detail", out var d) ? d.GetString() ?? "" : "");
    }

    private static async Task<List<AuditLogEntity>> AuditAsync(Guid sensorId, string type)
    {
        await using var db = app.NewDb();
        // The refused requests are entries too, failed ones.
        return await db.AuditLog.AsNoTracking().Where(a => a.EventType == type && a.TargetId == sensorId.ToString() && a.Outcome == AuditOutcome.Succeeded).ToListAsync();
    }

    private static async Task<List<AgentLogEntity>> LogAsync(Guid sensorId)
    {
        await using var db = app.NewDb();
        return await db.AgentLog.AsNoTracking().Where(l => l.SensorId == sensorId).OrderByDescending(l => l.At).ToListAsync();
    }

    // --- reboots (§7.3) -----------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ARebootIsAskedForShownAndCancelledWithTheAgentsTime()
    {
        await using var server = await JoinAsync("srv-reboot", Rights());
        var detail = await DetailAsync(server.Id);
        Assert.IsTrue(detail.Remote!.Reboot.Capable);
        Assert.IsNull(detail.Remote.Reboot.Unavailable, detail.Remote.Reboot.Unavailable);
        Assert.IsNull(detail.Remote.Reboot.Pending);

        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.Client(Roles.Viewer).PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot", new ServerRebootRequest(null))).StatusCode);
        var result = await (await app.ClientWithRights("Servers:Run").PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot",
            new ServerRebootRequest("kernel 6.1.0-29"))).ReadAsync<ServerRebootResult>();
        Assert.AreEqual(server.Handler.At.UtcDateTime, result.At, "The time the agent chose.");
        Assert.AreEqual($"tomorrow {server.Handler.At:HH:mm}", result.AtText);
        Assert.IsFalse(result.Anytime);
        var (type, body) = server.Handler.Requests.Single(r => r.Type == AgentMessageTypes.RebootRequest);
        var sent = AgentJson.Deserialize<RebootRequest>(body)!;
        Assert.AreEqual(result.RequestId, sent.RequestId);
        StringAssert.StartsWith(sent.By, "rights-", "The person's name, for shutdown's message.");
        Assert.AreEqual("kernel 6.1.0-29", sent.Reason);

        var pending = (await DetailAsync(server.Id)).Remote!.Reboot.Pending!;
        Assert.AreEqual(result.RequestId, pending.RequestId);
        Assert.AreEqual(sent.By, pending.By);
        Assert.AreEqual("kernel 6.1.0-29", pending.Reason);
        Assert.AreEqual(1, (await AuditAsync(server.Id, AuditEvents.ServerRebootRequested)).Count);
        Assert.IsTrue((await LogAsync(server.Id)).Any(l => l.Message.StartsWith($"Reboot requested by {sent.By} (kernel 6.1.0-29): the server reboots tomorrow", StringComparison.Ordinal)));

        var cancelled = await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot/cancel", new { });
        Assert.AreEqual(HttpStatusCode.NoContent, cancelled.StatusCode);
        var cancel = AgentJson.Deserialize<RebootCancelRequest>(server.Handler.Requests.Single(r => r.Type == AgentMessageTypes.RebootCancel).Body)!;
        Assert.AreEqual(result.RequestId, cancel.RequestId);
        Assert.IsNull((await DetailAsync(server.Id)).Remote!.Reboot.Pending);
        Assert.AreEqual(1, (await AuditAsync(server.Id, AuditEvents.ServerRebootCancelled)).Count);
        var again = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot/cancel", new { }));
        Assert.AreEqual((HttpStatusCode.Conflict, "nothing_pending"), (again.Status, again.Code));

        server.Handler.Refuse = "Not allowed on this server: reboot.allowed is false in /etc/pnmt-agent/config.yaml.";
        var refused = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot", new ServerRebootRequest(null)));
        Assert.AreEqual((HttpStatusCode.Conflict, "agent_refused"), (refused.Status, refused.Code));
        Assert.AreEqual("The server refused: Not allowed on this server: reboot.allowed is false in /etc/pnmt-agent/config.yaml.", refused.Detail);
    }

    [TestMethod]
    public async Task ARebootIsRefusedForAnOlderAgentAMachineThatDoesntAllowItAndOffline()
    {
        await using (var old = await JoinAsync("srv-reboot-old", Rights(), [AgentCapabilities.Collect]))
        {
            var problem = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{old.Id}/reboot", new ServerRebootRequest(null)));
            Assert.AreEqual((HttpStatusCode.Conflict, "agent_outdated"), (problem.Status, problem.Code));
            Assert.AreEqual(problem.Detail, (await DetailAsync(old.Id)).Remote!.Reboot.Unavailable, "The button is greyed out with the same reason.");
            Assert.AreEqual(0, old.Handler.Requests.Count, "Nothing was sent.");
        }
        await using (var off = await JoinAsync("srv-reboot-off", Rights(reboot: false)))
        {
            var problem = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{off.Id}/reboot", new ServerRebootRequest(null)));
            Assert.AreEqual((HttpStatusCode.Conflict, "refused_by_server"), (problem.Status, problem.Code));
            StringAssert.Contains(problem.Detail, "pnmt-agent config reboot on", "With the line that allows it.");
        }
        var windows = await JoinAsync("srv-reboot-win", null, [AgentCapabilities.Collect, AgentCapabilities.Reboot], AgentPlatform.Windows);
        var detail = await DetailAsync(windows.Id);
        StringAssert.Contains(detail.Remote!.Reboot.Unavailable, "the PNMT Sensor window's Remote tab", "Windows: off until the window allows it.");
        await windows.DisposeAsync();
        await AgentHarness.EventuallyAsync(async () => !(await DetailAsync(windows.Id)).Server.Connected);
        var offline = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{windows.Id}/reboot/cancel", new { }));
        Assert.AreEqual("nothing_pending", offline.Code);
        await using var online = await JoinAsync("srv-reboot-gone", Rights());
        await online.DisposeAsync();
        await AgentHarness.EventuallyAsync(async () => !(await DetailAsync(online.Id)).Server.Connected);
        var gone = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{online.Id}/reboot", new ServerRebootRequest(null)));
        Assert.AreEqual((HttpStatusCode.Conflict, "agent_offline"), (gone.Status, gone.Code));
        Assert.AreEqual("The server is offline: its agent isn't connected.", (await DetailAsync(online.Id)).Remote!.Reboot.Unavailable);
    }

    [TestMethod]
    public async Task HeartbeatsCarryThePendingRebootAndTheRestartSaysWhoAskedForIt()
    {
        await using var server = await JoinAsync("srv-reboot-beat", Rights());
        var boot = DateTimeOffset.UtcNow.AddDays(-5);
        var next = new DateTimeOffset(DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(1).AddHours(4), DateTimeKind.Unspecified), TimeSpan.FromHours(1));
        await server.Session.SendAsync(AgentMessageTypes.Heartbeat, AgentHarness.Heartbeat(server.Session, boot) with { NextRebootAt = next }, CancellationToken.None);
        var detail = await AgentHarness.EventuallyAsync(() => DetailAsync(server.Id), d => d.Remote!.Reboot.NextAt is not null);
        Assert.AreEqual(next.UtcDateTime, detail.Remote!.Reboot.NextAt);
        StringAssert.EndsWith(detail.Remote.Reboot.NextText, next.ToString("HH:mm"), "The server's own wall-clock time.");

        server.Handler.At = DateTimeOffset.UtcNow.AddMinutes(1);
        var result = await (await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/reboot", new ServerRebootRequest(null))).ReadAsync<ServerRebootResult>();
        var by = AgentJson.Deserialize<RebootRequest>(server.Handler.Requests.Single(r => r.Type == AgentMessageTypes.RebootRequest).Body)!.By;
        var pending = new PendingReboot(result.RequestId, server.Handler.At, by, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow);
        await server.Session.SendAsync(AgentMessageTypes.Heartbeat, AgentHarness.Heartbeat(server.Session, boot) with { PendingReboot = pending }, CancellationToken.None);
        detail = await AgentHarness.EventuallyAsync(() => DetailAsync(server.Id), d => d.Remote!.Reboot.Pending?.StartedAt is not null);
        Assert.AreEqual(result.RequestId, detail.Remote!.Reboot.Pending!.RequestId);

        await server.Session.SendAsync(AgentMessageTypes.Heartbeat, AgentHarness.Heartbeat(server.Session, DateTimeOffset.UtcNow.AddSeconds(-40)), CancellationToken.None);
        var events = await AgentHarness.EventuallyAsync(() => AgentHarness.EventsAsync(app, server.Id), e => e.Count > 0 && e[0].Code == PNMTStatusCodes.LINUX_RESTARTED);
        StringAssert.Contains(events[0].Message, "restarted at");
        StringAssert.EndsWith(events[0].Message, $" (reboot requested in PNMT by {by})");
        Assert.IsNull((await DetailAsync(server.Id)).Remote!.Reboot.Pending, "Booted: nothing waits.");
        Assert.IsTrue((await LogAsync(server.Id)).Any(l => l.Message == $"Rebooted as {by} asked in PNMT."));
    }

    // --- agent updates (§8.2, §8.3) -----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnUpdateIsAskedForFollowedByItsStepsAndEndedByTheNextHello()
    {
        var server = await JoinAsync("srv-update", Rights());
        var detail = await DetailAsync(server.Id);
        var version = detail.Remote!.Update.Version;
        Assert.AreEqual(ServerInfo.Version, version, "What PNMT offers Linux agents: its own version, nothing chosen.");
        Assert.IsTrue(detail.Remote.Update is { Capable: true, Allowed: true, Unavailable: null }, detail.Remote.Update.Unavailable);

        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Servers:Run").PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update",
            new AgentRemoteUpdateRequest(version))).StatusCode, "Servers: Manage.");
        var notOffered = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update", new AgentRemoteUpdateRequest("9.9.9")));
        Assert.AreEqual((HttpStatusCode.Conflict, "version_not_offered"), (notOffered.Status, notOffered.Code));

        var item = await (await app.ClientWithRights("Servers:Manage").PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update",
            new AgentRemoteUpdateRequest(version))).ReadAsync<AgentRemoteUpdateItem>();
        Assert.AreEqual(AgentRemoteUpdateState.Requested, item.State);
        Assert.AreEqual("1.2.0", item.FromVersion);
        Assert.AreEqual(version, item.ToVersion);
        var sent = AgentJson.Deserialize<AgentUpdateRequest>(server.Handler.Requests.Single(r => r.Type == AgentMessageTypes.AgentUpdate).Body)!;
        Assert.AreEqual(item.Id, sent.RequestId, "The request's id is the row's: a rollout follows it by that.");
        Assert.AreEqual(version, sent.Version);
        Assert.AreEqual(1, (await AuditAsync(server.Id, AuditEvents.AgentUpdateRequested)).Count);
        var busy = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
        Assert.AreEqual((HttpStatusCode.Conflict, "update_in_progress"), (busy.Status, busy.Code));

        var updates = app.Services.GetRequiredService<AgentRemoteUpdates>();
        foreach (var (step, state) in new[] { (AgentUpdateSteps.Downloading, AgentRemoteUpdateState.Downloading), (AgentUpdateSteps.Verified, AgentRemoteUpdateState.Verified),
                     (AgentUpdateSteps.Installing, AgentRemoteUpdateState.Installing) })
        {
            await server.Session.SendAsync(AgentMessageTypes.AgentUpdateProgress, new AgentUpdateProgress(item.Id, step), CancellationToken.None);
            await AgentHarness.EventuallyAsync(async () => (await updates.FindAsync(item.Id, CancellationToken.None))!.State == state);
        }
        await server.Session.SendAsync(AgentMessageTypes.AgentUpdateProgress, new AgentUpdateProgress(item.Id, AgentUpdateSteps.Downloading), CancellationToken.None);
        await Task.Delay(300);
        Assert.AreEqual(AgentRemoteUpdateState.Installing, (await updates.FindAsync(item.Id, CancellationToken.None))!.State, "Never back.");
        Assert.AreEqual(AgentRemoteUpdateState.Installing, (await DetailAsync(server.Id)).Remote!.Update.Current!.State);

        // The updater stopped the service; the new version connects with the outcome.
        await server.DisposeAsync();
        await using var updated = await OpenAsync(server.Joined, Rights(), version: version,
            last: new AgentLastUpdate(item.Id, "1.2.0", version, AgentUpdateOutcome.Updated, null, DateTimeOffset.UtcNow));
        var row = await AgentHarness.EventuallyAsync(() => updates.FindAsync(item.Id, CancellationToken.None), r => r!.Finished);
        Assert.AreEqual(AgentRemoteUpdateState.Updated, row!.State);
        detail = await DetailAsync(server.Id);
        Assert.IsNull(detail.Remote!.Update.Current);
        Assert.AreEqual(AgentRemoteUpdateState.Updated, detail.Remote.Update.Last!.State);
        Assert.AreEqual($"The agent runs {version} already.", detail.Remote.Update.Unavailable);
        Assert.IsTrue((await LogAsync(server.Id)).Any(l => l.Message == $"Agent update 1.2.0 → {version} ({sent.By}): updated."));
        var same = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
        Assert.AreEqual((HttpStatusCode.Conflict, "same_version"), (same.Status, same.Code));
    }

    [TestMethod]
    public async Task ARolledBackUpdateKeepsItsReasonAndRefusalsSayWhy()
    {
        var server = await JoinAsync("srv-update-back", Rights());
        var version = (await DetailAsync(server.Id)).Remote!.Update.Version;
        var item = await (await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update", new AgentRemoteUpdateRequest(version))).ReadAsync<AgentRemoteUpdateItem>();
        await server.DisposeAsync();
        await using (var back = await OpenAsync(server.Joined, Rights(),
            last: new AgentLastUpdate(item.Id, "1.2.0", version, AgentUpdateOutcome.RolledBack, $"{version} did not start: back on 1.2.0.", DateTimeOffset.UtcNow)))
        {
            var row = await AgentHarness.EventuallyAsync(() => app.Services.GetRequiredService<AgentRemoteUpdates>().FindAsync(item.Id, CancellationToken.None), r => r!.Finished);
            Assert.AreEqual(AgentRemoteUpdateState.RolledBack, row!.State);
            Assert.AreEqual($"{version} did not start: back on 1.2.0.", row.Message);
            Assert.IsTrue((await LogAsync(server.Id)).Any(l => l.Kind == AgentLogKind.Warning && l.Message.EndsWith($"rolled back: {version} did not start: back on 1.2.0.", StringComparison.Ordinal)));

            back.Handler.Refuse = $"PNMT offers 1.99.0 to Linux agents now, not {version}: the request is out of date.";
            var refused = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{server.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
            Assert.AreEqual((HttpStatusCode.Conflict, "agent_refused"), (refused.Status, refused.Code));
            StringAssert.EndsWith(refused.Detail, back.Handler.Refuse);
            Assert.AreEqual(AgentRemoteUpdateState.Refused, (await DetailAsync(server.Id)).Remote!.Update.Last!.State, "Recorded, with the agent's reason.");
        }

        await using (var off = await JoinAsync("srv-update-off", Rights(update: false)))
        {
            var problem = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{off.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
            Assert.AreEqual((HttpStatusCode.Conflict, "refused_by_server"), (problem.Status, problem.Code));
            StringAssert.Contains(problem.Detail, "pnmt-agent config remote-update on");
        }
        await using (var old = await JoinAsync("srv-update-old", Rights(), [AgentCapabilities.Collect, AgentCapabilities.Reboot]))
        {
            var problem = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{old.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
            Assert.AreEqual((HttpStatusCode.Conflict, "agent_outdated"), (problem.Status, problem.Code));
            Assert.AreEqual(0, old.Handler.Requests.Count);
        }
        await using (var gone = await JoinAsync("srv-update-gone", Rights()))
        {
            await gone.DisposeAsync();
            await AgentHarness.EventuallyAsync(async () => !(await DetailAsync(gone.Id)).Server.Connected);
            var problem = await ProblemAsync(await admin.PostJsonAsync($"/api/v1/agents/servers/{gone.Id}/agent-update", new AgentRemoteUpdateRequest(version)));
            Assert.AreEqual((HttpStatusCode.Conflict, "agent_offline"), (problem.Status, problem.Code));
        }
    }

    [TestMethod]
    public async Task TheSimulatorWaitsForItsRebootAndUpdatesItselfAsPnmtAsks()
    {
        var simulator = new PNMTD.Cli.AgentSimulator(new Uri("http://localhost/"), app.Client(), ct => AgentHarness.ConnectAsync(app, ct), TextWriter.Null, AgentPlatform.Linux)
        {
            AllowReboots = true,
            AllowRemoteUpdate = true,
        };
        var token = await AgentHarness.TokenAsync(admin, hostId, null, AgentPlatform.Linux);
        var state = await simulator.JoinAsync(token.Token, null, "sim-remote", CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var running = simulator.RunAsync(state, stop.Token, TimeSpan.FromMilliseconds(200));
        try
        {
            var detail = await AgentHarness.EventuallyAsync(() => DetailAsync(state.SensorId), d => d.Server.Connected && d.Remote!.Reboot.NextAt is not null);
            Assert.IsTrue(detail.Remote!.Update.Allowed);
            var reboot = await (await admin.PostJsonAsync($"/api/v1/agents/servers/{state.SensorId}/reboot", new ServerRebootRequest("simulated"))).ReadAsync<ServerRebootResult>();
            StringAssert.EndsWith(reboot.AtText, "04:00");
            await AgentHarness.EventuallyAsync(() => DetailAsync(state.SensorId), d => d.Remote!.Reboot.Pending?.RequestId == reboot.RequestId);

            var version = detail.Remote.Update.Version;
            var item = await (await admin.PostJsonAsync($"/api/v1/agents/servers/{state.SensorId}/agent-update", new AgentRemoteUpdateRequest(version)))
                .ReadAsync<AgentRemoteUpdateItem>();
            var done = await AgentHarness.EventuallyAsync(() => app.Services.GetRequiredService<AgentRemoteUpdates>().FindAsync(item.Id, CancellationToken.None),
                r => r!.Finished, seconds: 20);
            Assert.AreEqual(AgentRemoteUpdateState.Updated, done!.State);
            Assert.AreEqual(version, (await AgentHarness.EventuallyAsync(() => DetailAsync(state.SensorId), d => d.Server.AgentVersion == version)).Server.AgentVersion);
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [TestMethod]
    public async Task TheSimulatorsUpgradesFailWithDpkgsErrorWhenAskedTo()
    {
        // `pnmtd agent simulate --fail-os-updates` (the rollouts' browser tests, §8.4.2): the lists refresh, the upgrade fails, nothing changes.
        var simulator = new PNMTD.Cli.AgentSimulator(new Uri("http://localhost/"), app.Client(), ct => AgentHarness.ConnectAsync(app, ct), TextWriter.Null, AgentPlatform.Linux)
        {
            FailOsUpdates = true,
        };
        var token = await AgentHarness.TokenAsync(admin, hostId, null, AgentPlatform.Linux);
        var state = await simulator.JoinAsync(token.Token, null, "sim-failing-upgrades", CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var running = simulator.RunAsync(state, stop.Token, TimeSpan.FromMilliseconds(200));
        try
        {
            var path = $"/api/v1/linux/servers/{state.SensorId}/os-updates";
            var view = await AgentHarness.EventuallyAsync(async () => await (await admin.GetAsync(path)).ReadAsync<OsUpdatesView>(), v => v.Connected && v.Pending > 0);
            async Task<OsUpdateRunItem> RunAsync(string what, object? body)
            {
                var response = body is null ? await admin.PostAsync($"{path}/{what}", null) : await admin.PostJsonAsync($"{path}/{what}", body);
                var started = await response.ReadAsync<OsUpdateStarted>();
                return (await AgentHarness.EventuallyAsync(async () => await (await admin.GetAsync($"{path}/runs/{started.RunId}")).ReadAsync<OsUpdateRunDetail>(),
                    r => r.Run.FinishedAt is not null, seconds: 20)).Run;
            }

            Assert.AreEqual(OsUpdateState.Succeeded, (await RunAsync("update", null)).State);
            var upgrade = await RunAsync("upgrade", new OsUpdateUpgradeRequest(OsUpgradeMode.Upgrade, null));
            Assert.AreEqual((OsUpdateState.Failed, 100), (upgrade.State, upgrade.ExitCode));
            StringAssert.Contains(upgrade.Message, "dpkg returned an error code (1)");
            Assert.AreEqual(view.Pending, (await (await admin.GetAsync(path)).ReadAsync<OsUpdatesView>()).Pending, "nothing was upgraded");
        }
        finally
        {
            await stop.CancelAsync();
            try
            {
                await running;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [TestMethod]
    public async Task AWindowsServersRightsAreItsRemoteTabs()
    {
        var summary = new AgentRightsSummary("remote-policy.json", null, false, [], 0, [], false, [], 0, 60, false, false, null, new OsUpdatesRightsSummary(false, false, false, false),
            new RebootRightsSummary(true, false, ["03:00"], ["sun"]), new RemoteUpdateRightsSummary(false));
        Assert.AreEqual("reboots at 03:00 on sun; updates from PNMT off", ServerRights.Describe(summary, AgentPlatform.Windows));
        await using var server = await JoinAsync("srv-remote-win", summary, [AgentCapabilities.Collect, AgentCapabilities.Reboot, AgentCapabilities.RemoteUpdate], AgentPlatform.Windows);
        var detail = await DetailAsync(server.Id);
        Assert.IsNull(detail.Remote!.Reboot.Unavailable);
        StringAssert.Contains(detail.Remote.Update.Unavailable, "the PNMT Sensor window's Remote tab");
        Assert.IsTrue((await LogAsync(server.Id)).Any(l => l.Message.EndsWith("rights on the server: reboots at 03:00 on sun; updates from PNMT off.", StringComparison.Ordinal)));
    }
}
