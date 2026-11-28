using System.Net;
using System.Net.WebSockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Agents;
using PNMTD.Alarms;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Agents;

/// <summary>
/// Servers' alarms (docs/fix-run1-plan.md §5.2 to §5.6, §13 step 3), with a fake clock that starts in the past on a whole second (so
/// nothing is left dated in the future, and the heartbeat check stays in its startup grace): a burst stays bad across heartbeats for
/// days until it is acknowledged, a repeat adds to the count, a burst after an acknowledgement raises a new alarm, the acknowledgement
/// names the person and what still holds, a restart with an alarm open keeps the state bad and its 251, switching a condition off
/// ends its alarms, and the dedupe keeps the unchanged condition to two rows. The agents' messages go to their services directly.
/// </summary>
[TestClass]
public sealed class ServerAlarmTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static Guid hostId;
    private FakeTimeProvider clock = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>
        {
            ["Agents:JoinRateLimitPerMinute"] = "1000",
            ["Agents:AgentDownloadBaseUrl"] = "http://127.0.0.1:9/releases/download",
        });
        admin = app.Client(Roles.Admin);
        hostId = await AgentHarness.CreateHostAsync(admin, "alarm-tests");
    }

    /// <summary>The servers' state changes would crowd other classes' dashboards: their host goes off.</summary>
    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await db.Hosts.Where(h => h.Id == hostId).ExecuteUpdateAsync(u => u.SetProperty(h => h.Enabled, false));
        }
        app.Dispose();
    }

    [TestCleanup]
    public void Thaw() => Clock.Provider = TimeProvider.System;

    internal sealed record Server(Guid Id, AgentConnection Connection, AgentPlatform Platform);

    /// <summary>A joined server (with the real clock), and a connection for its messages.</summary>
    internal static async Task<Server> JoinAsync(TestApp app, HttpClient admin, Guid hostId, string hostname, AgentPlatform platform = AgentPlatform.Windows)
    {
        var joined = await AgentHarness.JoinAsync(app, (await AgentHarness.TokenAsync(admin, hostId, null, platform)).Token, hostname, platform);
        return new Server(joined.Grant.SensorId,
            new AgentConnection(joined.Grant.SensorId, joined.Grant.AgentId, hostname, new ClientWebSocket(), "10.0.0.1", 65536, platform, "test"), platform);
    }

    private Task<Server> JoinAsync(string hostname, AgentPlatform platform = AgentPlatform.Windows) => JoinAsync(app, admin, hostId, $"{hostname}-{Guid.NewGuid():N}"[..20], platform);

    /// <summary>The fake clock: ten days ago, on a whole second, from one read.</summary>
    private void Freeze()
    {
        clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-10).ToUnixTimeSeconds()));
        Clock.Provider = clock;
    }

    private DateTimeOffset Now => clock.GetUtcNow();

    private Heartbeat Beat(DateTimeOffset boot) => new(Now, boot, 12.5, 40, "C:", 55, [], false, new Dictionary<string, string>(), 1, "1.2.0", 0);

    private Task HeartbeatAsync(Server s, DateTimeOffset boot) => app.Services.GetRequiredService<AgentReportService>().HeartbeatAsync(s.Connection, Beat(boot), CancellationToken.None);

    private Task AccessAsync(Server s, params LoginRecord[] records) =>
        app.Services.GetRequiredService<AgentAccessService>().AccessAsync(s.Connection, new AccessBatch(records), CancellationToken.None);

    private static long recordIds = 1_000_000;

    private LoginRecord Failure(string source, int count, string user = "administrator") => new("Security", Interlocked.Increment(ref recordIds), Now.AddSeconds(-30),
        Now.AddSeconds(-1), count, LogonOutcome.Failure, "bad password", user, null, false, LogonKind.Network, "NTLM", source, null, "KALI", null, null, null);

    private static async Task<List<EventEntity>> EventsAsync(Guid sensor) => await AgentHarness.EventsAsync(app, sensor);

    private static async Task<SensorAlarmsView> AlarmsAsync(Guid sensor) =>
        await (await app.Client(Roles.Viewer).GetAsync($"/api/v1/sensors/{sensor}/alarms")).ReadAsync<SensorAlarmsView>();

    private static Task<HttpResponseMessage> AcknowledgeAsync(Guid sensor, Guid? alarm, string? note = null, bool confirmed = true, HttpClient? client = null) =>
        (client ?? app.Client(Roles.User)).PostJsonAsync(alarm is { } one ? $"/api/v1/sensors/{sensor}/alarms/{one}/acknowledge" : $"/api/v1/sensors/{sensor}/alarms/acknowledge",
            new SensorAlarmAcknowledgeRequest(note, confirmed));

    private static async Task SettingsAsync(Guid sensor, ServerAlarmSettings settings) =>
        await (await app.Client(Roles.User).PutJsonAsync($"/api/v1/agents/servers/{sensor}/settings", settings)).ReadAsync<AgentServerDetail>();

    private static readonly ServerAlarmSettings Five = new() { FailedLogins = AlarmLevel.Warning, FailedLoginThreshold = 5 };

    [TestMethod]
    public async Task ABurstStaysBadAcrossHeartbeatsForDaysUntilAcknowledged()
    {
        var s = await JoinAsync("SRV-DAYS");
        await SettingsAsync(s.Id, Five);
        Freeze();
        var boot = Now.AddDays(-30);
        await HeartbeatAsync(s, boot);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_OK, (await EventsAsync(s.Id))[0].Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.9", 5));
        var events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, events[0].Code, "the condition at once, as a warning (954)");
        Assert.AreEqual("Failed logins from 203.0.113.9: at least 5 in 10 min (users: administrator)", events[0].Message);

        // Three days of heartbeats: the warning lasts, and the dedupe keeps the unchanged condition to two rows.
        for (var minute = 0; minute < 3 * 24 * 60; minute += 120)
        {
            clock.Advance(TimeSpan.FromHours(2));
            await HeartbeatAsync(s, boot);
        }
        events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, events[0].Code);
        Assert.AreEqual(Now.UtcDateTime, events[0].Created, "the last row moves with each heartbeat");
        Assert.AreEqual(2, events.Count(e => e.Code == PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING), "the dedupe keeps two rows, not one per heartbeat");

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(s.Id, null)).StatusCode);
        events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_OK, events[0].Code, "OK at once");
        Assert.AreEqual("Acknowledged by Test User (test-user): Failed logins from 203.0.113.9: at least 5 in 10 min (users: administrator)", events[0].Message);
        Assert.AreEqual("acknowledge:test-user", events[0].Source);
        clock.Advance(TimeSpan.FromMinutes(1));
        await HeartbeatAsync(s, boot);
        StringAssert.StartsWith((await EventsAsync(s.Id))[0].Message, $"{s.Connection.AgentName}: Microsoft Windows Server");
    }

    [TestMethod]
    public async Task ARepeatAddsToTheCountAndABurstAfterAnAcknowledgementRaisesANewAlarm()
    {
        var s = await JoinAsync("SRV-REPEAT");
        await SettingsAsync(s.Id, Five);
        Freeze();
        await HeartbeatAsync(s, Now.AddDays(-30));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.10", 5));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.10", 2));
        var alarms = await AlarmsAsync(s.Id);
        var first = alarms.Open.Single();
        Assert.AreEqual((2, SensorAlarmKinds.FailedLogins, AlarmLevel.Warning, PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING), (first.Count, first.Kind, first.Level, first.Code));
        Assert.AreEqual(Now.UtcDateTime, first.LastSeenAt);
        Assert.AreEqual(Now.UtcDateTime.AddMinutes(-1), first.RaisedAt);

        // A failure from elsewhere doesn't touch this one.
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("198.51.100.7", 1, "guest"));
        Assert.AreEqual(2, (await AlarmsAsync(s.Id)).Open.Single().Count);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(s.Id, first.Id, "a pen test")).StatusCode);
        alarms = await AlarmsAsync(s.Id);
        Assert.AreEqual(0, alarms.Open.Count);
        var ended = alarms.Ended.Single();
        Assert.AreEqual((SensorAlarmEntity.Acknowledged, "Test User (test-user)", "a pen test"), (ended.EndedBy, ended.AcknowledgedByName, ended.Note));

        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.10", 1));
        alarms = await AlarmsAsync(s.Id);
        Assert.AreNotEqual(first.Id, alarms.Open.Single().Id, "a new alarm");
        Assert.AreEqual(1, alarms.Open.Single().Count);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, (await EventsAsync(s.Id))[0].Code);
    }

    [TestMethod]
    public async Task AnAcknowledgementNamesThePersonAndWhatStillHolds()
    {
        var s = await JoinAsync("SRV-ACK");
        await SettingsAsync(s.Id, Five);
        Freeze();
        await HeartbeatAsync(s, Now.AddDays(-30));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.20", 5));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.21", 6, "backup"));
        var events = await EventsAsync(s.Id);
        Assert.AreEqual("Failed logins from 203.0.113.21: at least 5 in 10 min (users: backup) (and 1 more open)", events[0].Message);
        var open = (await AlarmsAsync(s.Id)).Open;
        Assert.AreEqual("Failed logins from 203.0.113.21: at least 5 in 10 min (users: backup)", open[0].Message, "newest first");

        // Who may: Monitoring: Acknowledge, not View; confirmed; nothing open is a 409.
        Assert.AreEqual(HttpStatusCode.Forbidden, (await AcknowledgeAsync(s.Id, open[0].Id, client: app.Client(Roles.Viewer))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await AcknowledgeAsync(s.Id, open[0].Id, confirmed: false)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await AcknowledgeAsync(s.Id, Guid.NewGuid())).StatusCode);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(s.Id, open[0].Id, client: app.ClientWithRights("Monitoring:Acknowledge"))).StatusCode);
        events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, events[0].Code, "the other alarm still holds");
        StringAssert.Matches(events[0].Message, new System.Text.RegularExpressions.Regex(
            @"^Acknowledged by .+: Failed logins from 203\.0\.113\.21: at least 5 in 10 min \(users: backup\); now: Failed logins from 203\.0\.113\.20: .+$"));
        Assert.AreEqual(HttpStatusCode.Conflict, (await AcknowledgeAsync(s.Id, open[0].Id)).StatusCode, "ended already");

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(s.Id, null, "known scanner")).StatusCode);
        events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_OK, events[0].Code);
        Assert.AreEqual("Acknowledged by Test User (test-user): Failed logins from 203.0.113.20: at least 5 in 10 min (users: administrator); note: known scanner",
            events[0].Message);
        Assert.AreEqual(HttpStatusCode.Conflict, (await AcknowledgeAsync(s.Id, null)).StatusCode, "nothing to acknowledge");
        await using var db = app.NewDb();
        Assert.AreEqual(2, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.SensorAlarmAcknowledged && a.TargetId == s.Id.ToString() && a.Outcome == AuditOutcome.Succeeded));
    }

    [TestMethod]
    public async Task ARestartWithAnAlarmOpenKeepsTheStateBadAndItsEvent()
    {
        var s = await JoinAsync("SRV-BOOT");
        await SettingsAsync(s.Id, Five);
        Freeze();
        var boot = Now.AddDays(-30);
        await HeartbeatAsync(s, boot);
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.30", 5));
        clock.Advance(TimeSpan.FromMinutes(5));
        await HeartbeatAsync(s, Now.AddMinutes(-2));
        var events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, events[0].Code, "still bad");
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_RESTARTED, events[1].Code, "the restart just before it");
        StringAssert.Contains(events[1].Message, "restarted at");
        Assert.IsTrue(events[1].Created < events[0].Created);
    }

    [TestMethod]
    public async Task SwitchingAConditionOffEndsItsAlarmsAndAnotherLevelRelevelsThem()
    {
        var s = await JoinAsync("SRV-OFF");
        await SettingsAsync(s.Id, Five);
        Freeze();
        await HeartbeatAsync(s, Now.AddDays(-30));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.40", 5));

        clock.Advance(TimeSpan.FromMinutes(1));
        await SettingsAsync(s.Id, Five with { FailedLogins = AlarmLevel.Failure });
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES, (await AlarmsAsync(s.Id)).Open.Single().Code);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES, (await EventsAsync(s.Id))[0].Code, "the condition at once");

        clock.Advance(TimeSpan.FromMinutes(1));
        await SettingsAsync(s.Id, Five with { FailedLogins = AlarmLevel.Off });
        var alarms = await AlarmsAsync(s.Id);
        Assert.AreEqual(0, alarms.Open.Count);
        Assert.AreEqual(SensorAlarmEntity.SettingOff, alarms.Ended.Single().EndedBy);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_OK, (await EventsAsync(s.Id))[0].Code);

        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.40", 5));
        Assert.AreEqual(0, (await AlarmsAsync(s.Id)).Open.Count, "off raises nothing");
    }

    [TestMethod]
    public async Task AdminLoginsAreNotesAndTheConditionFollowsThem()
    {
        var s = await JoinAsync("SRV-NOTE");
        await SettingsAsync(s.Id, Five);
        Freeze();
        await HeartbeatAsync(s, Now.AddDays(-30));
        clock.Advance(TimeSpan.FromMinutes(1));
        var rdp = new LoginRecord("Security", Interlocked.Increment(ref recordIds), Now.AddSeconds(-5), null, 1, LogonOutcome.Success, null, "jdoe", "CONTOSO", true,
            LogonKind.Rdp, "Kerberos", "10.0.4.17", 50000, "WS17", true, "0x1A2B", null);
        await AccessAsync(s, rdp);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_ADMIN_LOGIN, (await EventsAsync(s.Id))[0].Code, "OK: no condition after it");

        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Failure("203.0.113.50", 5));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, rdp with { RecordId = Interlocked.Increment(ref recordIds), At = Now.AddSeconds(-5) });
        var events = await EventsAsync(s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING, events[0].Code, "a bad state stays bad after the note");
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_ADMIN_LOGIN, events[1].Code);
    }

    [TestMethod]
    public void TheConditionMessageNamesTheNewestAndCountsTheRest()
    {
        var a = new SensorAlarmEntity { Message = "one" };
        Assert.AreEqual("one", SensorAlarmService.Message([a], a));
        Assert.AreEqual("one (and 2 more open)", SensorAlarmService.Message([a, new(), new()], a));
        Assert.AreEqual("Acknowledged by Anna Muster (amuster): 2 alarms, the newest: one; note: test",
            SensorAlarmService.AcknowledgedText("Anna Muster (amuster)", [a, new() { Message = "two" }], " test "));
        Assert.AreEqual(954, ServerAlarmSettings.CodeAt(PNMTStatusCodes.WINDOWS_LOGIN_FAILURES, AlarmLevel.Warning));
        Assert.AreEqual(465, ServerAlarmSettings.CodeAt(PNMTStatusCodes.LINUX_KEY_ADDED, AlarmLevel.Failure));
    }
}
