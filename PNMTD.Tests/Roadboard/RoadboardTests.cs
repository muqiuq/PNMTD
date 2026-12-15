using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Availability;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Roadboard;
using PNMTD.Tests.Api.V1;
using PNMTD.Tests.Connectors;

namespace PNMTD.Tests.Roadboard;

/// <summary>
/// The roadboard (docs/roadboard-plan.md): links that scanners can read freely and a tap uses once (§5.3), the device cookie and the access
/// check (§5.4), removal and what the phone is told (§5.5), the capped rights (§5.6), the lock (§5.7), the plan's own column and notes (§9),
/// the status line (§8), and the hosting under /pnmt-road (§4.2). People with Roadboard: Use are made here, each with a group of their own.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RoadboardTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?> { ["Roadboard:MaxDevices"] = "3" }, services: ConnectorHarness.Install);
        admin = app.Client(Roles.Admin);
    }

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    [TestInitialize]
    public async Task Reset()
    {
        app.Services.GetRequiredService<RoadboardRuntime>().Reset();
        await ConfigureAsync(c => c with
        {
            Enabled = true, Lock = RoadLockMode.Optional, Plan = c.Plan with { Enabled = true, Edit = true, Team = true }, BoardMessages = RoadBoardMessages.Off,
            Elements = [.. c.Elements.Where(e => e.Type != RoadElementType.Text)],
        });
        await using var db = app.NewDb();
        await db.RoadboardStatus.ExecuteDeleteAsync();
    }

    // --- helpers ---------------------------------------------------------------------------------------------------------------------

    private static async Task ConfigureAsync(Func<RoadConfig, RoadConfig> change)
    {
        var detail = await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>();
        using var response = await admin.PutJsonAsync("/api/v1/roadboard/config", new { config = change(detail.Config), revision = detail.Revision });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>A new person with Roadboard: Use (and more), in a group of their own; in the plan with a short code when asked.</summary>
    private static async Task<UserEntity> PersonAsync(bool inPlan = false, params (Area Area, Level Level)[] more)
    {
        await using var db = app.NewDb();
        var id = Guid.NewGuid();
        var name = $"road-{id:N}"[..20];
        var group = new GroupEntity { Id = Guid.NewGuid(), Name = $"g-{name}", NormalizedName = $"g-{name}".ToUpperInvariant() };
        db.Groups.Add(group);
        db.GroupRights.Add(new GroupRightEntity { GroupId = group.Id, Area = Area.Roadboard, Level = Level.Use });
        foreach (var (area, level) in more)
        {
            db.GroupRights.Add(new GroupRightEntity { GroupId = group.Id, Area = area, Level = level });
        }
        var user = new UserEntity
        {
            Id = id, Username = name, NormalizedUsername = name, DisplayName = $"Road {id.ToString()[..4]}", PasswordHash = "x",
            SecurityStamp = PNMTD.Auth.UserAccounts.NewStamp(), CreatedAt = Clock.UtcNow, IsActive = true, InPlan = inPlan,
            ShortCode = inPlan ? id.ToString("N")[..3].ToUpperInvariant() : null,
        };
        user.Groups.Add(new UserGroupEntity { UserId = id, GroupId = group.Id });
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    /// <summary>A link for a person, made by the service as their account page would (the step-up is the API's, tested apart).</summary>
    private static async Task<string> LinkAsync(Guid userId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var link = await scope.ServiceProvider.GetRequiredService<RoadboardDevices>()
            .CreateLinkAsync(userId, new UserRights(true, new Dictionary<Area, Level>()), null, CancellationToken.None);
        StringAssert.Contains(link.Url, "/pnmt-road/pnmr_");
        return link.Url[(link.Url.LastIndexOf('/') + 1)..];
    }

    /// <summary>A browser of its own (its own cookies), signed out, from an address.</summary>
    private static HttpClient Phone(string from = ConnectorHarness.Office)
    {
        var client = app.Client();
        client.DefaultRequestHeaders.Add(ConnectorHarness.AddressHeader, from);
        return client;
    }

    /// <summary>The app's write: its header and JSON (§5.4).</summary>
    private static Task<HttpResponseMessage> WriteAsync(HttpClient phone, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, "/pnmt-road/api" + path)
        {
            Content = JsonContent.Create(body ?? new { }, options: ApiJson.Options),
        };
        request.Headers.Add("X-Roadboard", "1");
        return phone.SendAsync(request);
    }

    private static async Task<HttpClient> ConnectedAsync(Guid userId, string? name = null)
    {
        var code = await LinkAsync(userId);
        var phone = Phone();
        using var response = await WriteAsync(phone, HttpMethod.Post, "/connect", new { code, name });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        return phone;
    }

    private static async Task<string> CodeOf(HttpResponseMessage response) => (await response.ProblemAsync()).GetProperty("code").GetString()!;

    // --- links and scanners (§5.3) -----------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ReadingALinkChangesNothingAndOnlyTheTapsPostConnectsOnce()
    {
        var person = await PersonAsync();
        var code = await LinkAsync(person.Id);
        // Scanners and previews: the shell and the read, many times, from several addresses, with GET and HEAD.
        for (var i = 0; i < 20; i++)
        {
            using var scanner = Phone($"40.94.{i}.7");
            using var shell = await scanner.GetAsync($"/pnmt-road/{code}");
            Assert.AreEqual(HttpStatusCode.OK, shell.StatusCode);
            using var read = await scanner.GetAsync($"/pnmt-road/api/link/{code}");
            Assert.AreEqual(HttpStatusCode.OK, read.StatusCode, await read.Content.ReadAsStringAsync());
            using var head = await scanner.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"/pnmt-road/api/link/{code}"));
            Assert.AreNotEqual(HttpStatusCode.Created, head.StatusCode);
        }
        var preview = await (await Phone().GetAsync($"/pnmt-road/api/link/{code}")).ReadAsync<RoadLinkPreview>();
        Assert.AreEqual(person.DisplayName, preview.Person, "the question names whose link it is");
        await using (var db = app.NewDb())
        {
            var link = await db.RoadboardLinks.AsNoTracking().SingleAsync(l => l.CodeHash == RoadTokens.Hash(code));
            Assert.IsNull(link.UsedAt, "reading never uses the link");
            Assert.IsFalse(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RoadboardLinkRefused && a.TargetId == person.Id.ToString()),
                "reads aren't audited");
        }
        Assert.IsNull(app.Services.GetRequiredService<RoadboardRuntime>().Guard.BlockedUntil(ConnectorHarness.Office));

        // A POST a link checker might send, without the app's header: refused, the link still open.
        var phone = Phone();
        using (var plain = await phone.PostAsJsonAsync("/pnmt-road/api/connect", new { code }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, plain.StatusCode);
            Assert.AreEqual("csrf", await CodeOf(plain));
        }

        // The tap.
        using (var connect = await WriteAsync(phone, HttpMethod.Post, "/connect", new { code, name = "Test phone" }))
        {
            Assert.AreEqual(HttpStatusCode.OK, connect.StatusCode, await connect.Content.ReadAsStringAsync());
            var cookie = connect.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(RoadboardDevices.CookieName + "=pnmrd_", StringComparison.Ordinal));
            StringAssert.Contains(cookie.ToLowerInvariant(), "httponly");
            StringAssert.Contains(cookie.ToLowerInvariant(), "samesite=strict");
            StringAssert.Contains(cookie.ToLowerInvariant(), "path=/pnmt-road");
        }
        using (var view = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.OK, view.StatusCode, await view.Content.ReadAsStringAsync());
            var v = await view.ReadAsync<RoadView>();
            Assert.AreEqual("Test phone", v.Device.Name);
            Assert.AreEqual(person.DisplayName, v.Person);
        }

        // Used: a second device's Connect is refused and audited; the same device is told it is connected already.
        using (var again = await WriteAsync(Phone("198.51.100.9"), HttpMethod.Post, "/connect", new { code }))
        {
            Assert.AreEqual(HttpStatusCode.Gone, again.StatusCode);
            Assert.AreEqual("link_used", await CodeOf(again));
        }
        using (var same = await WriteAsync(phone, HttpMethod.Post, "/connect", new { code }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, same.StatusCode);
            Assert.AreEqual("already_connected", await CodeOf(same));
        }
        await using (var db = app.NewDb())
        {
            Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RoadboardLinkRefused && a.TargetId == person.Id.ToString()));
            Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RoadboardDeviceConnected && a.Subjects.Contains(person.Id)));
        }
    }

    [TestMethod]
    public async Task UnknownCodesCountAndBlockTheAddress()
    {
        var scanner = Phone("192.0.2.77");
        for (var i = 0; i < 10; i++)
        {
            using var r = await scanner.GetAsync($"/pnmt-road/api/link/{RoadTokens.New(RoadTokens.LinkPrefix)}");
            Assert.AreEqual(HttpStatusCode.NotFound, r.StatusCode);
        }
        using var blocked = await scanner.GetAsync($"/pnmt-road/api/link/{RoadTokens.New(RoadTokens.LinkPrefix)}");
        Assert.AreEqual(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [TestMethod]
    public async Task ALinkFromTheAccountPageAsksForThePasswordAndRespectsTheLimit()
    {
        using (var noPassword = await admin.PostJsonAsync("/api/v1/account/roadboard/link", new { }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, noPassword.StatusCode, "the test session has no sign-in time: the step-up asks");
        }
        using (var ok = await admin.PostJsonAsync("/api/v1/account/roadboard/link", new { password = TestUsers.Password }))
        {
            Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode, await ok.Content.ReadAsStringAsync());
            StringAssert.Contains((await ok.ReadAsync<RoadLinkCreated>()).Url, "/pnmt-road/pnmr_");
        }
        var account = await (await admin.GetAsync("/api/v1/account/roadboard")).ReadAsync<RoadAccount>();
        Assert.IsTrue(account.Available);
        Assert.AreEqual(3, account.MaxDevices, "Roadboard__MaxDevices");
        Assert.IsNotNull(account.OpenLink);

        var person = await PersonAsync();
        for (var i = 0; i < 3; i++)
        {
            await ConnectedAsync(person.Id);
        }
        await using var scope = app.Services.CreateAsyncScope();
        var e = await Assert.ThrowsExactlyAsync<PNMTD.Api.ApiException>(() => scope.ServiceProvider.GetRequiredService<RoadboardDevices>()
            .CreateLinkAsync(person.Id, new UserRights(true, new Dictionary<Area, Level>()), null, CancellationToken.None));
        Assert.AreEqual("too_many_devices", e.Code);
    }

    // --- access (§5.4) and removal (§5.5) ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task OnlyADeviceCookieOpensTheData()
    {
        using (var none = await Phone().GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, none.StatusCode);
            Assert.AreEqual("device_unknown", await CodeOf(none));
        }
        using (var session = await admin.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, session.StatusCode, "a signed-in session never counts on the roadboard");
        }
        // Every device endpoint but the link's two refuses without a device (EndpointAuditTests lists them as anonymous).
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, "/lock"), (HttpMethod.Post, "/unlock"), (HttpMethod.Get, "/plan"), (HttpMethod.Put, "/plan/cells"),
            (HttpMethod.Post, "/plan/notes"), (HttpMethod.Get, "/devices"), (HttpMethod.Post, "/devices/link"), (HttpMethod.Put, "/lock"),
            (HttpMethod.Post, "/lock/off"), (HttpMethod.Post, "/lock/now"), (HttpMethod.Post, "/lock/biometrics/options"), (HttpMethod.Delete, $"/devices/{Guid.NewGuid()}"),
            (HttpMethod.Get, "/messages"), (HttpMethod.Post, "/messages"), (HttpMethod.Post, $"/messages/{Guid.NewGuid()}/withdraw"),
        })
        {
            using var r = await WriteAsync(Phone(), method, path);
            Assert.AreEqual(HttpStatusCode.Unauthorized, r.StatusCode, $"{method} {path}");
        }
    }

    [TestMethod]
    public async Task ARemovedDeviceIsToldToLogOutAndItsCookiesExpire()
    {
        var person = await PersonAsync();
        var phone = await ConnectedAsync(person.Id);
        var other = await ConnectedAsync(person.Id, "Second");
        var view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();

        // From the other device: My devices → Remove.
        using (var remove = await WriteAsync(other, HttpMethod.Delete, $"/devices/{view.Device.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, remove.StatusCode, await remove.Content.ReadAsStringAsync());
        }
        using (var after = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, after.StatusCode);
            Assert.AreEqual("device_unknown", await CodeOf(after));
            var cookies = after.Headers.GetValues("Set-Cookie").ToList();
            Assert.IsTrue(cookies.Any(c => c.StartsWith(RoadboardDevices.CookieName + "=;", StringComparison.Ordinal)), string.Join(" | ", cookies));
        }
        // Disconnect this device: its own id.
        var second = await (await other.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
        using (var self = await WriteAsync(other, HttpMethod.Delete, $"/devices/{second.Device.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, self.StatusCode);
        }
        await using var db = app.NewDb();
        Assert.AreEqual(0, await db.RoadboardDevices.CountAsync(d => d.UserId == person.Id));
        Assert.AreEqual(2, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.RoadboardDeviceRemoved && a.Subjects.Contains(person.Id)));
    }

    [TestMethod]
    public async Task ADeactivatedPersonsDevicesGoAndARightTakenOnlyRefuses()
    {
        var person = await PersonAsync();
        var phone = await ConnectedAsync(person.Id);
        await using (var db = app.NewDb())
        {
            await db.GroupRights.Where(r => r.Area == Area.Roadboard && db.UserGroups.Any(m => m.UserId == person.Id && m.GroupId == r.GroupId))
                .ExecuteDeleteAsync();
        }
        app.Services.GetRequiredService<PNMTD.Auth.SessionCache>().Forget(person.Id);
        using (var noRight = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, noRight.StatusCode);
            Assert.AreEqual("no_right", await CodeOf(noRight));
        }
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(1, await db.RoadboardDevices.CountAsync(d => d.UserId == person.Id), "the device stays: the right may come back");
        }

        using (var deactivate = await admin.PutJsonAsync($"/api/v1/users/{person.Id}", new { displayName = person.DisplayName, isActive = false }))
        {
            Assert.AreEqual(HttpStatusCode.OK, deactivate.StatusCode, await deactivate.Content.ReadAsStringAsync());
        }
        using (var gone = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, gone.StatusCode);
        }
        await using (var db = app.NewDb())
        {
            Assert.AreEqual(0, await db.RoadboardDevices.CountAsync(d => d.UserId == person.Id));
        }
    }

    [TestMethod]
    public async Task WritesNeedTheAppsHeaderAndTheRoadboardSwitchRefusesWithoutWiping()
    {
        var person = await PersonAsync(inPlan: true);
        var phone = await ConnectedAsync(person.Id);
        using (var plain = await phone.PutAsJsonAsync("/pnmt-road/api/plan/cells", new { cells = Array.Empty<object>() }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, plain.StatusCode);
            Assert.AreEqual("csrf", await CodeOf(plain));
        }
        await ConfigureAsync(c => c with { Enabled = false });
        using (var off = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, off.StatusCode);
            Assert.AreEqual("roadboard_off", await CodeOf(off));
        }
        await using var db = app.NewDb();
        Assert.AreEqual(1, await db.RoadboardDevices.CountAsync(d => d.UserId == person.Id), "switched off, devices stay connected");
    }

    // --- the lock (§5.7) ---------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task APinLocksTheDataUntilUnlockedAndTenWrongOnesDisconnect()
    {
        var person = await PersonAsync();
        var phone = await ConnectedAsync(person.Id);
        using (var common = await WriteAsync(phone, HttpMethod.Put, "/lock", new { kind = "Pin", pin = "1234", lockAfterMinutes = 5 }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, common.StatusCode);
            Assert.AreEqual("pin_too_common", await CodeOf(common));
        }
        using (var set = await WriteAsync(phone, HttpMethod.Put, "/lock", new { kind = "Pin", pin = "4826", lockAfterMinutes = 5 }))
        {
            Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync());
        }
        using (var stillOpen = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.OK, stillOpen.StatusCode, "setting the lock leaves this app unlocked");
        }

        // The same device cookie without the unlock cookie: locked.
        var cookie = await DeviceCookieAsync(person.Id);
        var copy = Phone();
        copy.DefaultRequestHeaders.Add("Cookie", $"{RoadboardDevices.CookieName}={cookie}");
        using (var locked = await copy.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual((HttpStatusCode)423, locked.StatusCode);
            Assert.AreEqual("device_locked", await CodeOf(locked));
        }
        using (var info = await copy.GetAsync("/pnmt-road/api/lock"))
        {
            Assert.AreEqual(HttpStatusCode.OK, info.StatusCode, "the lock's own endpoint answers while locked");
        }
        using (var wrong = await WriteAsync(phone, HttpMethod.Post, "/unlock", new { pin = "0001" }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.AreEqual(9, (await wrong.ProblemAsync()).GetProperty("left").GetInt32());
        }
        using (var right = await WriteAsync(phone, HttpMethod.Post, "/unlock", new { pin = "4826" }))
        {
            Assert.AreEqual(HttpStatusCode.OK, right.StatusCode);
        }
        // Lock now (§11.2): the unlock ends on the server too.
        using (var now = await WriteAsync(phone, HttpMethod.Post, "/lock/now"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, now.StatusCode);
        }
        using (var lockedNow = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual((HttpStatusCode)423, lockedNow.StatusCode);
        }

        // Ten wrong in a row (the waits between them lifted here): the device is removed.
        HttpResponseMessage? last = null;
        for (var i = 0; i < 10; i++)
        {
            await using (var db = app.NewDb())
            {
                await db.RoadboardDevices.Where(d => d.UserId == person.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.LockBlockedUntil, (DateTime?)null));
            }
            last?.Dispose();
            last = await WriteAsync(phone, HttpMethod.Post, "/unlock", new { pin = "9990" });
        }
        Assert.AreEqual(HttpStatusCode.Unauthorized, last!.StatusCode);
        Assert.AreEqual("device_unknown", await CodeOf(last));
        last.Dispose();
        await using (var db = app.NewDb())
        {
            Assert.IsFalse(await db.RoadboardDevices.AnyAsync(d => d.UserId == person.Id && !d.Name.EndsWith(" (copy)")), "the phone's device is gone");
            Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RoadboardDeviceRemoved && a.Subjects.Contains(person.Id)
                && a.Detail!.Contains("ten wrong PINs")));
        }
    }

    [TestMethod]
    public async Task AFifthWrongPinWaitsAndARequiredLockShowsNothingUntilSet()
    {
        var person = await PersonAsync();
        var phone = await ConnectedAsync(person.Id);
        await ConfigureAsync(c => c with { Lock = RoadLockMode.Required });
        using (var required = await phone.GetAsync("/pnmt-road/api/view"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, required.StatusCode);
            Assert.AreEqual("lock_required", await CodeOf(required));
        }
        using (var set = await WriteAsync(phone, HttpMethod.Put, "/lock", new { kind = "Pin", pin = "5813", lockAfterMinutes = 1 }))
        {
            Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync());
        }
        using (var off = await WriteAsync(phone, HttpMethod.Post, "/lock/off", new { currentPin = "5813" }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, off.StatusCode, "a required lock can't be switched off");
        }
        for (var i = 0; i < 5; i++)
        {
            using var wrong = await WriteAsync(phone, HttpMethod.Post, "/unlock", new { pin = "1111" });
            Assert.AreEqual(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
        using var wait = await WriteAsync(phone, HttpMethod.Post, "/unlock", new { pin = "5813" });
        Assert.AreEqual(HttpStatusCode.TooManyRequests, wait.StatusCode, "from the fifth, a wait, even for the right PIN");
        Assert.AreEqual("pin_wait", await CodeOf(wait));
    }

    private static async Task<string> DeviceCookieAsync(Guid userId)
    {
        // The test can't read the HttpOnly cookie from the client; it makes a second secret for the same device instead.
        var secret = RoadTokens.New(RoadTokens.DevicePrefix);
        await using var db = app.NewDb();
        var device = await db.RoadboardDevices.SingleAsync(d => d.UserId == userId);
        var copy = new RoadboardDeviceEntity
        {
            Id = Guid.NewGuid(), UserId = userId, Name = device.Name + " (copy)", SecretHash = RoadTokens.Hash(secret), ConnectedAt = Clock.UtcNow,
            LockKind = device.LockKind, LockPinHash = device.LockPinHash, LockAfterMinutes = device.LockAfterMinutes,
        };
        db.RoadboardDevices.Add(copy);
        await db.SaveChangesAsync();
        return secret;
    }

    // --- the capped rights and page 1 (§5.6, §7) -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task ElementsShowOnlyWithTheirRightAndTheStatusLineOnlyWhenSet()
    {
        var person = await PersonAsync(false, (Area.Monitoring, Level.View));
        var phone = await ConnectedAsync(person.Id);
        await ConfigureAsync(c => c with
        {
            Elements = [.. c.Elements.Select(e => e with { Enabled = e.Type is not (RoadElementType.OnDuty or RoadElementType.Uplink) })],
        });
        var view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
        var types = view.Elements.Select(e => e.Type).ToList();
        CollectionAssert.Contains(types, RoadElementType.Errors);
        CollectionAssert.Contains(types, RoadElementType.Warnings);
        CollectionAssert.DoesNotContain(types, RoadElementType.Redmine, "no Redmine: View");
        CollectionAssert.DoesNotContain(types, RoadElementType.StatusLine, "an empty status line isn't there");

        using (var set = await admin.PutJsonAsync("/api/v1/roadboard/status", new { text = "Mail is down at the main site", kind = "Alert", until = (DateTime?)null }))
        {
            Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync());
        }
        app.Services.GetRequiredService<RoadboardRuntime>().Reset();
        view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
        var line = view.Elements.Single(e => e.Type == RoadElementType.StatusLine);
        Assert.AreEqual("Mail is down at the main site", line.Status!.Text);
        Assert.AreEqual(RoadStatusSource.Person, line.Status.Source);

        // Cookie never replaces a person's line.
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var e = await Assert.ThrowsExactlyAsync<PNMTD.Api.ApiException>(() => scope.ServiceProvider.GetRequiredService<RoadboardStatusService>()
                .SetByCookieAsync("All clear", BoardMessageKind.Success, null, new RoadStatusByCookie(null, null, null, null, PNMTD.Audit.AuditWho.Cookie("test")),
                    CancellationToken.None));
            Assert.AreEqual("person_status", e.Code);
        }
        using (var clear = await admin.DeleteAsync("/api/v1/roadboard/status"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, clear.StatusCode);
        }
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var set = await scope.ServiceProvider.GetRequiredService<RoadboardStatusService>().SetByCookieAsync("Maintenance of the VPN until 18:00",
                BoardMessageKind.Maintenance, TimeSpan.FromHours(30), new RoadStatusByCookie(1, null, null, null, PNMTD.Audit.AuditWho.Cookie("test")),
                CancellationToken.None);
            Assert.IsTrue(set.Until <= Clock.UtcNow.AddHours(24).AddMinutes(1), "Cookie's lines end within 24 hours");
        }
    }

    [TestMethod]
    public void TheCapNeverGivesTheAdminFlagOrMoreThanView()
    {
        var capped = RoadboardRights.For(new UserRights(true, new Dictionary<Area, Level>()));
        Assert.IsFalse(capped.IsAdmin);
        Assert.IsTrue(capped.Has(Area.Availability, Level.View));
        Assert.IsFalse(capped.Has(Area.Availability, Level.Edit));
        Assert.IsTrue(capped.Has(Area.Roadboard, Level.Use));
        Assert.IsFalse(capped.Has(Area.Roadboard, Level.Message));
        Assert.IsFalse(capped.Has(Area.Mail, Level.Read));
        Assert.IsTrue(capped.Has(Area.Boards, Level.Message), "a message to a board (§8.4)");
        Assert.IsFalse(capped.Has(Area.Boards, Level.Manage));
        var viewer = RoadboardRights.For(new UserRights(false, new Dictionary<Area, Level> { [Area.Boards] = Level.View, [Area.Roadboard] = Level.Use }));
        Assert.IsFalse(viewer.Has(Area.Boards, Level.Message), "the cap only lowers");
    }

    [TestMethod]
    public async Task TextsHostsWithErrorsAndCookieShowAsConfigured()
    {
        var person = await PersonAsync(false, (Area.Monitoring, Level.View));
        var phone = await ConnectedAsync(person.Id);
        var user = app.Client(Roles.Admin);
        var host = await V1.CreateHostAsync(user, V1.Unique("road"));
        try
        {
            var failing = await V1.CreateSensorAsync(user, host.Id, name: "disk");
            var warning = await V1.CreateSensorAsync(user, host.Id, name: "load");
            V1.AddEvents(app, failing.Id, (Clock.UtcNow.AddMinutes(-20), 500, "the disk is full"));
            V1.AddEvents(app, warning.Id, (Clock.UtcNow.AddMinutes(-10), 954, "a look"));
            app.ClearDashboardCache();
            await ConfigureAsync(c => c with
            {
                Elements =
                [
                    new RoadElement("text-a1b2c3", RoadElementType.Text, true, "Keys", new RoadElementSettings(Text: "**Safe** in room 2")),
                    new RoadElement("text-empty", RoadElementType.Text, true, null, new RoadElementSettings(Text: "  ")),
                    .. c.Elements.Select(e => e.Type switch
                    {
                        RoadElementType.Problems => e with { Enabled = true, Settings = e.Settings with { Warnings = false, Messages = false, Rows = 50 } },
                        RoadElementType.Cookie => e with { Enabled = true },
                        _ => e,
                    }),
                ],
            });
            var detail = await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>();
            Assert.AreEqual("text-a1b2c3", detail.Config.Elements[0].Id, "a text keeps its id and place");
            Assert.AreEqual(2, detail.Config.Elements.Count(e => e.Type == RoadElementType.Text));
            Assert.IsFalse(detail.Catalog.Single(c => c.Type == RoadElementType.Cookie).Available, "Cookie is off in the tests");

            var view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
            var text = view.Elements.Single(e => e.Type == RoadElementType.Text);
            Assert.AreEqual(("Keys", "**Safe** in room 2"), (text.Title, text.Markdown), "the empty text isn't there");
            CollectionAssert.DoesNotContain(view.Elements.Select(e => e.Type).ToList(), RoadElementType.Cookie, "without Cookie, its element goes");
            var mine = view.Elements.Single(e => e.Type == RoadElementType.Problems).Hosts!.Single(h => h.Name == host.Name);
            var sensor = mine.Sensors.Single();
            Assert.AreEqual(("disk", "Failing", (string?)null), (sensor.Name, sensor.State, sensor.Message), "no warnings and no messages when off");

            await ConfigureAsync(c => c with
            {
                Elements = [.. c.Elements.Select(e => e.Type == RoadElementType.Problems ? e with { Settings = e.Settings with { Warnings = true, Messages = true } } : e)],
            });
            app.Services.GetRequiredService<RoadboardRuntime>().Reset();
            view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
            mine = view.Elements.Single(e => e.Type == RoadElementType.Problems).Hosts!.Single(h => h.Name == host.Name);
            CollectionAssert.AreEquivalent(new[] { "disk:Failing:the disk is full", "load:Warning:a look" },
                mine.Sensors.Select(x => $"{x.Name}:{x.State}:{x.Message}").ToList());

            // Without Monitoring: View, no hosts; a text shows to everyone.
            var other = await ConnectedAsync((await PersonAsync()).Id);
            view = await (await other.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
            CollectionAssert.AreEqual(new[] { RoadElementType.Text }, view.Elements.Select(e => e.Type).Where(t => t is RoadElementType.Text or RoadElementType.Problems).ToList());

            // At most five texts, each at most 8,000 characters.
            var current = await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>();
            var six = current.Config with
            {
                Elements = [.. Enumerable.Range(0, 6).Select(i => new RoadElement($"text-00000{i}", RoadElementType.Text, true, null, new RoadElementSettings(Text: "x"))),
                    .. current.Config.Elements.Where(e => e.Type != RoadElementType.Text)],
            };
            using (var many = await admin.PutJsonAsync("/api/v1/roadboard/config", new { config = six, revision = current.Revision }))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, many.StatusCode);
            }
            var tooLong = current.Config with
            {
                Elements = [.. current.Config.Elements.Select(e => e.Id == "text-a1b2c3" ? e with { Settings = e.Settings with { Text = new string('x', 8001) } } : e)],
            };
            using (var bad = await admin.PutJsonAsync("/api/v1/roadboard/config", new { config = tooLong, revision = current.Revision }))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
                StringAssert.Contains(await bad.Content.ReadAsStringAsync(), "config.elements[0].settings.text");
            }
        }
        finally
        {
            await user.DeleteAsync($"/api/v1/hosts/{host.Id}");
            app.ClearDashboardCache();
        }
    }

    // --- board messages from the road (§8.4) -----------------------------------------------------------------------------------------

    private static async Task<Guid> BoardAsync(bool messages = true)
    {
        var created = await (await admin.PostJsonAsync("/api/v1/boards", new { name = V1.Unique("road"), columns = 1, from = "empty" })).ReadAsync<BoardDetail>();
        var layout = created.Layout with { Look = created.Layout.Look with { Messages = messages } };
        using var saved = await admin.PutJsonAsync($"/api/v1/boards/{created.Id}", new
        {
            name = created.Name, description = (string?)null, enabled = true, networks = Array.Empty<object>(), layout, revision = created.Revision,
        });
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        return created.Id;
    }

    [TestMethod]
    public async Task MessagesGoOnlyToTheAllowedBoardsAndOnlyOnesOwnAreWithdrawn()
    {
        var allowed = await BoardAsync();
        var quiet = await BoardAsync(messages: false);
        var other = await BoardAsync();
        var sender = await PersonAsync(false, (Area.Boards, Level.Message));
        var phone = await ConnectedAsync(sender.Id);
        var plain = await ConnectedAsync((await PersonAsync()).Id);

        // Off: nothing offered, and the endpoints refuse.
        Assert.IsNull((await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>()).Messaging);
        using (var off = await WriteAsync(phone, HttpMethod.Post, "/messages",
            new RoadMessageRequest([allowed], BoardMessageKind.Information, "Hello", null, 5)))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, off.StatusCode);
            Assert.AreEqual("messages_off", await CodeOf(off));
        }

        using (var noBoards = await admin.PutJsonAsync("/api/v1/roadboard/config", new
        {
            config = (await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>()).Config with
            {
                BoardMessages = new RoadBoardMessages(true, [], [BoardMessageKind.Information], 30),
            },
            revision = (await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>()).Revision,
        }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, noBoards.StatusCode, "on needs a board");
        }
        await ConfigureAsync(c => c with
        {
            BoardMessages = new RoadBoardMessages(true, [allowed, quiet], [BoardMessageKind.Information, BoardMessageKind.Warning], 30),
        });
        var detail = await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>();
        Assert.IsFalse(detail.Boards.Single(b => b.Id == quiet).Usable, "a board without messages is marked");
        await using (var db = app.NewDb())
        {
            Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == "RoadboardConfigChanged" && l.Detail!.Contains("messages")),
                "the change of the board messages is audited");
        }

        var view = await (await phone.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>();
        Assert.IsNotNull(view.Messaging);
        CollectionAssert.AreEqual(new[] { allowed }, view.Messaging.Boards.Select(b => b.Id).ToArray(), "only boards that show messages");
        Assert.AreEqual(30, view.Messaging.MaxMinutes);
        Assert.IsNull((await (await plain.GetAsync("/pnmt-road/api/view")).ReadAsync<RoadView>()).Messaging, "Boards: Message is needed");
        using (var refused = await WriteAsync(plain, HttpMethod.Post, "/messages", new RoadMessageRequest([allowed], BoardMessageKind.Information, "Hi", null, 5)))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        foreach (var (request, field) in new[]
        {
            (new RoadMessageRequest([other], BoardMessageKind.Information, "Hi", null, 5), "boardIds"),
            (new RoadMessageRequest([quiet], BoardMessageKind.Information, "Hi", null, 5), "boardIds"),
            (new RoadMessageRequest([allowed], BoardMessageKind.Alert, "Hi", null, 5), "kind"),
            (new RoadMessageRequest([allowed], BoardMessageKind.Information, "Hi", null, 31), "minutes"),
            (new RoadMessageRequest([allowed], BoardMessageKind.Information, "", null, 5), "title"),
        })
        {
            using var bad = await WriteAsync(phone, HttpMethod.Post, "/messages", request);
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode, field);
            StringAssert.Contains(await bad.Content.ReadAsStringAsync(), $"\"{field}\"", field);
        }

        BoardMessageItem sent;
        using (var ok = await WriteAsync(phone, HttpMethod.Post, "/messages",
            new RoadMessageRequest([allowed], BoardMessageKind.Warning, "Water in the server room", "Don't go in.", 20)))
        {
            Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode, await ok.Content.ReadAsStringAsync());
            sent = await ok.ReadAsync<BoardMessageItem>();
        }
        Assert.AreEqual((BoardMessageKind.Warning, 1200, BoardMessageSource.Person, sender.DisplayName), (sent.Kind, sent.Seconds, sent.Source, sent.SentByName));
        await using (var db = app.NewDb())
        {
            var row = await db.BoardMessages.SingleAsync(m => m.Id == sent.Id);
            Assert.AreEqual(sender.Id, row.SentById);
            Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == "BoardMessageSent" && l.UserId == sender.Id), "audited as the person's");
        }

        var open = await (await phone.GetAsync("/pnmt-road/api/messages")).ReadAsync<List<BoardMessageItem>>();
        CollectionAssert.AreEqual(new[] { sent.Id }, open.Select(m => m.Id).ToArray());

        // Someone else's message: not one's own to withdraw.
        var foreign = await (await app.ClientWithRights("Boards:Message").PostJsonAsync("/api/v1/boards/messages",
            new { boardIds = new[] { allowed }, kind = "Information", title = "From the office", seconds = 600 })).ReadAsync<BoardMessageItem>();
        using (var notMine = await WriteAsync(phone, HttpMethod.Post, $"/messages/{foreign.Id}/withdraw"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, notMine.StatusCode);
        }
        using (var withdrawn = await WriteAsync(phone, HttpMethod.Post, $"/messages/{sent.Id}/withdraw"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, withdrawn.StatusCode, await withdrawn.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(0, (await (await phone.GetAsync("/pnmt-road/api/messages")).ReadAsync<List<BoardMessageItem>>()).Count);
        await using (var db = app.NewDb())
        {
            Assert.IsNotNull((await db.BoardMessages.SingleAsync(m => m.Id == sent.Id)).WithdrawnAt);
            Assert.IsNull((await db.BoardMessages.SingleAsync(m => m.Id == foreign.Id)).WithdrawnAt);
            await db.BoardMessages.Where(m => m.Id == sent.Id || m.Id == foreign.Id).ExecuteDeleteAsync();
        }
    }

    // --- the plan (§9) -------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task OnlyOnesOwnColumnFromTodayAndOnesOwnNotes()
    {
        var person = await PersonAsync(inPlan: true);
        var phone = await ConnectedAsync(person.Id);
        var plan = await (await phone.GetAsync("/pnmt-road/api/plan")).ReadAsync<RoadPlan>();
        Assert.IsTrue(plan.InPlan);
        Assert.IsTrue(plan.CanEdit);
        Assert.IsTrue(plan.People.First().Me, "one's own column first");
        var type = plan.Types.First();
        var today = AvailabilityPlan.Today;
        var date = today.AddDays(2).ToString("yyyy-MM-dd");

        using (var set = await WriteAsync(phone, HttpMethod.Put, "/plan/cells", new { cells = new[] { new { date, typeId = type.Id } } }))
        {
            Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync());
        }
        await using (var db = app.NewDb())
        {
            Assert.IsTrue(await db.AvailabilityEntries.AnyAsync(e => e.UserId == person.Id && e.Date == today.AddDays(2) && e.TypeId == type.Id));
        }
        // The near past (§9.3): 14 days back by default; before that, the admin UI's, with Availability: Edit.
        Assert.AreEqual(today.AddDays(-14), plan.EditFrom);
        using (var nearPast = await WriteAsync(phone, HttpMethod.Put, "/plan/cells",
            new { cells = new[] { new { date = today.AddDays(-1).ToString("yyyy-MM-dd"), typeId = type.Id } } }))
        {
            Assert.AreEqual(HttpStatusCode.OK, nearPast.StatusCode, await nearPast.Content.ReadAsStringAsync());
        }
        using (var past = await WriteAsync(phone, HttpMethod.Put, "/plan/cells",
            new { cells = new[] { new { date = today.AddDays(-15).ToString("yyyy-MM-dd"), typeId = type.Id } } }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, past.StatusCode, "before the near past: the admin UI's, with Availability: Edit");
        }

        AvailabilityNoteItem mine;
        using (var add = await WriteAsync(phone, HttpMethod.Post, "/plan/notes", new { date, text = "Train delayed" }))
        {
            Assert.AreEqual(HttpStatusCode.OK, add.StatusCode, await add.Content.ReadAsStringAsync());
            mine = await add.ReadAsync<AvailabilityNoteItem>();
        }
        using (var change = await WriteAsync(phone, HttpMethod.Put, $"/plan/notes/{mine.Id}", new { text = "Train delayed by 20 min" }))
        {
            Assert.AreEqual(HttpStatusCode.OK, change.StatusCode);
        }
        // Another's note, even an admin's: neither changed nor deleted from a phone.
        var other = await PersonAsync(inPlan: true);
        var otherPhone = await ConnectedAsync(other.Id);
        using (var theirs = await WriteAsync(otherPhone, HttpMethod.Delete, $"/plan/notes/{mine.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, theirs.StatusCode);
        }
        using (var edit = await WriteAsync(otherPhone, HttpMethod.Put, $"/plan/notes/{mine.Id}", new { text = "x" }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, edit.StatusCode);
        }
        using (var delete = await WriteAsync(phone, HttpMethod.Delete, $"/plan/notes/{mine.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.NoContent, delete.StatusCode);
        }
        await using (var db = app.NewDb())
        {
            var entry = await db.AuditLog.AsNoTracking().Where(a => a.EventType == AuditEvents.AvailabilityChanged && a.UserId == person.Id)
                .OrderByDescending(a => a.CreatedAt).FirstAsync();
            StringAssert.StartsWith(entry.ActorRef, "road:", "the audit names the device");
        }

        // Editing off: read-only; the page off: gone.
        await ConfigureAsync(c => c with { Plan = c.Plan with { Edit = false } });
        using (var readOnly = await WriteAsync(phone, HttpMethod.Put, "/plan/cells", new { cells = new[] { new { date, typeId = (Guid?)null } } }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, readOnly.StatusCode);
            Assert.AreEqual("plan_read_only", await CodeOf(readOnly));
        }
        await ConfigureAsync(c => c with { Plan = c.Plan with { Enabled = false } });
        using (var off = await phone.GetAsync("/pnmt-road/api/plan"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, off.StatusCode);
        }
    }

    [TestMethod]
    public async Task TeamShowsEveryonesColumnOnlyWhenSwitchedOn()
    {
        var person = await PersonAsync(inPlan: true);
        var other = await PersonAsync(inPlan: true);
        var phone = await ConnectedAsync(person.Id);
        var otherPhone = await ConnectedAsync(other.Id);
        var plan = await (await phone.GetAsync("/pnmt-road/api/plan")).ReadAsync<RoadPlan>();
        var type = plan.Types.First();
        var day = AvailabilityPlan.Today.AddDays(3);
        var date = day.ToString("yyyy-MM-dd");
        foreach (var p in new[] { phone, otherPhone })
        {
            using var set = await WriteAsync(p, HttpMethod.Put, "/plan/cells", new { cells = new[] { new { date, typeId = type.Id } } });
            Assert.AreEqual(HttpStatusCode.OK, set.StatusCode, await set.Content.ReadAsStringAsync());
        }

        // On (the default): everyone's cells, one's own column first; the counts as the admin's plan has them, one per column.
        plan = await (await phone.GetAsync("/pnmt-road/api/plan")).ReadAsync<RoadPlan>();
        Assert.IsTrue(plan.Team);
        Assert.IsTrue(plan.People.First().Me, "one's own column first");
        var on = plan.Days.Single(d => d.Date == day);
        Assert.IsTrue(on.Cells.Any(c => c.UserId == other.Id), "the others' days");
        Assert.IsTrue(plan.Days.All(d => d.Counts.Count == plan.Columns.Count));

        // Off: one's own cells only; the people stay, the responsible and the notes name them anyway.
        await ConfigureAsync(c => c with { Plan = c.Plan with { Team = false } });
        plan = await (await phone.GetAsync("/pnmt-road/api/plan")).ReadAsync<RoadPlan>();
        Assert.IsFalse(plan.Team);
        Assert.IsTrue(plan.People.Any(p => p.Id == other.Id));
        Assert.IsTrue(plan.Days.All(d => d.Cells.All(c => c.UserId == person.Id)), "only one's own cells");
        Assert.IsTrue(plan.Days.Single(d => d.Date == day).Cells.Any(c => c.UserId == person.Id));

        // A document stored before the switch existed shows everyone, as 1.40.0 did.
        var stored = RoadboardConfig.Write(RoadboardConfig.Default()).Replace(",\"team\":true", "", StringComparison.Ordinal);
        Assert.IsFalse(stored.Contains("\"team\"", StringComparison.Ordinal));
        Assert.IsTrue(RoadboardConfig.Read(stored).Plan.Team);
    }

    // --- the configuration and hosting (§6, §4.2) ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheConfigurationIsValidatedAndConflictsAreFound()
    {
        var detail = await (await admin.GetAsync("/api/v1/roadboard/config")).ReadAsync<RoadConfigDetail>();
        using (var bad = await admin.PutJsonAsync("/api/v1/roadboard/config",
            new { config = detail.Config with { OfflineDays = 500 }, revision = detail.Revision }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        using (var stale = await admin.PutJsonAsync("/api/v1/roadboard/config", new { config = detail.Config, revision = detail.Revision - 1 }))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        }
        Assert.AreEqual(9, detail.Config.Elements.Count, "every type once, no texts");
        // An older document without a type: appended, switched off.
        var read = RoadboardConfig.Read(JsonSerializer.Serialize(detail.Config with { Elements = [.. detail.Config.Elements.Where(e => e.Type != RoadElementType.Uplink)] },
            RoadboardConfig.Json));
        Assert.IsFalse(read.Elements.Single(e => e.Type == RoadElementType.Uplink).Enabled);
    }

    [TestMethod]
    public async Task TheAppIsServedUnderItsOwnPathWithItsHeaders()
    {
        var client = Phone();
        using (var bare = await client.GetAsync("/pnmt-road"))
        {
            Assert.AreEqual(HttpStatusCode.MovedPermanently, bare.StatusCode);
        }
        // A first visit (§11.5): nothing but a 404; a link, the installed app's start URL and a device get the page.
        using (var first = await client.GetAsync("/pnmt-road/"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, first.StatusCode);
            Assert.AreEqual(0, (await first.Content.ReadAsByteArrayAsync()).Length, "a bare 404, as an unknown path");
        }
        using (var deep = await client.GetAsync("/pnmt-road/plan"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, deep.StatusCode);
        }
        using (var link = await client.GetAsync($"/pnmt-road/{RoadTokens.New(RoadTokens.LinkPrefix)}"))
        {
            Assert.AreEqual(HttpStatusCode.OK, link.StatusCode, "the link's page, whatever the code: reading it changes nothing");
        }
        var device = await ConnectedAsync((await PersonAsync()).Id);
        using (var connected = await device.GetAsync("/pnmt-road/plan"))
        {
            Assert.AreEqual(HttpStatusCode.OK, connected.StatusCode);
        }
        using (var shell = await client.GetAsync("/pnmt-road/plan?app=1"))
        {
            Assert.AreEqual(HttpStatusCode.OK, shell.StatusCode);
            var csp = shell.Headers.GetValues("Content-Security-Policy").Single();
            StringAssert.Contains(csp, "worker-src 'self'");
            StringAssert.Contains(csp, "manifest-src 'self'");
            Assert.AreEqual("noindex, nofollow", shell.Headers.GetValues("X-Robots-Tag").Single());
        }
        using (var sw = await client.GetAsync("/pnmt-road/sw.js"))
        {
            Assert.AreEqual(HttpStatusCode.OK, sw.StatusCode);
            Assert.AreEqual("no-cache", sw.Headers.CacheControl?.ToString());
        }
        using (var manifest = await client.GetAsync("/pnmt-road/manifest.webmanifest"))
        {
            Assert.AreEqual("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        }
        using (var unknown = await client.GetAsync("/pnmt-road/api/nothing"))
        {
            Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.AreEqual("application/problem+json", unknown.Content.Headers.ContentType?.MediaType);
        }
        using (var escape = await client.GetAsync("/pnmt-road/..%2Fapi%2Fv1%2Fdashboard"))
        {
            StringAssert.DoesNotMatch(await escape.Content.ReadAsStringAsync(), new System.Text.RegularExpressions.Regex("\"summary\""),
                "no admin endpoint answers under /pnmt-road");
        }
    }
}
