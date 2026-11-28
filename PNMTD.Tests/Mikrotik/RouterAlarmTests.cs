using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Alarms;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Mikrotik;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Mikrotik;
using PNMTD.Models.Db;
using PNMTD.Models.Enums;
using static PNMTD.Tests.Mikrotik.MikrotikRouterTests;

namespace PNMTD.Tests.Mikrotik;

/// <summary>
/// Routers' login warnings and condition (docs/fix-run1-plan.md §6, §13 step 4), against the simulated router of
/// <see cref="MikrotikRouterTests"/> with its log: a login raises 944 until acknowledged, the <c>pnmt</c> poll and an admin job never
/// count, successful and failed logins and the ways, the excepted accounts and networks, the setting relevelling and ending its
/// alarms, the condition's order (440, 441, 442, failure alarms, warning alarms, 240), an acknowledgement between polls, the
/// interval's maximum and the jitter's spread.
/// </summary>
[TestClass]
public sealed class RouterAlarmTests
{
    private static TestApp app = null!;
    private static FakeConnector routers = null!;
    private static HttpClient user = null!;
    private static Guid hostId;
    private static int addresses;

    /// <summary>PNMTD's address as the routers see it: the poll's own session's.</summary>
    private const string Pnmt = "10.99.0.1";

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        routers = new FakeConnector();
        app = new TestApp(services: s => s.Replace(ServiceDescriptor.Singleton<IRouterConnector>(routers)));
        user = app.Client(Roles.User);
        var host = await (await app.Client(Roles.Admin).PostJsonAsync("/api/v1/hosts", new HostRequest { Name = $"router-alarm-tests-{Guid.NewGuid():N}" }))
            .ReadAsync<HostDetail>();
        hostId = host.Id;
    }

    /// <summary>The routers' warnings and failures would crowd other classes' dashboards: their host goes off.</summary>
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

    /// <summary>A router at an address of its own, polled once: its log's first read is history and raises nothing.</summary>
    private static async Task<(Guid Id, FakeRouter Fake)> RouterAsync(RouterLoginAlarmSettings? logins, params (DateTime At, string Message)[] history)
    {
        var address = $"198.51.100.{Interlocked.Increment(ref addresses)}";
        var response = await user.PostJsonAsync("/api/v1/sensors", new SensorRequest
        {
            HostId = hostId, Type = SensorType.MIKROTIK, Name = $"router {address}", Interval = 300, GracePeriod = 600,
            Mikrotik = new MikrotikRouterRequest { Mode = MikrotikMode.DirectSsh, Address = address, SourceAddress = "192.0.2.10", Logins = logins },
        });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        var id = (await response.ReadAsync<SensorDetail>()).Id;
        var fake = FakeRouter.From("7.25.1");
        routers.Add(address, fake);
        Log(fake, history);
        await PollAsync(id);
        return (id, fake);
    }

    /// <summary>The log the poll reads, with the users (admin and backup in full, pnmt in pnmt-read) and pnmt logged in from PNMTD.</summary>
    private static void Log(FakeRouter fake, params (DateTime At, string Message)[] lines)
    {
        static string Local(DateTime utc) => Clock.ToLocal(utc).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var json = JsonNode.Parse(fake.Output)!;
        json["clock"] = Local(Clock.UtcNow);
        json["users"] = new JsonArray(
            new JsonObject { ["name"] = "admin", ["group"] = "full" },
            new JsonObject { ["name"] = "backup", ["group"] = "full" },
            new JsonObject { ["name"] = "pnmt", ["group"] = "pnmt-read" });
        json["groups"] = new JsonArray(
            new JsonObject { ["name"] = "full", ["policy"] = new JsonArray("read", "write", "policy") },
            new JsonObject { ["name"] = "pnmt-read", ["policy"] = new JsonArray("ssh", "read") });
        json["active"] = new JsonArray(new JsonObject { ["name"] = "pnmt", ["when"] = Local(Clock.UtcNow), ["address"] = Pnmt, ["via"] = "ssh" });
        json["log"] = new JsonArray(lines.Select((l, i) => (JsonNode)new JsonObject
        {
            [".id"] = $"*{i + 1}", ["time"] = Local(l.At), ["topics"] = "system,info,account", ["message"] = l.Message,
        }).ToArray());
        fake.Output = json.ToJsonString();
    }

    private static Task<RouterPollOutcome> PollAsync(Guid id) =>
        app.Services.GetRequiredService<RouterPollService>().PollAsync(id, wait: true, CancellationToken.None);

    private static async Task<EventEntity> LastEventAsync(Guid id)
    {
        await using var db = app.NewDb();
        return await db.Events.AsNoTracking().Where(e => e.SensorId == id).OrderByDescending(e => e.Created).FirstAsync();
    }

    private static async Task<SensorAlarmsView> AlarmsAsync(Guid id) =>
        await (await app.Client(Roles.Viewer).GetAsync($"/api/v1/sensors/{id}/alarms")).ReadAsync<SensorAlarmsView>();

    private static Task<HttpResponseMessage> AcknowledgeAsync(Guid id, Guid? alarm = null, string? note = null) =>
        user.PostJsonAsync(alarm is { } one ? $"/api/v1/sensors/{id}/alarms/{one}/acknowledge" : $"/api/v1/sensors/{id}/alarms/acknowledge",
            new SensorAlarmAcknowledgeRequest(note, true));

    private static async Task<SensorDetail> SaveLoginsAsync(Guid id, RouterLoginAlarmSettings logins)
    {
        var sensor = await (await user.GetAsync($"/api/v1/sensors/{id}")).ReadAsync<SensorDetail>();
        var m = sensor.Mikrotik!;
        var response = await user.PutJsonAsync($"/api/v1/sensors/{id}", new SensorRequest
        {
            HostId = hostId, Type = SensorType.MIKROTIK, Name = sensor.Name, Interval = sensor.Interval, GracePeriod = sensor.GracePeriod, Enabled = true,
            Mikrotik = new MikrotikRouterRequest
            {
                Mode = m.Mode, Address = m.Address, SourceAddress = m.SourceAddress, BackupIntervalHours = m.BackupIntervalHours, Logins = logins,
            },
        });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return await response.ReadAsync<SensorDetail>();
    }

    private static readonly RouterLoginAlarmSettings Warning = new() { Level = AlarmLevel.Warning };

    // --- login warnings ---------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task A_login_raises_944_until_acknowledged()
    {
        var earlier = Clock.UtcNow.AddMinutes(-20);
        var (id, fake) = await RouterAsync(Warning, (earlier, "user admin logged in from 10.0.0.9 via winbox"));
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_OK, (await LastEventAsync(id)).Code, "the first read is the log's history");
        Assert.AreEqual(0, (await AlarmsAsync(id)).Open.Count);

        var at = Clock.UtcNow.AddSeconds(-30);
        Log(fake, (earlier, "user admin logged in from 10.0.0.9 via winbox"), (at, "user admin logged in from 10.0.0.5 via winbox"));
        var outcome = await PollAsync(id);
        Assert.IsTrue(outcome.Succeeded, outcome.Message);
        var last = await LastEventAsync(id);
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_LOGIN_WARNING, "admin logged in from 10.0.0.5 via winbox"), (last.Code, last.Message));
        Assert.AreEqual($"mikrotik:{(await RouterRowAsync(id)).Address}", last.Source, "the poll's own source");
        var alarm = (await AlarmsAsync(id)).Open.Single();
        Assert.AreEqual((SensorAlarmKinds.Login, AlarmLevel.Warning, 1), (alarm.Kind, alarm.Level, alarm.Count));

        // Read again, the same line counts once; the same person from there again adds to the alarm.
        await PollAsync(id);
        Assert.AreEqual(1, (await AlarmsAsync(id)).Open.Single().Count);
        Log(fake, (at, "user admin logged in from 10.0.0.5 via winbox"), (Clock.UtcNow.AddSeconds(-5), "user admin logged in from 10.0.0.5 via winbox"));
        await PollAsync(id);
        Assert.AreEqual(2, (await AlarmsAsync(id)).Open.Single().Count);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_LOGIN_WARNING, (await LastEventAsync(id)).Code, "it lasts from poll to poll");

        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(id, alarm.Id, "that was me")).StatusCode);
        last = await LastEventAsync(id);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_OK, last.Code, "OK at once");
        Assert.AreEqual("Acknowledged by Test User (test-user): admin logged in from 10.0.0.5 via winbox; note: that was me", last.Message);
        Assert.AreEqual("acknowledge:test-user", last.Source);
        var ended = (await AlarmsAsync(id)).Ended.Single();
        Assert.AreEqual(("acknowledged", "Test User (test-user)", "that was me"), (ended.EndedBy, ended.AcknowledgedByName, ended.Note));
        await PollAsync(id);
        Assert.AreEqual("RouterOS 7.25.1 (stable) · CHR QEMU Standard PC (i440FX + PIIX, 1996)", (await LastEventAsync(id)).Message);
    }

    private static async Task<MikrotikRouterEntity> RouterRowAsync(Guid id)
    {
        await using var db = app.NewDb();
        return await db.MikrotikRouters.AsNoTracking().SingleAsync(r => r.SensorId == id);
    }

    [TestMethod]
    public async Task PNMTs_poll_and_admin_jobs_never_count()
    {
        var (id, fake) = await RouterAsync(Warning);
        var now = Clock.UtcNow;
        await using (var db = app.NewDb())
        {
            // An update job that logged in as admin from PNMTD's address, ten to eight minutes ago.
            db.MikrotikJobs.Add(new MikrotikJobEntity
            {
                Id = Guid.NewGuid(), BatchId = Guid.NewGuid(), Kind = MikrotikJobKind.Update, SensorId = id, RouterName = "router", State = MikrotikJobState.Succeeded,
                AdminUsername = "admin", CreatedAt = now.AddMinutes(-11), StartedAt = now.AddMinutes(-10), FinishedAt = now.AddMinutes(-8),
            });
            await db.SaveChangesAsync();
        }
        Log(fake,
            (now.AddMinutes(-12), $"user pnmt logged in from {Pnmt} via ssh"),
            (now.AddMinutes(-12), $"login failure for user pnmt from {Pnmt} via ssh"),
            (now.AddMinutes(-9), $"user admin logged in from {Pnmt} via ssh"),
            (now.AddMinutes(-1), $"user admin logged in from {Pnmt} via ssh"));
        await PollAsync(id);
        var open = (await AlarmsAsync(id)).Open.Single();
        Assert.AreEqual(1, open.Count, "the job's login and the poll's are PNMT's own; the admin's later one is someone's");
        Assert.AreEqual($"admin logged in from {Pnmt} via ssh", open.Message);
    }

    [TestMethod]
    public async Task Successful_failed_and_the_ways()
    {
        var (id, fake) = await RouterAsync(new RouterLoginAlarmSettings
        {
            Level = AlarmLevel.Failure, Successful = false, Failed = true, Ways = [RouterLoginWay.Winbox, RouterLoginWay.Ssh],
        });
        var at = Clock.UtcNow.AddSeconds(-20);
        Log(fake,
            (at, "user admin logged in from 203.0.113.9 via winbox"),
            (at, "login failure for user admin from 203.0.113.9 via winbox"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (2)"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (3)"),
            (at, "login failure for user admin from 203.0.113.8 via web"),
            (at, "login failure for user root from 203.0.113.7 via ssh"));
        await PollAsync(id);
        var open = (await AlarmsAsync(id)).Open.OrderBy(a => a.Message).ToList();
        CollectionAssert.AreEqual(new[] { "1 failed login for root from 203.0.113.7 via ssh", "3 failed logins for admin from 203.0.113.9 via winbox" },
            open.Select(a => a.Message).ToArray(), "no successful login, nothing by WebFig");
        Assert.IsTrue(open.All(a => a is { Level: AlarmLevel.Failure, Code: PNMTStatusCodes.MIKROTIK_LOGIN }));
        Assert.AreEqual(3, open[1].Count);
        var last = await LastEventAsync(id);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_LOGIN, last.Code);
        StringAssert.EndsWith(last.Message, " (and 1 more open)");

        // More failures in the same ten minutes add to the alarm.
        Log(fake,
            (at, "login failure for user admin from 203.0.113.9 via winbox"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (2)"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (3)"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (4)"),
            (at, "login failure for user admin from 203.0.113.9 via winbox (5)"));
        await PollAsync(id);
        Assert.AreEqual(5, (await AlarmsAsync(id)).Open.Single(a => a.Message.Contains("203.0.113.9")).Count);
    }

    [TestMethod]
    public async Task Excepted_accounts_and_networks_never_raise()
    {
        var (id, fake) = await RouterAsync(new RouterLoginAlarmSettings { Level = AlarmLevel.Warning, ExceptAccounts = ["Backup"], ExceptNetworks = ["10.8.0.0/16"] });
        var at = Clock.UtcNow.AddSeconds(-20);
        Log(fake,
            (at, "user backup logged in from 10.0.0.5 via ssh"),
            (at, "user admin logged in from 10.8.3.4 via winbox"),
            (at, "user admin logged in via local"));
        await PollAsync(id);
        var open = (await AlarmsAsync(id)).Open.Single();
        Assert.AreEqual("admin logged in via local", open.Message, "the console has no source: never excepted by a network");
    }

    [TestMethod]
    public async Task The_setting_relevels_and_ends_its_alarms_at_once()
    {
        var (id, fake) = await RouterAsync(Warning);
        Log(fake, (Clock.UtcNow.AddSeconds(-20), "user admin logged in from 10.0.0.5 via webfig"));
        await PollAsync(id);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_LOGIN_WARNING, (await LastEventAsync(id)).Code);

        var detail = await SaveLoginsAsync(id, new RouterLoginAlarmSettings { Level = AlarmLevel.Failure, ExceptNetworks = [" 10.8.0.1 "] });
        CollectionAssert.AreEqual(new[] { "10.8.0.1/32" }, detail.Mikrotik!.Logins.ExceptNetworks.ToArray(), "normalised");
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_LOGIN, (await LastEventAsync(id)).Code, "relevelled, and written at once");
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_LOGIN, (await AlarmsAsync(id)).Open.Single().Code);

        await SaveLoginsAsync(id, new RouterLoginAlarmSettings { Level = AlarmLevel.Off });
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_OK, (await LastEventAsync(id)).Code, "switched off: its alarms end, OK at once");
        Assert.AreEqual(SensorAlarmEntity.SettingOff, (await AlarmsAsync(id)).Ended.Single().EndedBy);

        var bad = await user.PutJsonAsync($"/api/v1/sensors/{id}", new SensorRequest
        {
            HostId = hostId, Type = SensorType.MIKROTIK, Name = "x", Interval = 300, GracePeriod = 600, Enabled = true,
            Mikrotik = new MikrotikRouterRequest { Mode = MikrotikMode.DirectSsh, Address = detail.Mikrotik.Address, Logins = new() { ExceptNetworks = ["not a network"] } },
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.IsTrue((await bad.ProblemAsync()).GetProperty("errors").TryGetProperty("mikrotik.logins.exceptNetworks.0", out _));
    }

    [TestMethod]
    public void A_login_read_a_poll_late_still_counts()
    {
        var now = DateTime.UtcNow;
        Assert.AreEqual(now.AddHours(-24), RouterLoginAlarms.Since(now, 300), "a day, as on servers");
        Assert.AreEqual(now.AddHours(-48), RouterLoginAlarms.Since(now, 86_400), "polled daily: a login just after a poll is read a day later");
    }

    /// <summary>docs/fix-run1-plan.md §3.4: every code PNMT writes is in the catalog, and each warning with its failure, the pair the docs show.</summary>
    [TestMethod]
    public void The_catalog_has_every_code_and_each_warning_with_its_failure()
    {
        var catalog = PNMTD.Services.Domain.SystemService.StatusCodes(licenses: true).ToDictionary(c => c.Code);
        var constants = typeof(PNMTStatusCodes).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(int)).ToDictionary(f => f.Name, f => (int)f.GetRawConstantValue()!);
        CollectionAssert.AreEquivalent(Array.Empty<string>(), constants.Where(c => !catalog.ContainsKey(c.Value)).Select(c => c.Key).ToArray(), "missing from the catalog");
        foreach (var warning in catalog.Values.Where(c => c.Kind == CodeKind.Warning))
        {
            Assert.IsTrue(catalog.TryGetValue(warning.Code - 500, out var failure) && failure.Kind == CodeKind.Failure, $"{warning.Code} has no failure twin");
            Assert.IsFalse(warning.Success);
        }
        CollectionAssert.IsSubsetOf(new[] { 444, 944, 455, 955, 468, 968, 953, 954, 962, 963, 964, 965, 435, 935 }, catalog.Keys.ToArray());
    }

    // --- the condition ---------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task The_condition_is_440_then_441_then_442_then_failure_then_warning_alarms_then_240()
    {
        // A fake clock in the past, on a whole second from one read: nothing is left dated in the future.
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds()));
        Clock.Provider = clock;
        var (id, fake) = await RouterAsync(Warning);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_OK, (await LastEventAsync(id)).Code);

        async Task<SensorAlarmEntity> RaiseAsync(AlarmLevel level, string key, string message)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            await using var db = app.NewDb();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var code = level == AlarmLevel.Warning ? PNMTStatusCodes.MIKROTIK_LOGIN_WARNING : PNMTStatusCodes.MIKROTIK_LOGIN;
            var (alarm, _) = await SensorAlarmService.RaiseAsync(db, id, new AlarmRaise(SensorAlarmKinds.Login, key, level, code, message), CancellationToken.None);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return alarm;
        }
        async Task<(int Code, string? Message)> PollAtAsync(int minutes = 1)
        {
            clock.Advance(TimeSpan.FromMinutes(minutes));
            await PollAsync(id);
            var e = await LastEventAsync(id);
            return (e.Code, e.Message);
        }
        async Task SetBackupFailuresAsync(int failures)
        {
            await using var db = app.NewDb();
            await db.MikrotikRouters.Where(r => r.SensorId == id).ExecuteUpdateAsync(u => u
                .SetProperty(r => r.BackupFailures, failures).SetProperty(r => r.LastBackupError, failures > 0 ? "The export timed out after 120 s" : null));
        }

        var failure = await RaiseAsync(AlarmLevel.Failure, "ok|eve|203.0.113.66", "eve logged in from 203.0.113.66 via api");
        var warning = await RaiseAsync(AlarmLevel.Warning, "ok|admin|10.0.0.5", "admin logged in from 10.0.0.5 via winbox");
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_LOGIN, "eve logged in from 203.0.113.66 via api (and 1 more open)"), await PollAtAsync(),
            "a failure alarm before a newer warning alarm");

        await SetBackupFailuresAsync(2);
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_BACKUP_FAILED, "Backups failing: The export timed out after 120 s"), await PollAtAsync(), "442 before the alarms");

        fake.Failure = (RouterFailureKind.AuthenticationFailed, "SSH: permission denied (publickey)");
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_ACCESS_DENIED, "SSH login as pnmt refused"), await PollAtAsync(), "441 at once");

        // Between polls, an acknowledgement writes what still holds.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(id, warning.Id)).StatusCode);
        var acknowledged = await LastEventAsync(id);
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_ACCESS_DENIED,
            "Acknowledged by Test User (test-user): admin logged in from 10.0.0.5 via winbox; now: SSH login as pnmt refused"), (acknowledged.Code, acknowledged.Message));

        fake.Failure = (RouterFailureKind.Unreachable, "SSH: connection timed out");
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_ACCESS_DENIED, (await PollAtAsync()).Code, "within the grace period nothing new is written");
        var unreachable = await PollAtAsync(11);
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_UNREACHABLE, unreachable.Code, "440 after the grace period");
        StringAssert.EndsWith(unreachable.Message, ": SSH: connection timed out");

        fake.Failure = null;
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_BACKUP_FAILED, (await PollAtAsync()).Code, "back: the backups still fail");
        await SetBackupFailuresAsync(0);
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_LOGIN, "eve logged in from 203.0.113.66 via api"), await PollAtAsync(), "an alarm never clears by itself");

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual(HttpStatusCode.OK, (await AcknowledgeAsync(id)).StatusCode);
        Assert.AreEqual((PNMTStatusCodes.MIKROTIK_OK, "Acknowledged by Test User (test-user): eve logged in from 203.0.113.66 via api"),
            ((await LastEventAsync(id)).Code, (await LastEventAsync(id)).Message));
        Assert.AreEqual(PNMTStatusCodes.MIKROTIK_OK, (await PollAtAsync()).Code);
        Assert.AreEqual(failure.Id, (await AlarmsAsync(id)).Ended.First().Id);
    }

    [TestMethod]
    public async Task Change_events_come_before_the_condition()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds()));
        Clock.Provider = clock;
        var (id, fake) = await RouterAsync(Warning);
        Log(fake, (Clock.UtcNow, "user admin logged in from 10.0.0.5 via winbox"));
        fake.Set(uptime: "00:00:30", version: "7.25.2");
        clock.Advance(TimeSpan.FromMinutes(5));
        await PollAsync(id);
        await using var db = app.NewDb();
        var events = await db.Events.AsNoTracking().Where(e => e.SensorId == id).OrderBy(e => e.Created).Select(e => e.Code).ToListAsync();
        CollectionAssert.AreEqual(new[] { 240, 241, 242, 944 }, events.ToArray(), "the restart and the update, then the condition, under a clock that doesn't move");
    }

    // --- the interval and the jitter (§6.1) ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task The_interval_is_a_minute_to_a_day()
    {
        async Task<HttpStatusCode> CreateAsync(int interval) => (await user.PostJsonAsync("/api/v1/sensors", new SensorRequest
        {
            HostId = hostId, Type = SensorType.MIKROTIK, Name = "x", Interval = interval, GracePeriod = 600,
            Mikrotik = new MikrotikRouterRequest { Mode = MikrotikMode.DirectSsh, Address = "198.51.100.250" },
        })).StatusCode;
        Assert.AreEqual(HttpStatusCode.BadRequest, await CreateAsync(86_401));
        Assert.AreEqual(HttpStatusCode.BadRequest, await CreateAsync(59));
        Assert.AreEqual(HttpStatusCode.Created, await CreateAsync(86_400));
        Assert.AreEqual(HttpStatusCode.Created, await CreateAsync(60));
    }

    [TestMethod]
    public async Task The_detail_shows_the_last_polls_duration_and_the_next_poll()
    {
        var (id, _) = await RouterAsync(null);
        var m = (await (await user.GetAsync($"/api/v1/sensors/{id}")).ReadAsync<SensorDetail>()).Mikrotik!;
        Assert.IsNotNull(m.LastPollMilliseconds);
        Assert.AreEqual(m.LastPollAt!.Value + TimeSpan.FromSeconds(300) + RouterPoller.Jitter(id, 300), m.NextPollAt);
        Assert.AreEqual(AlarmLevel.Off, m.Logins.Level, "off by default");
        CollectionAssert.AreEqual(RouterLoginAlarmSettings.AllWays.ToArray(), m.Logins.Ways.ToArray());
    }

    [TestMethod]
    public void The_jitter_is_stable_and_spreads_routers_added_together()
    {
        var id = Guid.NewGuid();
        Assert.AreEqual(RouterPoller.Jitter(id, 300), RouterPoller.Jitter(id, 300), "the same at every poll");
        Assert.AreEqual(RouterPoller.Jitter(id, 60), RouterPoller.Jitter(id, 30), "the interval in effect: 60 s at least");

        // Up to 10 % of the interval, evenly: each tenth of that range gets about a tenth of 2000 routers.
        var jitters = Enumerable.Range(0, 2000).Select(_ => RouterPoller.Jitter(Guid.NewGuid(), 300).TotalSeconds).ToList();
        Assert.IsTrue(jitters.All(j => j is >= 0 and < 30), "0 to 30 s for 5 minutes");
        foreach (var tenth in Enumerable.Range(0, 10))
        {
            var share = jitters.Count(j => j >= tenth * 3 && j < (tenth + 1) * 3) / 2000.0;
            Assert.IsTrue(share is > 0.06 and < 0.14, $"{share:P0} of the routers in the tenth {tenth}");
        }

        // Ids made one after another (version 7) spread as well: 100 routers added together, polled first in the same tick, come
        // back over the 10-second ticks of 30 seconds, not all in one.
        var now = DateTime.UtcNow;
        var next = Enumerable.Range(0, 100).Select(_ => RouterPoller.NextPollAt(Guid.CreateVersion7(), 300, now, now)).ToList();
        var ticks = next.GroupBy(n => (long)((n - now).TotalSeconds / 10)).ToList();
        Assert.IsGreaterThanOrEqualTo(3, ticks.Count, string.Join(", ", ticks.Select(t => $"{t.Key}: {t.Count()}")));
        Assert.IsTrue(ticks.All(t => t.Count() <= 60), "no tick takes most of them");
        Assert.IsTrue(next.All(n => n >= now.AddSeconds(300) && n < now.AddSeconds(330)));
        Assert.IsTrue(RouterPoller.Due(id, 300, null, now), "never polled: due at once");
        Assert.IsFalse(RouterPoller.Due(id, 300, now.AddSeconds(-299), now));
        Assert.IsTrue(RouterPoller.Due(id, 300, now.AddSeconds(-330), now));
    }
}
