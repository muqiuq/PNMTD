using System.Net;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Tests.Api.V1;

/// <summary>
/// Acknowledging a sensor (docs/fix-run1-plan.md §4, §13 step 2): Monitoring: Acknowledge may acknowledge but not change the
/// settings, Edit includes it; the confirmation; nothing to acknowledge; the code's range; the name in the message; VALUECHECK keeping
/// the code; a heartbeat's timer restarting.
/// </summary>
[TestClass]
public sealed class AcknowledgeTests
{
    private static TestApp app = null!;
    private static HttpClient editor = null!;
    private static HostDetail host = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp();
        editor = app.Client(Roles.User);
        host = await V1.CreateHostAsync(editor);
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await editor.DeleteAsync($"/api/v1/hosts/{host.Id}");
        app.Dispose();
    }

    private static async Task<SensorDetail> AcknowledgeableAsync(SensorType type = SensorType.SIMPLE, string? parameters = null, int interval = 0,
        object? settings = null)
    {
        var sensor = await V1.CreateSensorAsync(editor, host.Id, type, parameters: parameters, interval: interval);
        using var response = await editor.PutJsonAsync($"/api/v1/sensors/{sensor.Id}", settings ?? new
        {
            hostId = host.Id, type, name = sensor.Name, parameters, interval, gracePeriod = 0, enabled = true, acknowledgeable = true,
        });
        return await response.ReadAsync<SensorDetail>();
    }

    private static void Failing(Guid sensorId, int code = 500) =>
        V1.AddEvents(app, sensorId, (Clock.UtcNow.AddMinutes(-10), 200, "fine"), (Clock.UtcNow.AddMinutes(-5), code, "broken"));

    private static Task<HttpResponseMessage> AcknowledgeAsync(HttpClient client, Guid id, string? note = null, bool confirmed = true) =>
        client.PostJsonAsync($"/api/v1/sensors/{id}/acknowledge", new { note, confirmed });

    [TestMethod]
    public async Task AnAcknowledgementWritesItsCodeWithTheNameAndTheNote()
    {
        var sensor = await AcknowledgeableAsync();
        Assert.IsTrue(sensor.Acknowledgeable);
        Assert.AreEqual((PNMTStatusCodes.ACKNOWLEDGED, "Acknowledged"), (sensor.AcknowledgeCode, sensor.AcknowledgeMessage));
        Failing(sensor.Id, 954);
        var name = $"ack-{Guid.NewGuid():N}"[..20];
        var person = app.ClientWithRights("Monitoring:Acknowledge");
        person.DefaultRequestHeaders.Remove(TestSignIn.NameHeader);
        person.DefaultRequestHeaders.Add(TestSignIn.NameHeader, name);

        using var response = await AcknowledgeAsync(person, sensor.Id, "  disk replaced  ");
        var detail = await response.ReadAsync<SensorDetail>();

        Assert.AreEqual(SensorState.Ok, detail.State);
        Assert.AreEqual(PNMTStatusCodes.ACKNOWLEDGED, detail.LastCode);
        Assert.AreEqual($"Acknowledged by {name}: disk replaced", detail.LastMessage);
        Assert.IsNull(detail.Integration, "the person's view, without the tokens");
        using var db = app.NewDb();
        var last = await db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).FirstAsync();
        Assert.AreEqual($"acknowledge:{name}", last.Source);
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.SensorAcknowledged && a.TargetId == sensor.Id.ToString()
            && a.Username == name && a.Outcome == AuditOutcome.Succeeded && a.Subjects.Contains(host.Id)));
    }

    [TestMethod]
    public async Task AcknowledgeMayAcknowledgeButNotChangeTheSensorAndEditIncludesIt()
    {
        var sensor = await AcknowledgeableAsync();
        Failing(sensor.Id);

        using (var details = await AcknowledgeAsync(app.ClientWithRights("Monitoring:Details"), sensor.Id))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, details.StatusCode, "Details doesn't acknowledge");
        }
        var person = app.ClientWithRights("Monitoring:Acknowledge");
        using (var change = await person.PutJsonAsync($"/api/v1/sensors/{sensor.Id}",
            new { hostId = host.Id, type = SensorType.SIMPLE, name = sensor.Name, enabled = true, acknowledgeable = false }))
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, change.StatusCode, "the settings stay with Edit");
        }
        using (var ok = await AcknowledgeAsync(person, sensor.Id))
        {
            Assert.AreEqual(HttpStatusCode.OK, ok.StatusCode, await ok.Content.ReadAsStringAsync());
        }

        var other = await AcknowledgeableAsync();
        Failing(other.Id);
        using var byEditor = await AcknowledgeAsync(editor, other.Id);
        Assert.AreEqual(HttpStatusCode.OK, byEditor.StatusCode, "Edit includes Acknowledge");
    }

    [TestMethod]
    public async Task ItNeedsTheConfirmationAndSomethingToAcknowledge()
    {
        var sensor = await AcknowledgeableAsync();
        using (var none = await AcknowledgeAsync(editor, sensor.Id))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, none.StatusCode, "no event yet");
            Assert.AreEqual("nothing_to_acknowledge", await V1.CodeOf(none));
        }
        V1.AddEvents(app, sensor.Id, (Clock.UtcNow.AddMinutes(-1), 200, "fine"));
        using (var ok = await AcknowledgeAsync(editor, sensor.Id))
        {
            Assert.AreEqual(HttpStatusCode.Conflict, ok.StatusCode);
            Assert.AreEqual("nothing_to_acknowledge", await V1.CodeOf(ok));
        }
        Failing(sensor.Id);
        using (var unconfirmed = await AcknowledgeAsync(editor, sensor.Id, confirmed: false))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
            Assert.AreEqual("confirmation_required", await V1.CodeOf(unconfirmed));
        }
        using (var longNote = await AcknowledgeAsync(editor, sensor.Id, new string('x', 501)))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, longNote.StatusCode);
            Assert.IsTrue((await V1.ErrorsOf(longNote)).TryGetProperty("note", out _));
        }

        var plain = await V1.CreateSensorAsync(editor, host.Id);
        Failing(plain.Id);
        using var notAcknowledgeable = await AcknowledgeAsync(editor, plain.Id);
        Assert.AreEqual(HttpStatusCode.Conflict, notAcknowledgeable.StatusCode);
        Assert.AreEqual("not_acknowledgeable", await V1.CodeOf(notAcknowledgeable));
        using var missing = await AcknowledgeAsync(editor, Guid.NewGuid());
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(400)]
    [DataRow(954)]
    public async Task TheCodeMustBeASuccess(int code)
    {
        var sensor = await V1.CreateSensorAsync(editor, host.Id);
        using var response = await editor.PutJsonAsync($"/api/v1/sensors/{sensor.Id}",
            new { hostId = host.Id, type = SensorType.SIMPLE, name = sensor.Name, enabled = true, acknowledgeable = true, acknowledgeCode = code });

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.IsTrue((await V1.ErrorsOf(response)).TryGetProperty("acknowledgeCode", out _), await response.Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task TheSettingsKeepWhenLeftOutAndOnlyFourTypesCanHaveThem()
    {
        var sensor = await AcknowledgeableAsync(settings: null);
        using (var set = await editor.PutJsonAsync($"/api/v1/sensors/{sensor.Id}", new
        {
            hostId = host.Id, type = SensorType.SIMPLE, name = sensor.Name, enabled = true, acknowledgeCode = 0, acknowledgeMessage = " Seen ",
        }))
        {
            var detail = await set.ReadAsync<SensorDetail>();
            Assert.AreEqual((true, 0, "Seen"), (detail.Acknowledgeable, detail.AcknowledgeCode, detail.AcknowledgeMessage), "left out: unchanged");
        }
        using (var blank = await editor.PutJsonAsync($"/api/v1/sensors/{sensor.Id}",
            new { hostId = host.Id, type = SensorType.SIMPLE, name = sensor.Name, enabled = true, acknowledgeMessage = "  " }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, blank.StatusCode);
        }
        using var ping = await editor.PutJsonAsync($"/api/v1/sensors/{sensor.Id}",
            new { hostId = host.Id, type = SensorType.PING, name = sensor.Name, parameters = "192.0.2.1", interval = 60, enabled = true, acknowledgeable = true });
        Assert.IsFalse((await ping.ReadAsync<SensorDetail>()).Acknowledgeable, "a PING is never acknowledgeable");
    }

    /// <summary>The event writer, not the sensor API: VALUECHECK's expression doesn't turn the acknowledgement into 475.</summary>
    [TestMethod]
    public async Task AValueCheckKeepsTheAcknowledgementsCode()
    {
        var sensor = await AcknowledgeableAsync(SensorType.VALUECHECK, "^all good$", settings: new
        {
            hostId = host.Id, type = SensorType.VALUECHECK, name = V1.Unique("valuecheck"), parameters = "^all good$", enabled = true,
            acknowledgeable = true, acknowledgeCode = 210, acknowledgeMessage = "Checked",
        });
        Failing(sensor.Id, PNMTStatusCodes.VALUECHECK_FAILED);

        using var response = await AcknowledgeAsync(editor, sensor.Id);
        var detail = await response.ReadAsync<SensorDetail>();

        Assert.AreEqual(210, detail.LastCode);
        Assert.AreEqual($"Checked by {TestUsers.NameOf(Roles.User)}", detail.LastMessage);
        Assert.AreEqual(SensorState.Ok, detail.State);
    }

    /// <summary>
    /// A heartbeat's acknowledgement is an event now, which restarts its timer (HeartbeatCheckTask reads the last event's time): it fails
    /// again after interval plus grace period without a report.
    /// </summary>
    [TestMethod]
    public async Task AHeartbeatsTimerStartsAgain()
    {
        var sensor = await AcknowledgeableAsync(SensorType.HEARTBEAT, interval: 60, settings: new
        {
            hostId = host.Id, type = SensorType.HEARTBEAT, name = V1.Unique("heartbeat"), interval = 60, gracePeriod = 30, enabled = true,
            acknowledgeable = true,
        });
        V1.AddEvents(app, sensor.Id, (Clock.UtcNow.AddMinutes(-10), 200, "beat"), (Clock.UtcNow.AddMinutes(-8), PNMTStatusCodes.HEARTBEAT_MISSING, "Heartbeat missing"));
        var before = Clock.UtcNow;

        using var response = await AcknowledgeAsync(editor, sensor.Id);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());

        using var db = app.NewDb();
        var last = await db.Events.Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).FirstAsync();
        Assert.AreEqual(PNMTStatusCodes.ACKNOWLEDGED, last.Code);
        Assert.IsTrue(last.Created >= before.AddSeconds(-1), "written now: the heartbeat's interval and grace run from here");
        Assert.IsTrue(last.Created + TimeSpan.FromSeconds(90) > Clock.UtcNow, "not missing yet");
    }

    /// <summary>docs/fix-run1-plan.md §4.2: the levels are stored by value, so a group keeps its level when Acknowledge is added.</summary>
    [TestMethod]
    public void TheLevelsKeepTheirValuesAndEditIncludesAcknowledge()
    {
        Assert.AreEqual((1, 2, 8, 12), ((int)Level.View, (int)Level.Edit, (int)Level.Details, (int)Level.Acknowledge));
        CollectionAssert.AreEqual(new[] { Level.View, Level.Details, Level.Acknowledge, Level.Edit },
            RightsCatalog.Of(Area.Monitoring).Levels.Select(l => l.Level).ToArray());
        var edit = new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.Edit });
        var acknowledge = new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.Acknowledge });
        var details = new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.Details });
        Assert.IsTrue(edit.Has(Area.Monitoring, Level.Acknowledge));
        Assert.IsTrue(acknowledge.Has(Area.Monitoring, Level.Details));
        Assert.IsFalse(acknowledge.Has(Area.Monitoring, Level.Edit));
        Assert.IsFalse(details.Has(Area.Monitoring, Level.Acknowledge));
        Assert.IsTrue(RightsCatalog.TryParse("Monitoring:Acknowledge", out _, out _));
        Assert.IsFalse(RightsCatalog.TryParse("Servers:Acknowledge", out _, out _), "Monitoring's level only");
    }

    /// <summary>
    /// What a level allows is shown on a group's page and on Your access (docs/fix-run1-plan.md §16.1): words for people, without
    /// the plan's reference, which Acknowledge's text carried into the web UI.
    /// </summary>
    [TestMethod]
    public void TheLevelsTextsAreForPeople()
    {
        Assert.AreEqual("Details, plus acknowledging sensors and their alarms: it ends their open problem and changes nothing about the sensor.",
            RightsCatalog.Of(Area.Monitoring).Levels.Single(l => l.Level == Level.Acknowledge).Allows);
        var withReferences = RightsCatalog.Areas.SelectMany(a => a.Levels.Select(l => (a.Area, l.Level, l.Allows)))
            .Where(l => l.Allows.Contains("docs/") || l.Allows.Contains(".md") || l.Allows.Contains('§'))
            .Select(l => $"{l.Area}:{l.Level}").ToList();
        CollectionAssert.AreEqual(Array.Empty<string>(), withReferences, "levels whose text names a document");
    }

    [TestMethod]
    public void TheActorNamesThePerson()
    {
        var person = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, TestUsers.User.ToString()), new Claim(ClaimTypes.Name, "amuster"), new Claim(SessionClaims.DisplayName, "Anna Muster")],
            "Test"));
        var actor = Actor.Of(person);
        Assert.AreEqual((TestUsers.User, "amuster", "Anna Muster"), (actor.Id!.Value, actor.Username, actor.DisplayName));
        Assert.AreEqual("Anna Muster (amuster)", actor.Label);
        Assert.AreEqual("Anna Muster", actor.Name);
        Assert.AreEqual(Actor.Nobody, Actor.Of(new ClaimsPrincipal(new ClaimsIdentity())), "signed out: nobody");
    }
}
