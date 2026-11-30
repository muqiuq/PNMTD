using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Lib.Udp;
using PNMTD.Models.Enums;
using PNMTD.Tasks;

namespace PNMTD.Tests.Udp;

/// <summary>
/// EVENT packets as the node's own events (docs/udp-direct-events-plan.md): real datagrams to the listener, the processor and
/// PostgreSQL behind it, the API in front. Times are moved in the database, not by a clock, except for the download test.
/// </summary>
[TestClass]
public sealed class UdpDirectEventsTests
{
    private static UdpTestHarness udp = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => udp = new UdpTestHarness();

    [ClassCleanup]
    public static void Stop() => udp.Dispose();

    private const SecuritySuite Hmac = SecuritySuite.HmacSha256_32;

    private static Task<(SensorDetail Sensor, UdpDevice Device)> DirectNodeAsync(bool bootAndData = false, SecuritySuite[]? suites = null) =>
        udp.CreateNodeAsync(suites: suites, eventMode: UdpEventMode.Direct, bootAndDataEvents: bootAndData);

    private static async Task SendAsync(UdpDevice device, PacketType type, byte[] payload, SecuritySuite suite = Hmac) =>
        Assert.IsNotNull(await udp.ExchangeAsync(device, device.Build(type, suite, payload, ack: true)), $"{type} gets its ACK");

    private static Task EventAsync(UdpDevice device, ushort code, string message, byte channel = 0, SecuritySuite suite = Hmac) =>
        SendAsync(device, PacketType.Event, Payloads.Event(new EventPayload(channel, code, message)), suite);

    private static Task HeartbeatAsync(UdpDevice device) => SendAsync(device, PacketType.Heartbeat, []);

    private static async Task<SensorDetail> DetailAsync(Guid id) => await udp.Admin.GetAsync($"/api/v1/sensors/{id}").Result.ReadAsync<SensorDetail>();

    /// <summary>Everything the node wrote, and its last packet, an hour back: as if it had been silent since.</summary>
    private static async Task AgeAsync(Guid sensorId, bool lastSeenToo)
    {
        await using var db = udp.App.NewDb();
        await db.Events.Where(e => e.SensorId == sensorId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Created, e => e.Created.AddHours(-1)));
        if (lastSeenToo)
        {
            await db.UdpNodes.Where(n => n.SensorId == sensorId).ExecuteUpdateAsync(s => s.SetProperty(n => n.LastSeenAt, n => n.LastSeenAt!.Value.AddHours(-1)));
        }
    }

    private static int Check(Guid sensorId)
    {
        using var db = udp.App.NewDb();
        return HeartbeatCheckTask.CreateMissingEvents(db, [sensorId]);
    }

    // --- Alive: as before ---------------------------------------------------------------------

    [TestMethod]
    public async Task InAliveModeAnEventOnlyShowsTheNodeAlive()
    {
        var (sensor, device) = await udp.CreateNodeAsync();
        Assert.AreEqual(UdpEventMode.Alive, sensor.Udp!.EventMode, "Alive is the default");
        await EventAsync(device, 503, "Pump: overcurrent");

        var only = (await udp.EventsAsync(sensor.Id)).Single();
        Assert.AreEqual(PNMTStatusCodes.UDP_ALIVE, only.Code);
        Assert.AreEqual("Alive", only.Message);
        var detail = await DetailAsync(sensor.Id);
        Assert.IsNull(detail.Udp!.Reported);
        Assert.IsTrue(detail.Udp.Warnings.Any(w => w.Contains("only show the node alive")), "says how to make them count");
        Assert.AreEqual(1, await udp.WithDbAsync(db => db.UdpLastPackets.CountAsync(p => p.SensorId == sensor.Id && p.Type == PacketType.Event)));
    }

    // --- Direct: the reported state ---------------------------------------------------------

    [TestMethod]
    public async Task AnEventSetsTheNodesCodeAndMessage()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Pump: overcurrent");

        var only = (await udp.EventsAsync(sensor.Id)).Single();
        Assert.AreEqual(503, only.Code);
        Assert.AreEqual("Pump: overcurrent", only.Message);
        StringAssert.StartsWith(only.Source, "udp:127.0.0.1:");
        var detail = await DetailAsync(sensor.Id);
        Assert.AreEqual(SensorState.Failing, detail.State);
        Assert.AreEqual(503, detail.Udp!.Reported?.Code);
        Assert.AreEqual("Pump: overcurrent", detail.Udp.Reported?.Message);
        Assert.AreEqual(DateTimeKind.Utc, detail.Udp.Reported!.At.Kind);

        await EventAsync(device, 950, "Battery low");
        Assert.AreEqual(SensorState.Warning, (await DetailAsync(sensor.Id)).State, "900 to 999 is a warning");
        await EventAsync(device, 200, "Pump running");
        Assert.AreEqual(SensorState.Ok, (await DetailAsync(sensor.Id)).State);
        Assert.AreEqual(3, (await udp.EventsAsync(sensor.Id)).Count);
    }

    [TestMethod]
    public async Task BeforeAReportItWritesAsInAliveMode()
    {
        var (sensor, device) = await DirectNodeAsync();
        await HeartbeatAsync(device);
        await SendAsync(device, PacketType.Data, "21.5C"u8.ToArray());
        await SendAsync(device, PacketType.Boot, Payloads.Boot(new BootPayload(1, "1.0.0")));
        CollectionAssert.AreEqual(new[] { PNMTStatusCodes.UDP_ALIVE, PNMTStatusCodes.UDP_DATA, PNMTStatusCodes.UDP_BOOT },
            (await udp.EventsAsync(sensor.Id)).Select(e => e.Code).ToArray());
    }

    [TestMethod]
    public async Task OtherUplinksKeepItAliveWithoutOverwritingTheReport()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Pump: overcurrent");
        var seen = (await DetailAsync(sensor.Id)).Udp!.LastSeenAt;
        await Task.Delay(20);
        for (var i = 0; i < 3; i++)
        {
            await HeartbeatAsync(device);
        }
        await SendAsync(device, PacketType.Data, "2.4A"u8.ToArray());
        await SendAsync(device, PacketType.Boot, Payloads.Boot(new BootPayload(2, "1.4.3")));

        var events = await udp.EventsAsync(sensor.Id);
        Assert.AreEqual(1, events.Count, "one report, one event: nothing for logic or notifications to see twice");
        Assert.AreEqual(503, events[0].Code);
        var detail = await DetailAsync(sensor.Id);
        Assert.AreEqual(SensorState.Failing, detail.State);
        Assert.IsTrue(detail.Udp!.LastSeenAt > seen, "the packets still count as signs of life");
        Assert.AreEqual("1.4.3", detail.Udp.FirmwareVersion, "the restart is recorded on the node");
        Assert.AreEqual("watchdog", detail.Udp.LastBootReason);
        Assert.AreEqual(4, await udp.WithDbAsync(db => db.UdpLastPackets.CountAsync(p => p.SensorId == sensor.Id)), "EVENT, HEARTBEAT, DATA, BOOT");
    }

    [TestMethod]
    public async Task WithTheOptionBootAndDataAreEventsWhileTheReportIsASuccess()
    {
        var (sensor, device) = await DirectNodeAsync(bootAndData: true);
        Assert.IsTrue(sensor.Udp!.BootAndDataEvents);
        await EventAsync(device, 200, "Pump running");
        await SendAsync(device, PacketType.Data, "2.4A"u8.ToArray());
        await HeartbeatAsync(device);
        await SendAsync(device, PacketType.Boot, Payloads.Boot(new BootPayload(1, "1.0.0")));
        CollectionAssert.AreEqual(new[] { 200, PNMTStatusCodes.UDP_DATA, PNMTStatusCodes.UDP_BOOT },
            (await udp.EventsAsync(sensor.Id)).Select(e => e.Code).ToArray(), "the heartbeat writes nothing after the node's own DATA");

        await EventAsync(device, 503, "Pump: overcurrent");
        await SendAsync(device, PacketType.Data, "9.9A"u8.ToArray());
        await SendAsync(device, PacketType.Boot, Payloads.Boot(new BootPayload(2, "1.0.0")));
        var events = await udp.EventsAsync(sensor.Id);
        Assert.AreEqual(503, events[^1].Code, "while a failure is reported, they can't hide it");
        Assert.AreEqual(4, events.Count);
    }

    // --- the 460 check and events in between ------------------------------------------------

    [TestMethod]
    public async Task ItsLastPacketKeepsItFromMissingAndTheReportComesBackAfterA460()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Pump: overcurrent");
        await HeartbeatAsync(device);

        await AgeAsync(sensor.Id, lastSeenToo: false);
        Assert.AreEqual(0, Check(sensor.Id), "the newest event is an hour old, but the last packet isn't");

        await AgeAsync(sensor.Id, lastSeenToo: true);
        Assert.AreEqual(1, Check(sensor.Id), "silent for an hour");
        Assert.AreEqual(PNMTStatusCodes.HEARTBEAT_MISSING, (await udp.EventsAsync(sensor.Id))[^1].Code);

        await HeartbeatAsync(device);
        var events = await udp.EventsAsync(sensor.Id);
        CollectionAssert.AreEqual(new[] { 503, PNMTStatusCodes.HEARTBEAT_MISSING, 503 }, events.Select(e => e.Code).ToArray());
        Assert.AreEqual("Pump: overcurrent", events[^1].Message, "the device's own reason again");
        await HeartbeatAsync(device);
        Assert.AreEqual(3, (await udp.EventsAsync(sensor.Id)).Count, "once");
    }

    [TestMethod]
    public async Task AnAliveNodeGetsItsMissingAsBefore()
    {
        var (sensor, device) = await udp.CreateNodeAsync();
        await HeartbeatAsync(device);
        await AgeAsync(sensor.Id, lastSeenToo: true);
        Assert.AreEqual(1, Check(sensor.Id));
        Assert.AreEqual(0, Check(sensor.Id), "a 460 stays one");
    }

    [TestMethod]
    public async Task AnHttpEventHoldsUntilTheNextPacket()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Pump: overcurrent");
        await AgeAsync(sensor.Id, lastSeenToo: false);
        using var anonymous = udp.App.Client();
        var http = await anonymous.GetAsync($"/event/{sensor.Integration!.WriteToken}/200/fine");
        Assert.AreEqual(HttpStatusCode.OK, http.StatusCode);
        Assert.AreEqual(200, (await udp.EventsAsync(sensor.Id))[^1].Code);

        await HeartbeatAsync(device);
        var events = await udp.EventsAsync(sensor.Id);
        CollectionAssert.AreEqual(new[] { 503, 200, 503 }, events.Select(e => e.Code).ToArray(), "the device is the source of the state");
        Assert.AreEqual(503, (await DetailAsync(sensor.Id)).Udp!.Reported!.Code, "an HTTP event doesn't become the reported state");
    }

    // --- code, message, repeats -------------------------------------------------------------

    [TestMethod]
    public void TheMessageLosesControlCharactersAndEmptyIsNull()
    {
        Assert.AreEqual("Pump  fault", Payloads.EventMessage("\0 Pump\t fault \u007F\n"));
        Assert.IsNull(Payloads.EventMessage(" \r\n\0"));
        Assert.IsNull(Payloads.EventMessage(""));
        Assert.AreEqual("Grüße ✓", Payloads.EventMessage("Grüße ✓"));
    }

    [TestMethod]
    public async Task CodesAndMessagesAreStoredAsTheyCome()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 0, "");
        await SendAsync(device, PacketType.Event, [0x00, 0xFF, 0xFF, 0x41, 0x00, 0xFF, 0x42]);
        await EventAsync(device, 999, "\0 Pump\tfault ");
        var events = await udp.EventsAsync(sensor.Id);
        Assert.AreEqual(0, events[0].Code);
        Assert.IsNull(events[0].Message, "no message, as /event/<token>/<code>");
        Assert.AreEqual(65535, events[1].Code);
        Assert.AreEqual("A �B", events[1].Message, "NUL as a space, invalid UTF-8 as U+FFFD");
        Assert.AreEqual(999, events[2].Code);
        Assert.AreEqual("Pump fault", events[2].Message);
        Assert.AreEqual(SensorState.Warning, (await DetailAsync(sensor.Id)).State);
    }

    [TestMethod]
    public async Task RepeatsFoldAndARetransmissionIsProcessedOnce()
    {
        var (sensor, device) = await DirectNodeAsync();
        for (var i = 0; i < 3; i++)
        {
            await EventAsync(device, 200, "Pump running");
        }
        Assert.AreEqual(2, (await udp.EventsAsync(sensor.Id)).Count, "as an HTTP sensor that reports every minute");

        var uplink = device.Build(PacketType.Event, Hmac, Payloads.Event(new EventPayload(0, 503, "Pump: overcurrent")), ack: true);
        var first = await udp.SendAsync(uplink.Datagram);
        var again = await udp.SendAsync(uplink.Datagram);
        CollectionAssert.AreEqual(first, again, "the same answer");
        Assert.AreEqual(3, (await udp.EventsAsync(sensor.Id)).Count);
    }

    [TestMethod]
    public async Task OnlyChannelZeroIsTheNodesEvent()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Door open", channel: 3);
        Assert.AreEqual(PNMTStatusCodes.UDP_ALIVE, (await udp.EventsAsync(sensor.Id)).Single().Code, "counts as alive");
        Assert.IsNull((await DetailAsync(sensor.Id)).Udp!.Reported);
        Assert.IsTrue((await DetailAsync(sensor.Id)).Udp!.Warnings.Any(w => w.Contains("channel 3")));

        await EventAsync(device, 200, "Pump running");
        await EventAsync(device, 503, "Door open", channel: 3);
        Assert.AreEqual(200, (await udp.EventsAsync(sensor.Id))[^1].Code, "after a report, like a heartbeat: nothing");
    }

    // --- settings -----------------------------------------------------------------------------

    [TestMethod]
    public async Task ClearingTheReportedStateIsAuditedAndTheNextPacketIsAlive()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 503, "Pump: overcurrent");

        using var viewer = udp.App.Client(global::PNMTD.Tests.Roles.Viewer);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.PostAsync($"/api/v1/sensors/{sensor.Id}/udp/clear-reported", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await udp.Admin.PostAsync($"/api/v1/sensors/{sensor.Id}/udp/clear-reported", null)).StatusCode);

        var detail = await DetailAsync(sensor.Id);
        Assert.IsNull(detail.Udp!.Reported);
        Assert.AreEqual(SensorState.Failing, detail.State, "no event of its own: PNMT doesn't claim the device is fine");
        var audit = await udp.WithDbAsync(db => db.AuditLog.Where(a => a.EventType == global::PNMTD.Audit.AuditEvents.UdpReportedStateCleared)
            .OrderByDescending(a => a.CreatedAt).FirstAsync());
        StringAssert.Contains(audit.Detail, "was 503 Pump: overcurrent");

        await HeartbeatAsync(device);
        Assert.AreEqual(PNMTStatusCodes.UDP_ALIVE, (await udp.EventsAsync(sensor.Id))[^1].Code);
    }

    [TestMethod]
    public async Task ASettingsSaveWithoutTheModeKeepsItAndAliveForgetsTheReport()
    {
        var (sensor, device) = await DirectNodeAsync(bootAndData: true);
        await EventAsync(device, 503, "Pump: overcurrent");
        object Request(object udpSettings) => new
        {
            hostId = udp.HostId, type = SensorType.UDP_NODE, name = sensor.Name, enabled = true, interval = 600, gracePeriod = 300,
            udp = udpSettings,
        };

        var kept = await udp.Admin.PutJsonAsync($"/api/v1/sensors/{sensor.Id}", Request(new
        {
            keyFamily = KeyFamily.HmacSha256, allowedSuites = new[] { SecuritySuite.HmacSha256_32 }, sessionMode = UdpSessionMode.None,
            ackMode = UdpAckMode.OnRequest, replayProtection = true,
        })).Result.ReadAsync<SensorDetail>();
        Assert.AreEqual(UdpEventMode.Direct, kept.Udp!.EventMode, "a client that doesn't know the field can't switch it off");
        Assert.IsTrue(kept.Udp.BootAndDataEvents);
        Assert.AreEqual(503, kept.Udp.Reported?.Code);

        var invalid = await udp.Admin.PutJsonAsync($"/api/v1/sensors/{sensor.Id}", Request(new
        {
            keyFamily = KeyFamily.HmacSha256, allowedSuites = new[] { SecuritySuite.HmacSha256_32 }, sessionMode = UdpSessionMode.None,
            ackMode = UdpAckMode.OnRequest, replayProtection = true, eventMode = 7,
        }));
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);

        var alive = await udp.Admin.PutJsonAsync($"/api/v1/sensors/{sensor.Id}", Request(new
        {
            keyFamily = KeyFamily.HmacSha256, allowedSuites = new[] { SecuritySuite.HmacSha256_32 }, sessionMode = UdpSessionMode.None,
            ackMode = UdpAckMode.OnRequest, replayProtection = true, eventMode = UdpEventMode.Alive,
        })).Result.ReadAsync<SensorDetail>();
        Assert.AreEqual(UdpEventMode.Alive, alive.Udp!.EventMode);
        Assert.IsNull(alive.Udp.Reported, "switching back doesn't bring an old state back later");
        await HeartbeatAsync(device);
        Assert.AreEqual(PNMTStatusCodes.UDP_ALIVE, (await udp.EventsAsync(sensor.Id))[^1].Code);
    }

    [TestMethod]
    public async Task UnkeyedSuitesAreAllowedWithAWarning()
    {
        var (sensor, device) = await DirectNodeAsync(suites: [SecuritySuite.Token32, Hmac]);
        Assert.IsTrue(sensor.Udp!.Warnings.Any(w => w.StartsWith("EVENT packets set this node's state")), string.Join(" | ", sensor.Udp.Warnings));
        await EventAsync(device, 503, "Pump: overcurrent", suite: SecuritySuite.Token32);
        Assert.AreEqual(503, (await udp.EventsAsync(sensor.Id)).Single().Code);

        var (keyed, _) = await DirectNodeAsync();
        Assert.IsFalse(keyed.Udp!.Warnings.Any(w => w.StartsWith("EVENT packets")));
        var (noReplay, _) = await udp.CreateNodeAsync(eventMode: UdpEventMode.Direct, replayProtection: false);
        Assert.IsTrue(noReplay.Udp!.Warnings.Any(w => w.StartsWith("EVENT packets")), "a recorded EVENT could be sent again");
    }

    // --- a firmware download ----------------------------------------------------------------

    /// <summary>
    /// docs/udp-direct-events-plan.md §3.3: a download's GETs write no 230 a minute over a reported state; their last seen time keeps
    /// the node from 460. A clock of its own, a minute and more between GETs, set back at the end.
    /// </summary>
    [TestMethod]
    public async Task ADownloadWritesNoAliveOverTheReport()
    {
        var (sensor, device) = await DirectNodeAsync();
        await EventAsync(device, 950, "Battery low");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(RandomNumberGenerator.GetBytes(1000));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "File", "app.bin");
        form.Add(new StringContent("Pump controller"), "Name");
        form.Add(new StringContent("1.5.0"), "Version");
        var firmware = (await udp.Admin.PostAsync("/api/v1/udp/firmware", form).Result.ReadAsync<UdpFirmwareUploaded>()).Firmware;
        await udp.Admin.PostJsonAsync("/api/v1/udp/ota-jobs", new { firmwareId = firmware.Id, sensorIds = new[] { sensor.Id }, chunkSize = 448 })
            .Result.ReadAsync<UdpOtaJobsCreated>();
        var offer = Payloads.ReadOtaOffer((await udp.ExchangeAsync(device, device.Build(PacketType.Heartbeat, Hmac, [])))!.Payload)!;

        var now = DateTimeOffset.UtcNow;
        var time = new FakeTimeProvider(new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero));
        Clock.Provider = time;
        try
        {
            for (uint offset = 0; offset < 1000; offset += 448)
            {
                time.Advance(TimeSpan.FromSeconds(70));
                var chunk = await udp.ExchangeAsync(device, device.Build(PacketType.Ota, Hmac, Payloads.Ota(new OtaPayload(offer.UpdateId, OtaOp.Get, offset))));
                Assert.IsNotNull(chunk);
            }
        }
        finally
        {
            Clock.Provider = TimeProvider.System;
        }
        await Task.Delay(100);
        var events = await udp.EventsAsync(sensor.Id);
        Assert.IsFalse(events.Any(e => e.Code == PNMTStatusCodes.UDP_ALIVE), string.Join(", ", events.Select(e => e.Code)));
        Assert.AreEqual(950, events[^1].Code);
        var seen = await udp.WithDbAsync(db => db.UdpNodes.Where(n => n.SensorId == sensor.Id).Select(n => n.LastSeenAt).SingleAsync());
        Assert.IsTrue(seen > DateTime.UtcNow.AddSeconds(60), "the GETs moved the last seen time (on the test's clock, ahead)");
    }
}
