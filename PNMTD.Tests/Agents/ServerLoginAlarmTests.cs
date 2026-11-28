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
/// Login warnings on servers (docs/fix-run1-plan.md §5.4, §13 step 3): each setting (the level, successful, failed, the kinds, admins
/// only), the excepted accounts and source networks, logins that never count, the words, one alarm per outcome, account and source,
/// and PNMT's own script runs skipped while they last; through the services with a fake clock in the past.
/// </summary>
[TestClass]
public sealed class ServerLoginAlarmTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static Guid hostId;
    private FakeTimeProvider clock = null!;
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>
        {
            ["Agents:JoinRateLimitPerMinute"] = "1000",
            ["Agents:AgentDownloadBaseUrl"] = "http://127.0.0.1:9/releases/download",
        });
        admin = app.Client(Roles.Admin);
        hostId = await AgentHarness.CreateHostAsync(admin, "login-alarm-tests");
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

    [TestCleanup]
    public void Thaw() => Clock.Provider = TimeProvider.System;

    private static AgentLoginEntity Login(LogonKind kind = LogonKind.Rdp, LogonOutcome outcome = LogonOutcome.Success, string user = "jdoe", string? domain = null,
        string? source = "10.1.2.3", bool admin = false, DateTime? at = null, string? target = null, string? reason = null) => new()
    {
        Kind = kind, Outcome = outcome, User = user, Domain = domain, SourceAddress = source, IsAdmin = admin, At = at ?? Now.AddMinutes(-1), TargetUser = target,
        FailureReason = reason, Count = 1,
    };

    private static readonly LoginAlarmSettings On = new() { Level = AlarmLevel.Warning };

    [TestMethod]
    public void EachSettingDecidesWhichLoginsRaise()
    {
        Assert.IsTrue(ServerLoginAlarms.Counts(On, Login(), Now), "remote, by default");
        Assert.IsTrue(ServerLoginAlarms.Counts(On, Login(LogonKind.Console, source: null), Now), "console, by default");
        Assert.IsFalse(ServerLoginAlarms.Counts(On with { Level = AlarmLevel.Off }, Login(), Now), "off");
        Assert.IsFalse(ServerLoginAlarms.Counts(On with { Successful = false }, Login(), Now), "successful off");
        Assert.IsTrue(ServerLoginAlarms.Counts(On with { Successful = false }, Login(outcome: LogonOutcome.Failure), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(On with { Failed = false }, Login(outcome: LogonOutcome.Failure), Now), "failed off");
        // The kinds: the access watch's groups.
        Assert.IsFalse(ServerLoginAlarms.Counts(On, Login(LogonKind.Network), Now), "network is off by default");
        Assert.IsTrue(ServerLoginAlarms.Counts(On with { Kinds = [LoginGroup.Network] }, Login(LogonKind.Network), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(On with { Kinds = [LoginGroup.Network] }, Login(), Now), "remote off");
        Assert.IsFalse(ServerLoginAlarms.Counts(On, Login(LogonKind.Sudo, source: null), Now), "elevation is off by default");
        Assert.IsTrue(ServerLoginAlarms.Counts(On with { Kinds = [LoginGroup.Elevation] }, Login(LogonKind.Su, source: null), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(On with { Kinds = [LoginGroup.FileTransfer] }, Login(LogonKind.Sftp), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(On, Login(LogonKind.Ssh), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(On, Login(LogonKind.Unlock, source: null), Now), "an unlock is the console's");
        // Every account, or admins only.
        Assert.IsFalse(ServerLoginAlarms.Counts(On with { AdminsOnly = true }, Login(), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(On with { AdminsOnly = true }, Login(admin: true), Now));
        // Never: lockouts and RDP connection records (bursts and the logon have them), the internet's invalid users, a late backlog.
        var all = On with { Kinds = [LoginGroup.Remote, LoginGroup.Console, LoginGroup.Network, LoginGroup.Elevation, LoginGroup.FileTransfer] };
        Assert.IsFalse(ServerLoginAlarms.Counts(all, Login(LogonKind.Lockout, LogonOutcome.Failure), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(all, Login(LogonKind.RdpConnection), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(all, Login(LogonKind.Ssh, LogonOutcome.Failure, LinuxLogins.InvalidUser, reason: LinuxLogins.InvalidUser), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(all, Login(at: Now.AddHours(-25)), Now), "older than a day when it comes");
    }

    [TestMethod]
    public void ExceptedAccountsAndNetworksNeverRaise()
    {
        var except = On with { ExceptAccounts = ["backup", @"CONTOSO\svc-scan"], ExceptNetworks = ["10.8.0.0/16", "2001:db8::/32", "192.0.2.7/32"] };
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(user: "BACKUP"), Now), "case-insensitive");
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(user: "backup", domain: "CONTOSO"), Now), "in any domain");
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(user: "svc-scan", domain: "contoso"), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(except, Login(user: "svc-scan", domain: "FABRIKAM"), Now), "only in that domain");
        Assert.IsTrue(ServerLoginAlarms.Counts(except, Login(user: "svc-scan"), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(source: "10.8.44.1"), Now), "the admins' VPN");
        Assert.IsTrue(ServerLoginAlarms.Counts(except, Login(source: "10.9.0.1"), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(source: "2001:db8:1::5"), Now));
        Assert.IsFalse(ServerLoginAlarms.Counts(except, Login(source: "192.0.2.7"), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(except, Login(source: "192.0.2.8"), Now));
        Assert.IsTrue(ServerLoginAlarms.Counts(except, Login(LogonKind.Console, source: null), Now), "no source is never excepted by a network");

        // Saving normalises: an address becomes /32, host bits and garbage are refused, the lists are trimmed and deduplicated.
        var v = new global::PNMTD.Api.ApiValidator();
        var saved = new ServerAlarmSettings { Logins = On with { ExceptNetworks = ["10.1.2.3", " 10.8.0.0/16 ", "10.8.0.0/16"], ExceptAccounts = [" backup ", "BACKUP", ""] } }
            .Normalized(v);
        CollectionAssert.AreEqual(new[] { "10.1.2.3/32", "10.8.0.0/16" }, saved.Logins.ExceptNetworks.ToList());
        CollectionAssert.AreEqual(new[] { "backup" }, saved.Logins.ExceptAccounts.ToList());
        var bad = new global::PNMTD.Api.ApiValidator();
        new ServerAlarmSettings { Logins = On with { ExceptNetworks = ["10.1.2.3/24", "vpn"] } }.Normalized(bad);
        Assert.ThrowsExactly<global::PNMTD.Api.ApiException>(bad.ThrowIfInvalid);
    }

    [TestMethod]
    public void TheWordsAndTheKeyOfALogin()
    {
        Assert.AreEqual(@"CONTOSO\jdoe logged in from 10.1.2.3 via RDP (admin)", ServerLoginAlarms.Message(Login(domain: "CONTOSO", admin: true), 1));
        Assert.AreEqual("root logged in via console (admin)", ServerLoginAlarms.Message(Login(LogonKind.Console, user: "root", source: null, admin: true), 1));
        Assert.AreEqual("3 failed logins for root from 203.0.113.5 via SSH", ServerLoginAlarms.Message(Login(LogonKind.Ssh, LogonOutcome.Failure, "root", source: "203.0.113.5"), 3));
        Assert.AreEqual("1 failed login for root from 203.0.113.5 via SSH", ServerLoginAlarms.Message(Login(LogonKind.Ssh, LogonOutcome.Failure, "root", source: "203.0.113.5"), 1));
        Assert.AreEqual("jdoe became root via sudo", ServerLoginAlarms.Message(Login(LogonKind.Sudo, source: null, target: "root"), 1));
        Assert.AreEqual(@"ok|contoso\jdoe|10.1.2.3", ServerLoginAlarms.Key(Login(domain: "CONTOSO")));
        Assert.AreEqual("failed|root|local", ServerLoginAlarms.Key(Login(LogonKind.Console, LogonOutcome.Failure, "root", source: null)));
    }

    private void Freeze()
    {
        clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-10).ToUnixTimeSeconds()));
        Clock.Provider = clock;
    }

    private static long recordIds = 2_000_000;

    private LoginRecord Record(string user, LogonKind kind, string? source, LogonOutcome outcome = LogonOutcome.Success, int count = 1, string? domain = null,
        bool admin = false, string? target = null) =>
        new("Security", Interlocked.Increment(ref recordIds), clock.GetUtcNow().AddSeconds(-5), count > 1 ? clock.GetUtcNow().AddSeconds(-1) : null, count, outcome,
            outcome == LogonOutcome.Failure ? "bad password" : null, user, domain, admin, kind, "NTLM", source, null, null, null, null, null, TargetUser: target);

    private Task AccessAsync(ServerAlarmTests.Server s, params LoginRecord[] records) =>
        app.Services.GetRequiredService<AgentAccessService>().AccessAsync(s.Connection, new AccessBatch(records), CancellationToken.None);

    private static async Task<SensorAlarmsView> AlarmsAsync(Guid sensor) =>
        await (await app.Client(Roles.Viewer).GetAsync($"/api/v1/sensors/{sensor}/alarms")).ReadAsync<SensorAlarmsView>();

    private static async Task SettingsAsync(Guid sensor, ServerAlarmSettings settings) =>
        await (await app.Client(Roles.User).PutJsonAsync($"/api/v1/agents/servers/{sensor}/settings", settings)).ReadAsync<AgentServerDetail>();

    [TestMethod]
    public async Task ALoginRaisesOneAlarmPerAccountAndSourceUntilAcknowledged()
    {
        var s = await ServerAlarmTests.JoinAsync(app, admin, hostId, $"SRV-LOGINS-{Guid.NewGuid():N}"[..20]);
        // Off by default: nothing.
        Freeze();
        await AccessAsync(s, Record("jdoe", LogonKind.Rdp, "10.0.4.17", domain: "CONTOSO", admin: true));
        Assert.AreEqual(0, (await AlarmsAsync(s.Id)).Open.Count);

        Clock.Provider = TimeProvider.System;
        await SettingsAsync(s.Id, new ServerAlarmSettings { FailedLogins = AlarmLevel.Off, Logins = On });
        Freeze();
        await AccessAsync(s, Record("jdoe", LogonKind.Rdp, "10.0.4.17", domain: "CONTOSO", admin: true));
        clock.Advance(TimeSpan.FromMinutes(1));
        await AccessAsync(s, Record("jdoe", LogonKind.Rdp, "10.0.4.17", domain: "CONTOSO", admin: true));
        clock.Advance(TimeSpan.FromSeconds(1));
        await AccessAsync(s, Record("root", LogonKind.Rdp, "10.0.4.17", LogonOutcome.Failure, count: 3));
        var open = (await AlarmsAsync(s.Id)).Open;
        Assert.AreEqual(2, open.Count, string.Join("\n", open.Select(a => a.Message)));
        var jdoe = open.Single(a => a.Message.StartsWith(@"CONTOSO\jdoe", StringComparison.Ordinal));
        Assert.AreEqual((@"CONTOSO\jdoe logged in from 10.0.4.17 via RDP (admin)", 2, PNMTStatusCodes.WINDOWS_LOGIN_WARNING), (jdoe.Message, jdoe.Count, jdoe.Code));
        var failed = open.Single(a => a.Message.Contains("failed", StringComparison.Ordinal));
        Assert.AreEqual(("3 failed logins for root from 10.0.4.17 via RDP", 3), (failed.Message, failed.Count));
        var events = await AgentHarness.EventsAsync(app, s.Id);
        Assert.AreEqual(PNMTStatusCodes.WINDOWS_LOGIN_WARNING, events[0].Code);
        Assert.AreEqual("3 failed logins for root from 10.0.4.17 via RDP (and 1 more open)", events[0].Message);

        // The same record again with a higher count adds what it grew by; as a failure at the Failure level.
        await SettingsAsync(s.Id, new ServerAlarmSettings { FailedLogins = AlarmLevel.Off, Logins = On with { Level = AlarmLevel.Failure } });
        Assert.IsTrue((await AlarmsAsync(s.Id)).Open.All(a => a.Code == PNMTStatusCodes.WINDOWS_LOGIN), "relevelled to 455");
    }

    [TestMethod]
    public async Task PnmtsOwnScriptRunsAreSkippedWhileTheyLast()
    {
        var s = await ServerAlarmTests.JoinAsync(app, admin, hostId, $"SRV-RUNS-{Guid.NewGuid():N}"[..20]);
        await SettingsAsync(s.Id, new ServerAlarmSettings { FailedLogins = AlarmLevel.Off, Logins = On with { Kinds = [LoginGroup.Network, LoginGroup.Remote] } });
        Freeze();
        await using (var db = app.NewDb())
        {
            db.AgentScriptRuns.Add(new AgentScriptRunEntity
            {
                Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), SensorId = s.Id, ScriptName = "Backup", ServerName = "test", RunAsName = "Backup account",
                RunAsKind = RunAsKind.Stored, Account = @"CONTOSO\svc-backup", StartedAt = clock.GetUtcNow().UtcDateTime.AddMinutes(-1), State = ScriptRunState.Running,
                TimeoutSeconds = 600,
            });
            await db.SaveChangesAsync();
        }
        // The run's batch logon: PNMT's own. Another account's, or an RDP login of the same account, isn't.
        await AccessAsync(s, Record("svc-backup", LogonKind.Batch, null, domain: "CONTOSO"));
        Assert.AreEqual(0, (await AlarmsAsync(s.Id)).Open.Count, "PNMT's own run");
        await AccessAsync(s, Record("svc-other", LogonKind.Batch, null, domain: "CONTOSO"));
        await AccessAsync(s, Record("svc-backup", LogonKind.Rdp, "10.0.4.17", domain: "CONTOSO"));
        Assert.AreEqual(2, (await AlarmsAsync(s.Id)).Open.Count);

        // After the run's timeout (it never finished) and the slack: its account's batch logons count again.
        clock.Advance(TimeSpan.FromMinutes(20));
        await AccessAsync(s, Record("svc-backup", LogonKind.Batch, null, domain: "CONTOSO"));
        Assert.AreEqual(3, (await AlarmsAsync(s.Id)).Open.Count);
    }

    [TestMethod]
    public async Task OnLinuxRunAsIsSuToTheAccountAndSkippedToo()
    {
        var s = await ServerAlarmTests.JoinAsync(app, admin, hostId, $"web-runs-{Guid.NewGuid():N}"[..20], AgentPlatform.Linux);
        await SettingsAsync(s.Id, new ServerAlarmSettings { FailedLogins = AlarmLevel.Off, Logins = On with { Kinds = [LoginGroup.Elevation] } });
        Freeze();
        await using (var db = app.NewDb())
        {
            db.AgentScriptRuns.Add(new AgentScriptRunEntity
            {
                Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), SensorId = s.Id, ScriptName = "Deploy", ServerName = "test", RunAsName = "deploy",
                RunAsKind = RunAsKind.User, Account = "deploy", StartedAt = clock.GetUtcNow().UtcDateTime.AddSeconds(-30),
                FinishedAt = clock.GetUtcNow().UtcDateTime.AddSeconds(30), State = ScriptRunState.Done, TimeoutSeconds = 60,
            });
            await db.SaveChangesAsync();
        }
        await AccessAsync(s, Record("root", LogonKind.Su, null, target: "deploy") with { Channel = LinuxLogins.Channel });
        Assert.AreEqual(0, (await AlarmsAsync(s.Id)).Open.Count, "runuser for run_as");
        await AccessAsync(s, Record("root", LogonKind.Su, null, target: "postgres") with { Channel = LinuxLogins.Channel });
        var open = (await AlarmsAsync(s.Id)).Open.Single();
        Assert.AreEqual(("root became postgres via su", PNMTStatusCodes.LINUX_LOGIN_WARNING), (open.Message, open.Code));
    }
}
