using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Cookie.Lounge;
using PNMTD.Dev;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Outbound;
using PNMTD.Tests.Api.V1;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The actions (docs/logic-plan.md §4.3–§4.7, §15) called as the logic task calls them, with contexts built here: a board message on each
/// board with the source Logic and the run's id, an off board not stopping the others, withdrawing; Pushover and e-mail simulated, in the
/// outbound log, to the right person; <i>the same people</i> when it's over; an event on a sensor with and without <i>pass through</i>, a
/// folded repeat; acknowledging; a checklist run; a Redmine ticket through the write queue (a fake Redmine); the lounge (a fake room);
/// an address; the dry run, which sends nothing; a test's marks; and texts that name people left off the boards.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ActionsTests
{
    private static readonly FakeRedmine redmine = new();
    private static readonly FakeLounge lounge = new();
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static PeopleFixture f = null!;
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly List<Guid> boards = [];
    private static readonly List<Guid> runs = [];
    private static readonly List<Guid> checklists = [];

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>(FakeRedmine.WritableSettings) { ["PublicBaseUrl"] = "https://pnmt.example.com" },
            services: s =>
            {
                redmine.Install(s);
                s.AddSingleton<ILogicLounge>(lounge);
            });
        admin = app.Client(Roles.Admin);
        f = new PeopleFixture(app);
        await f.SetUpAsync();
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            var ours = runs.ToList();
            var mine = boards.ToList();
            var lists = checklists.ToList();
            await db.BoardMessages.Where(m => (m.LogicRunId != null && ours.Contains(m.LogicRunId.Value))).ExecuteDeleteAsync();
            await db.Boards.Where(b => mine.Contains(b.Id)).ExecuteDeleteAsync();
            await db.LogicEventOrigins.Where(o => ours.Contains(o.RunId)).ExecuteDeleteAsync();
            await db.Checklists.Where(c => lists.Contains(c.Id)).ExecuteDeleteAsync();
        }
        await f.TearDownAsync();
        app.Dispose();
    }

    [TestCleanup]
    public async Task Clean()
    {
        lounge.Reset();
        await f.ResetAsync();
    }

    private static LogicActionContext Context(string logic = "UPS", int code = 400, string? message = "On battery", bool test = false, bool namesPeople = false,
        DateTime? opened = null)
    {
        var c = f.Context(V1.Unique(logic), code, message, test, namesPeople, opened: opened);
        runs.Add(c.RunId);
        return c;
    }

    private static Task<LogicStepResult> RunAsync(LogicActionContext c, LogicAction action) => f.Runner.RunAsync(c, action, 0, None);

    private static async Task<(Guid Id, string Name)> BoardAsync(bool enabled = true)
    {
        var created = await (await admin.PostJsonAsync("/api/v1/boards", new { name = V1.Unique("lq-board"), columns = 1, from = "empty" })).ReadAsync<BoardDetail>();
        boards.Add(created.Id);
        var layout = created.Layout with { Look = created.Layout.Look with { Messages = true } };
        using var saved = await admin.PutJsonAsync($"/api/v1/boards/{created.Id}", new
        {
            name = created.Name, description = (string?)null, enabled, networks = Array.Empty<object>(), layout, revision = created.Revision,
        });
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        return (created.Id, created.Name);
    }

    private static async Task<List<OutboundNotificationEntity>> OutboundAsync(LogicActionContext c)
    {
        await app.Services.GetRequiredService<OutboundLog>().FlushAsync();
        await using var db = app.NewDb();
        var prefix = $"logic {c.LogicName} → ";
        return await db.OutboundNotifications.AsNoTracking().Where(n => n.Purpose.StartsWith(prefix)).OrderBy(n => n.Id).ToListAsync();
    }

    private static LogicWho Day(bool fallbacks = true) => new() { Kind = LogicWhoKind.DayResponsible, Fallbacks = fallbacks };

    [TestMethod]
    public async Task ABoardMessageGoesToEachBoardAndAnOffBoardDoesntStopTheOthers()
    {
        var wall = await BoardAsync();
        var hall = await BoardAsync(enabled: false);
        var lobby = await BoardAsync();
        var c = Context();
        var action = new LogicAction
        {
            Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id, hall.Id, lobby.Id], BoardKind = BoardMessageKind.Warning, Seconds = 600, WithdrawWhenOver = true,
        };
        var sent = await RunAsync(c, action);
        Assert.AreEqual(LogicStepOutcome.Failed, sent.Outcome, sent.Detail);
        Assert.AreEqual($"Board: {wall.Name} ✓, {hall.Name} ✗ ({hall.Name} is switched off), {lobby.Name} ✓", sent.Detail);
        Assert.AreEqual(2, sent.BoardMessageIds.Count);

        await using (var db = app.NewDb())
        {
            var messages = await db.BoardMessages.AsNoTracking().Where(m => m.LogicRunId == c.RunId).ToListAsync();
            CollectionAssert.AreEquivalent(sent.BoardMessageIds.ToArray(), messages.Select(m => m.Id).ToArray());
            CollectionAssert.AreEquivalent(new[] { wall.Id, lobby.Id }, messages.SelectMany(m => m.BoardIds).ToArray(), "one message per board");
            foreach (var m in messages)
            {
                Assert.AreEqual((BoardMessageSource.Logic, $"Logic: {c.LogicName}", BoardMessageKind.Warning, 600), (m.Source, m.SentByName, m.Kind, m.Seconds));
                Assert.AreEqual($"{f.HostName}: UPS cellar", m.Title);
                Assert.AreEqual("Failure — code 400. On battery", m.Text);
                Assert.IsNull(m.WithdrawnAt);
            }
            Assert.AreEqual(2, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.BoardMessageSent && a.Detail!.Contains($"by Logic: {c.LogicName}")));
        }

        var none = await f.Runner.WithdrawAsync(c, new LogicDefinition { Actions = [action with { WithdrawWhenOver = false }] }, [sent], None);
        Assert.AreEqual(0, none.Count, "only board actions that withdraw when it's over");
        var withdrawn = await f.Runner.WithdrawAsync(c, new LogicDefinition { Actions = [action] }, [sent], None);
        var w = withdrawn.Single();
        Assert.AreEqual((LogicStepOutcome.Done, LogicActionKind.BoardMessage, 0, 2), (w.Outcome, w.Kind, w.Index, w.BoardMessageIds.Count), w.Detail);
        await using (var db = app.NewDb())
        {
            Assert.IsTrue(await db.BoardMessages.Where(m => m.LogicRunId == c.RunId).AllAsync(m => m.WithdrawnAt != null && m.WithdrawnByName == $"Logic: {c.LogicName}"));
        }
        Assert.AreEqual(LogicStepOutcome.Skipped, (await f.Runner.WithdrawAsync(c, new LogicDefinition { Actions = [action] }, [sent], None)).Single().Outcome);

        // All boards that show messages, resolved now: not the one switched off.
        var all = Context();
        var everywhere = await RunAsync(all, new LogicAction { Kind = LogicActionKind.BoardMessage, AllBoards = true, Seconds = 30 });
        Assert.AreEqual(LogicStepOutcome.Done, everywhere.Outcome, everywhere.Detail);
        await using (var db = app.NewDb())
        {
            var reached = await db.BoardMessages.AsNoTracking().Where(m => m.LogicRunId == all.RunId).SelectMany(m => m.BoardIds).ToListAsync();
            CollectionAssert.IsSubsetOf(new[] { wall.Id, lobby.Id }, reached);
            CollectionAssert.DoesNotContain(reached, hall.Id);
        }

        var gone = await RunAsync(Context(), action with { BoardIds = [Guid.NewGuid()] });
        Assert.AreEqual((LogicStepOutcome.Skipped, "Board: a deleted board (skipped)"), (gone.Outcome, gone.Detail));
    }

    [TestMethod]
    public async Task PushoverAndEmailReachTheRightPersonSimulated()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.OffAsync(f.Anna);
        var c = Context();
        var push = await RunAsync(c, new LogicAction { Kind = LogicActionKind.Pushover, Who = Day(), Priority = LogicPushoverPriority.Emergency });
        Assert.AreEqual(LogicStepOutcome.Done, push.Outcome, push.Detail);
        Assert.AreEqual("Pushover: Ben Keller (fallback: Anna Muster is off today) (simulated)", push.Detail);
        var d = push.Deliveries.Single();
        Assert.AreEqual((f.Ben, "Ben Keller", "Pushover", "pushover://…", "fallback", true), (d.UserId!.Value, d.Person, d.Channel, d.Recipient, d.As, d.Ok));

        var mail = await RunAsync(c, new LogicAction { Kind = LogicActionKind.Email, Who = Day(), Title = "{sensor} on battery" });
        Assert.AreEqual(PeopleFixture.Mail(f.Ben), mail.Deliveries.Single().Recipient);

        var sent = await OutboundAsync(c);
        Assert.AreEqual(2, sent.Count);
        Assert.IsTrue(sent.All(n => n.Purpose == $"logic {c.LogicName} → Ben Keller" && n.Outcome == OutboundOutcome.Simulated));
        Assert.AreEqual((OutboundChannel.Pushover, $"{f.HostName}: UPS cellar"), (sent[0].Channel, sent[0].Summary));
        StringAssert.EndsWith(sent[0].Recipient, PeopleFixture.Key(f.Ben)[^4..]);
        var body = OutboundLog.Gunzip(sent[0].RequestBody)!;
        StringAssert.Contains(body, "\"priority\":2");
        StringAssert.Contains(body, "\"retry\":");
        Assert.AreEqual((OutboundChannel.Email, PeopleFixture.Mail(f.Ben), "UPS cellar on battery"), (sent[1].Channel, sent[1].Recipient, sent[1].Summary));

        var nobody = await RunAsync(Context(), new LogicAction { Kind = LogicActionKind.Pushover, Who = Day(fallbacks: false) });
        Assert.AreEqual((LogicStepOutcome.Nobody, "Pushover: nobody: Anna Muster is off today (fallbacks off)"), (nobody.Outcome, nobody.Detail));
        var removed = await RunAsync(Context(), new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Person, Id = Guid.NewGuid() } });
        Assert.AreEqual((LogicStepOutcome.Skipped, "Pushover: the person was removed."), (removed.Outcome, removed.Detail));
    }

    [TestMethod]
    public async Task TheSamePeopleHearItsOverEvenAfterThePlanChanged()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 3));
        await f.OffAsync(f.Anna);
        var c = Context();
        var start = await RunAsync(c, new LogicAction { Kind = LogicActionKind.Pushover, Who = Day() });
        CollectionAssert.AreEqual(new Guid?[] { f.Ben }, start.Deliveries.Select(x => x.UserId).ToArray());

        // Anna is back in the morning: the run's people hear it's over, not today's.
        await f.ResetAsync();
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 9, 41));
        var over = c with { Event = c.Event with { Code = 200, Message = "On mains" }, UtcNow = Clock.UtcNow };
        var end = await f.Runner.RunEndAsync(over, new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Same } }, 0, [start], None);
        Assert.AreEqual(LogicStepOutcome.Done, end.Outcome, end.Detail);
        Assert.AreEqual("Pushover: Ben Keller (the same people) (simulated)", end.Detail);
        var sent = await OutboundAsync(c);
        Assert.AreEqual(2, sent.Count);
        Assert.AreEqual(("Resolved: UPS cellar", $"logic {c.LogicName} → Ben Keller"), (sent[1].Summary, sent[1].Purpose));

        var mail = await f.Runner.RunEndAsync(over, new LogicAction { Kind = LogicActionKind.Email, Who = new LogicWho { Kind = LogicWhoKind.Same } }, 1, [start], None);
        Assert.AreEqual(PeopleFixture.Mail(f.Ben), mail.Deliveries.Single().Recipient, "the same people on another channel");

        var told = await f.Runner.RunEndAsync(over, new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Same } }, 0,
            [start with { Deliveries = [], Outcome = LogicStepOutcome.Nobody }], None);
        Assert.AreEqual((LogicStepOutcome.Skipped, "Pushover: the run reached nobody to tell."), (told.Outcome, told.Detail));
        var notStart = await RunAsync(Context(), new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Same } });
        Assert.AreEqual(LogicStepOutcome.Skipped, notStart.Outcome);
    }

    [TestMethod]
    public async Task AnEventOnASimpleSensorPassesThroughOnlyWhenAskedAndNew()
    {
        var internet = await f.SensorAsync("Internet", SensorType.SIMPLE);
        var clock = PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var c = Context("Internet combined");
        var write = new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = internet, Code = 400 };

        var quiet = await RunAsync(c, write);
        Assert.AreEqual(LogicStepOutcome.Done, quiet.Outcome, quiet.Detail);
        Assert.AreEqual($"Event: 400 on {f.HostName} / Internet", quiet.Detail);
        clock.Advance(TimeSpan.FromSeconds(1));
        var through = await RunAsync(c, write with { PassThrough = true, Text = "Both uplinks down" });
        StringAssert.EndsWith(through.Detail, ", passed through to logic");
        clock.Advance(TimeSpan.FromSeconds(1));
        var again = await RunAsync(c, write with { PassThrough = true, Text = "Both uplinks down" });
        clock.Advance(TimeSpan.FromSeconds(1));
        var repeat = await RunAsync(c, write with { PassThrough = true, Text = "Both uplinks down" });
        Assert.AreEqual(again.EventId, repeat.EventId, "the writer folded it into the last event");
        StringAssert.EndsWith(repeat.Detail, ", a repeat: folded into the last event");

        await using (var db = app.NewDb())
        {
            var events = await db.Events.AsNoTracking().Where(e => e.SensorId == internet).OrderBy(e => e.Created).ToListAsync();
            Assert.AreEqual(3, events.Count);
            Assert.IsTrue(events.All(e => e.Code == 400 && e.Source == $"logic:{c.LogicId}"));
            Assert.AreEqual($"{c.LogicName}: {f.HostName}: UPS cellar is Failure (code 400).", events[0].Message);
            var origins = await db.LogicEventOrigins.AsNoTracking().Where(o => o.RunId == c.RunId).ToListAsync();
            CollectionAssert.AreEquivalent(new[] { through.EventId!.Value, again.EventId!.Value }, origins.Select(o => o.EventId).ToArray(),
                "only new events written with pass through; the repeat is none");
            Assert.IsTrue(origins.All(o => o.Chain.SequenceEqual(c.Chain)));
            Assert.IsFalse(await db.LogicEventOrigins.AnyAsync(o => o.EventId == quiet.EventId));
        }

        // A test never passes an event through, and says so in it.
        clock.Advance(TimeSpan.FromSeconds(1));
        var test = Context("Internet combined", test: true);
        var tested = await RunAsync(test, write with { PassThrough = true, Code = 401 });
        await using (var db = app.NewDb())
        {
            var e = await db.Events.AsNoTracking().SingleAsync(x => x.Id == tested.EventId);
            StringAssert.StartsWith(e.Message, "[Test] ");
            Assert.IsFalse(await db.LogicEventOrigins.AnyAsync(o => o.EventId == e.Id));
        }

        var linux = await f.SensorAsync("Server", SensorType.LINUX);
        Assert.AreEqual(LogicStepOutcome.Failed, (await RunAsync(Context(), write with { SensorId = linux })).Outcome);
        Assert.AreEqual(LogicStepOutcome.Skipped, (await RunAsync(Context(), write with { SensorId = Guid.NewGuid() })).Outcome);
    }

    [TestMethod]
    public async Task AcknowledgingTheTriggeringSensor()
    {
        var clock = PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        await f.EventAsync(f.Sensor, 400, "On battery");
        clock.Advance(TimeSpan.FromSeconds(1));
        var c = Context("Closed day");
        var acknowledge = new LogicAction { Kind = LogicActionKind.Acknowledge, Text = "Closed day, expected" };
        var done = await RunAsync(c, acknowledge);
        Assert.AreEqual(LogicStepOutcome.Done, done.Outcome, done.Detail);
        await using (var db = app.NewDb())
        {
            var e = await db.Events.AsNoTracking().SingleAsync(x => x.Id == done.EventId);
            Assert.AreEqual((PNMTStatusCodes.ACKNOWLEDGED, $"Acknowledged by Logic «{c.LogicName}»: Closed day, expected", "acknowledge:logic"), (e.Code, e.Message, e.Source));
        }
        clock.Advance(TimeSpan.FromSeconds(1));
        var ok = await RunAsync(c, acknowledge);
        Assert.AreEqual(LogicStepOutcome.Skipped, ok.Outcome, "OK already");

        // Not set to be acknowledged: skipped.
        var plain = await f.SensorAsync("Plain", SensorType.SIMPLE);
        await f.EventAsync(plain, 400);
        var other = f.Context("Plain", sensor: plain, sensorName: "Plain");
        runs.Add(other.RunId);
        var refused = await RunAsync(other, acknowledge);
        Assert.AreEqual((LogicStepOutcome.Skipped, $"Acknowledge: {f.HostName} / Plain can't be acknowledged."), (refused.Outcome, refused.Detail));

        // A server's open alarm ends in the logic's name.
        var server = await f.SensorAsync("Server", SensorType.LINUX);
        await using (var db = app.NewDb())
        {
            db.SensorAlarms.Add(new SensorAlarmEntity
            {
                Id = Guid.NewGuid(), SensorId = server, Kind = "failed-logins", Key = "root", Level = AlarmLevel.Failure, Code = 431, Message = "3 failed logins for root",
                RaisedAt = Clock.UtcNow, LastSeenAt = Clock.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        var alarm = f.Context("Server", sensor: server, sensorName: "Server");
        runs.Add(alarm.RunId);
        var ended = await RunAsync(alarm, acknowledge);
        Assert.AreEqual(LogicStepOutcome.Done, ended.Outcome, ended.Detail);
        await using (var db = app.NewDb())
        {
            var a = await db.SensorAlarms.AsNoTracking().SingleAsync(x => x.SensorId == server);
            Assert.AreEqual((SensorAlarmEntity.Acknowledged, $"Logic «{alarm.LogicName}»", "Closed day, expected"), (a.EndedBy, a.AcknowledgedByName, a.Note));
        }
        Assert.AreEqual(LogicStepOutcome.Skipped, (await RunAsync(alarm, acknowledge)).Outcome, "no open alarm");
    }

    [TestMethod]
    public async Task AChecklistRunStartsForWhoeverTheChainGives()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var checklist = await ChecklistAsync("Power outage");
        var c = Context();
        var start = new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = checklist, Who = Day(), DueMinutes = 30 };
        var done = await RunAsync(c, start);
        Assert.AreEqual(LogicStepOutcome.Done, done.Outcome, done.Detail);
        StringAssert.Contains(done.Detail, "for Anna Muster (the day's responsible), due in 30 min");
        await using (var db = app.NewDb())
        {
            var run = await db.ChecklistRuns.AsNoTracking().SingleAsync(r => r.Id == done.ChecklistRunId);
            Assert.AreEqual((ChecklistRunState.Open, f.Anna, "responsible", f.Host), (run.State, run.AssigneeUserId!.Value, run.AssigneeAs, run.HostId!.Value));
            Assert.IsNull(run.AssignmentId);
            Assert.IsNull(run.StartedAt);
            Assert.IsTrue(Math.Abs((run.DueAt!.Value - Clock.UtcNow.AddMinutes(30)).TotalSeconds) < 1);
            Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.ChecklistRunStarted && a.Detail!.Contains($"started by Logic «{c.LogicName}»")));
        }

        await f.OffAsync(f.Anna);
        var nobody = await RunAsync(Context(), start with { Who = Day(fallbacks: false) });
        Assert.AreEqual(LogicStepOutcome.Nobody, nobody.Outcome, nobody.Detail);
        await using (var db = app.NewDb())
        {
            var run = await db.ChecklistRuns.AsNoTracking().SingleAsync(r => r.Id == nobody.ChecklistRunId);
            Assert.AreEqual((null, "nobody"), (run.AssigneeUserId, run.AssigneeAs), "it starts anyway, for anyone who may run it");
        }
        Assert.AreEqual(LogicStepOutcome.Skipped, (await RunAsync(Context(), start with { ChecklistId = Guid.NewGuid() })).Outcome);
    }

    [TestMethod]
    public async Task ARedmineTicketGoesThroughTheWriteQueue()
    {
        var c = Context(test: true);
        var ticket = await RunAsync(c, new LogicAction
        {
            Kind = LogicActionKind.RedmineTicket, ProjectId = 1, TrackerId = 1, Title = "{host}: {sensor} fails", Text = "Code {code}: {message}\n{link}",
        });
        Assert.AreEqual(LogicStepOutcome.Done, ticket.Outcome, ticket.Detail);
        Assert.IsNotNull(ticket.TicketId);
        Assert.AreEqual($"Redmine: ticket #{ticket.TicketId} in project 1", ticket.Detail);
        var write = redmine.Writes.Last(w => w.Method == "POST" && w.Path == "/issues.json");
        var issue = write.Body["issue"]!.AsObject();
        Assert.AreEqual(($"[Test] {f.HostName}: UPS cellar fails", 1, 1), (issue["subject"]!.GetValue<string>(), issue["project_id"]!.GetValue<int>(),
            issue["tracker_id"]!.GetValue<int>()));
        Assert.AreEqual($"Code 400: On battery\nhttps://pnmt.example.com/pnmt-admin/sensors/{f.Sensor}", issue["description"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task TheLoungeGetsTheNoticeAndItsLine()
    {
        var opened = PeopleFixture.At(PeopleFixture.Day, 10, 1);
        PeopleFixture.Now(opened);
        var c = Context("Mail server");
        var notice = new LogicAction { Kind = LogicActionKind.LoungeMessage, BoardKind = BoardMessageKind.Warning, Title = "{sensor}: failing since {time}", ForVoices = true };
        var posted = await RunAsync(c, notice);
        Assert.AreEqual(LogicStepOutcome.Done, posted.Outcome, posted.Detail);
        var p = lounge.Posts.Single();
        Assert.AreEqual((c.LogicId, c.RunId, f.Sensor, BoardMessageKind.Warning, "UPS cellar: failing since 10:01", true, false),
            (p.LogicId, p.RunId, p.SensorId, p.Kind, p.Title, p.ForVoices, p.Test));
        Assert.AreEqual(p.Id, posted.LoungeMessageId);

        PeopleFixture.Now(opened.AddMinutes(41));
        var over = c with { Event = c.Event with { Code = 200 }, UtcNow = Clock.UtcNow };
        var line = new LogicAction { Kind = LogicActionKind.LoungeLine };
        var under = await f.Runner.RunEndAsync(over, line, 0, [posted], None);
        Assert.AreEqual(LogicStepOutcome.Done, under.Outcome, under.Detail);
        Assert.AreEqual((posted.LoungeMessageId!.Value, c.RunId, "OK again after 41 min."), lounge.Lines.Single());

        lounge.Removed = true;
        var removed = await f.Runner.RunEndAsync(over, line, 0, [posted], None);
        Assert.AreEqual((LogicStepOutcome.Skipped, true), (removed.Outcome, removed.Removed));
        Assert.AreEqual(LogicStepOutcome.Skipped, (await f.Runner.RunEndAsync(over, line, 0, [], None)).Outcome, "no notice to add a line under");

        lounge.Closed = "The lounge is closed.";
        var closed = await RunAsync(Context(), notice);
        Assert.AreEqual((LogicStepOutcome.Skipped, "Lounge: The lounge is closed"), (closed.Outcome, closed.Detail));
        Assert.IsFalse((await f.Runner.PreviewAsync(c, notice, 0, false, None)).Possible);
    }

    [TestMethod]
    public async Task AnAddressIsSentAsRulesSendIt()
    {
        var c = Context();
        var hook = await RunAsync(c, new LogicAction { Kind = LogicActionKind.Address, Address = "https://chat.example/hooks/secret-token" });
        Assert.AreEqual(LogicStepOutcome.Done, hook.Outcome, hook.Detail);
        var d = hook.Deliveries.Single();
        Assert.AreEqual(("http", "https://chat.example/…"), (d.Channel, d.Recipient), "a webhook's path is kept off the run");
        Assert.AreEqual(1, (await OutboundAsync(c)).Count(n => n.Purpose == $"logic {c.LogicName} → http"));
        var bad = await RunAsync(Context(), new LogicAction { Kind = LogicActionKind.Address, Address = "not an address" });
        Assert.AreEqual(LogicStepOutcome.Failed, bad.Outcome);
    }

    [TestMethod]
    public async Task TheDryRunSendsNothing()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var wall = await BoardAsync();
        var hall = await BoardAsync(enabled: false);
        var internet = await f.SensorAsync("Internet", SensorType.SIMPLE);
        var checklist = await ChecklistAsync("Morning check");
        var ups = await f.SensorAsync("UPS hall", SensorType.SIMPLE, acknowledgeable: true);
        await f.EventAsync(ups, 400);
        var c = Context();
        async Task<LogicStepPreview> Preview(LogicAction action, bool end = false) => await f.Runner.PreviewAsync(c, action, 3, end, None);

        var board = await Preview(new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id, hall.Id], Seconds = 120 });
        Assert.AreEqual((3, false, $"{f.HostName}: UPS cellar"), (board.Index, board.Possible, board.Title));
        CollectionAssert.AreEqual(new[] { wall.Name }, board.Boards.ToArray());
        Assert.AreEqual($"Alert on {wall.Name} for 2 min; not on: {hall.Name} is switched off", board.Summary);
        Assert.IsTrue((await Preview(new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id] })).Possible);

        var push = await Preview(new LogicAction { Kind = LogicActionKind.Pushover, Who = Day() });
        Assert.AreEqual((true, "Pushover: Anna Muster (the day's responsible)"), (push.Possible, push.Summary));
        CollectionAssert.AreEqual(new Guid?[] { f.Anna }, push.Deliveries.Select(x => x.UserId).ToArray());
        StringAssert.Contains(push.Text, $"https://pnmt.example.com/pnmt-admin/sensors/{f.Sensor}");
        var same = await Preview(new LogicAction { Kind = LogicActionKind.Email, Who = new LogicWho { Kind = LogicWhoKind.Same } }, end: true);
        Assert.AreEqual((true, "E-mail: the people the run reaches", "Resolved: UPS cellar"), (same.Possible, same.Summary, same.Title));

        var address = await Preview(new LogicAction { Kind = LogicActionKind.Address, Address = "pushover://abcdefghijklmnopqrstuvwxyz1234" });
        Assert.AreEqual((true, "pushover://…"), (address.Possible, address.Deliveries.Single().Recipient));
        var written = await Preview(new LogicAction { Kind = LogicActionKind.SensorEvent, SensorId = internet, Code = 400, PassThrough = true });
        Assert.AreEqual((true, $"Event: 400 (Failure) on {f.HostName} / Internet, passed through to logic"), (written.Possible, written.Summary));
        var failing = f.Context(c.LogicName, sensor: ups, sensorName: "UPS hall");
        var acknowledge = await f.Runner.PreviewAsync(failing, new LogicAction { Kind = LogicActionKind.Acknowledge }, 0, false, None);
        Assert.AreEqual((true, $"Acknowledged by Logic «{c.LogicName}»"), (acknowledge.Possible, acknowledge.Text), acknowledge.Summary);
        var run = await Preview(new LogicAction { Kind = LogicActionKind.ChecklistRun, ChecklistId = checklist, Who = Day(), DueMinutes = 15 });
        Assert.AreEqual(true, run.Possible, run.Summary);
        StringAssert.EndsWith(run.Summary, "for Anna Muster (the day's responsible), due in 15 min");
        var ticket = await Preview(new LogicAction { Kind = LogicActionKind.RedmineTicket, ProjectId = 1 });
        Assert.AreEqual((true, $"{f.HostName}: UPS cellar — Failure"), (ticket.Possible, ticket.Title));
        var notice = await Preview(new LogicAction { Kind = LogicActionKind.LoungeMessage });
        Assert.AreEqual((true, "Information notice in the lounge, the voices leave it"), (notice.Possible, notice.Summary));

        await using var db = app.NewDb();
        Assert.IsFalse(await db.BoardMessages.AnyAsync(m => m.LogicRunId == c.RunId));
        Assert.IsFalse(await db.Events.AnyAsync(e => e.SensorId == internet));
        Assert.AreEqual(0, (await OutboundAsync(c)).Count);
        Assert.AreEqual(0, lounge.Posts.Count);
        Assert.IsFalse(await db.ChecklistRuns.AnyAsync(r => r.ChecklistId == checklist));
        Assert.IsFalse(await db.Events.AnyAsync(e => e.SensorId == ups && e.Code == PNMTStatusCodes.ACKNOWLEDGED), "nothing acknowledged");
    }

    [TestMethod]
    public async Task ATestMarksItsTitlesAndKeepsBoxesShort()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var wall = await BoardAsync();
        var c = Context(test: true);
        var box = await RunAsync(c, new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id], Seconds = 3600 });
        var push = await RunAsync(c, new LogicAction { Kind = LogicActionKind.Pushover, Who = Day() });
        Assert.AreEqual((LogicStepOutcome.Done, LogicStepOutcome.Done), (box.Outcome, push.Outcome));
        await using (var db = app.NewDb())
        {
            var m = await db.BoardMessages.AsNoTracking().SingleAsync(x => x.LogicRunId == c.RunId);
            Assert.AreEqual(($"[Test] {f.HostName}: UPS cellar", LogicActionRunner.TestSeconds), (m.Title, m.Seconds));
        }
        Assert.AreEqual($"[Test] {f.HostName}: UPS cellar", (await OutboundAsync(c)).Single().Summary);
        var lounged = await RunAsync(c, new LogicAction { Kind = LogicActionKind.LoungeMessage });
        Assert.AreEqual((true, $"[Test] {f.HostName}: UPS cellar"), (lounge.Posts.Single().Test, lounge.Posts.Single().Title), lounged.Detail);
    }

    [TestMethod]
    public async Task TextsThatNamePeopleStayOffTheWallAndTheLounge()
    {
        PeopleFixture.Now(PeopleFixture.At(PeopleFixture.Day, 10));
        var wall = await BoardAsync();
        var c = Context(code: 431, message: "Failed login of amuster from 10.0.0.5", namesPeople: true);
        var text = "Login: {message}";
        var board = await f.Runner.PreviewAsync(c, new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id], Text = text }, 0, false, None);
        var room = await f.Runner.PreviewAsync(c, new LogicAction { Kind = LogicActionKind.LoungeMessage, Text = text }, 0, false, None);
        var person = await f.Runner.PreviewAsync(c, new LogicAction { Kind = LogicActionKind.Pushover, Who = Day(), Text = text }, 0, false, None);
        Assert.AreEqual(("Login:", "Login:"), (board.Text, room.Text));
        Assert.AreEqual("Login: Failed login of amuster from 10.0.0.5", person.Text, "people get it, as rules send it");

        var plain = Context(message: "Fan *stuck* [see](http://evil)");
        var escaped = await f.Runner.PreviewAsync(plain, new LogicAction { Kind = LogicActionKind.BoardMessage, BoardIds = [wall.Id], Text = "{message}" }, 0, false, None);
        Assert.AreEqual(@"Fan \*stuck\* \[see\]\(http://evil\)", escaped.Text, "plain text on a wall");
    }

    private static async Task<Guid> ChecklistAsync(string name)
    {
        await using var db = app.NewDb();
        var id = Guid.NewGuid();
        var unique = $"{name} {id:N}"[..(name.Length + 9)];
        var revision = new ChecklistRevisionEntity
        {
            Id = Guid.NewGuid(), ChecklistId = id, Number = 1, CreatedAt = Clock.UtcNow,
            Content = """{"sections":[{"key":"s1","title":"Power"}],"items":[{"key":"i1","sectionKey":"s1","text":"Servers shut down in order","kind":"Check","required":true}]}""",
        };
        db.Checklists.Add(new ChecklistEntity
        {
            Id = id, Name = unique, NormalizedName = unique.ToLowerInvariant(), CurrentRevisionId = revision.Id, RevisionNumber = 1, CreatedAt = Clock.UtcNow,
            UpdatedAt = Clock.UtcNow,
        });
        await db.SaveChangesAsync();
        db.ChecklistRevisions.Add(revision);
        await db.SaveChangesAsync();
        checklists.Add(id);
        return id;
    }

    /// <summary>The lounge as a test sees it: what was posted and the lines under it; closed, or the notice removed, when a test says so.</summary>
    private sealed class FakeLounge : ILogicLounge
    {
        private long next = 1000;

        public List<(long Id, Guid LogicId, Guid RunId, Guid SensorId, BoardMessageKind Kind, string Title, string Text, bool ForVoices, bool Test)> Posts { get; } = [];

        public List<(long Notice, Guid Run, string Text)> Lines { get; } = [];

        public string? Closed { get; set; }

        public bool Removed { get; set; }

        public void Reset()
        {
            Posts.Clear();
            Lines.Clear();
            Closed = null;
            Removed = false;
        }

        public Task<LoungeNoticeResult> PostAsync(LoungeNotice notice, CancellationToken ct)
        {
            if (Closed is { } closed)
            {
                return Task.FromResult(new LoungeNoticeResult(null, LogicStepOutcome.Skipped, closed));
            }
            var id = Interlocked.Increment(ref next);
            Posts.Add((id, notice.LogicId, notice.RunId, notice.SensorId, notice.Kind, notice.Title, notice.Text, notice.ForVoices, notice.Test));
            return Task.FromResult(new LoungeNoticeResult(id, LogicStepOutcome.Done, "Posted."));
        }

        public Task<LoungeNoticeResult> EndLineAsync(long noticeId, Guid runId, string text, CancellationToken ct)
        {
            if (Removed || Closed is not null)
            {
                return Task.FromResult(new LoungeNoticeResult(null, LogicStepOutcome.Skipped, "The notice was removed."));
            }
            Lines.Add((noticeId, runId, text));
            return Task.FromResult(new LoungeNoticeResult(Interlocked.Increment(ref next), LogicStepOutcome.Done, "Added."));
        }

        public Task<string?> ClosedAsync(CancellationToken ct) => Task.FromResult(Closed);
    }
}
