using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Checklists;
using PNMTD.Cookie;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Notifications;
using PNMTD.Tests.Api.V1;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// The assignments' runs (docs/checklists-plan.md §6, §7, §8.3, §15) on a fake clock in February 2026, in the run's zone: one run per
/// occurrence across a restart; who fills it (the day's responsible through the chain, a plan change before opening, a responsibility's
/// escalation order, a group's working members, the stand-in, nobody); the reminders at their times and outside working hours, the
/// escalation a step at a time, the person's choice off; missing; the sensor's codes, acknowledging, its host, no hand edits and no
/// reports; closed days and <i>also on closed days</i>; an assignment changed with runs waiting; the handover over a weekend and a
/// holiday; Today, the shift log and the plan's marks. The test's Viewer is the plan's responsible (CVI), without a right for checklists;
/// its other people are users of its own. Everything it writes is dated in the past and removed afterwards.
/// </summary>
[TestClass]
public sealed class ChecklistSchedulerTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;

    // Two working weeks of February 2026 (no daylight saving change anywhere); the second week's Friday is a holiday.
    private static readonly DateOnly Monday = new(2026, 2, 2);
    private static readonly DateOnly HolidayDate = new(2026, 2, 13);

    private static readonly Guid Anna = TestUsers.Viewer;
    private static Guid ben, cleo, dora, emil, finn, group, responsibility, host;
    private static string? availabilityJson;
    private static string? checklistSettingsJson;
    private static (Guid? Responsible, Guid? Deputy) globalPeople;
    private static readonly List<Guid> people = [];
    private static readonly List<Guid> checklists = [];

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?> { ["PublicBaseUrl"] = "https://pnmt.example.com" });
        admin = app.Client(Roles.Admin);
        await using var db = app.NewDb();
        ben = await PersonAsync(db, "Ben", "CXB", inPlan: true);
        cleo = await PersonAsync(db, "Cleo", null, inPlan: false);
        dora = await PersonAsync(db, "Dora", null, inPlan: false);
        emil = await PersonAsync(db, "Emil", null, inPlan: false);
        finn = await PersonAsync(db, "Finn", null, inPlan: false);
        await db.Users.Where(u => u.Id == Anna).ExecuteUpdateAsync(u => u.SetProperty(x => x.InPlan, true).SetProperty(x => x.ShortCode, "CVI")
            .SetProperty(x => x.Email, "viewer@checklists.test"));
        group = Guid.NewGuid();
        db.Groups.Add(new GroupEntity { Id = group, Name = $"Checklist testers {group:N}"[..40], NormalizedName = $"checklist testers {group:N}"[..40], CreatedAt = Clock.UtcNow, UpdatedAt = Clock.UtcNow });
        await db.SaveChangesAsync();
        db.UserGroups.AddRange(new UserGroupEntity { UserId = dora, GroupId = group }, new UserGroupEntity { UserId = emil, GroupId = group });
        responsibility = Guid.NewGuid();
        db.Responsibilities.Add(new ResponsibilityEntity
        {
            Id = responsibility, Name = $"Checklist area {responsibility:N}"[..40], NormalizedName = $"checklist area {responsibility:N}"[..40], ResponsibleId = Anna,
            DeputyId = ben, CreatedAt = Clock.UtcNow, UpdatedAt = Clock.UtcNow,
        });
        host = Guid.NewGuid();
        db.Hosts.Add(new HostEntity { Id = host, Name = $"cl-server-room-{host:N}"[..30], Enabled = true, Created = Clock.UtcNow });
        var global = await db.ResponsibilitySettings.SingleAsync();
        globalPeople = (global.GlobalResponsibleId, global.GlobalDeputyId);
        global.GlobalResponsibleId = cleo;
        global.GlobalDeputyId = null;

        // The plan: 08:00–12:00 and 13:00–17:00 on weekdays, a holiday, Cleo the global fallback; Anna responsible, Ben the fallback.
        var row = await db.AvailabilitySettings.SingleOrDefaultAsync();
        availabilityJson = row?.Json;
        var settings = AvailabilitySettings.Parse(availabilityJson) with
        {
            Week = [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }
                .Select(d => new DayHours(d, [new HoursPeriod("08:00", "12:00"), new HoursPeriod("13:00", "17:00")])),
                new DayHours(DayOfWeek.Saturday, []), new DayHours(DayOfWeek.Sunday, [])],
            Holidays = [new Holiday(HolidayDate, "Test holiday", [])],
            GlobalFallbackUserId = cleo,
            GlobalFallbackGroupId = null,
        };
        if (row is null)
        {
            db.AvailabilitySettings.Add(new AvailabilitySettingsEntity { Json = System.Text.Json.JsonSerializer.Serialize(settings, AvailabilitySettings.Json), ChangedAt = Clock.UtcNow });
        }
        else
        {
            row.Json = System.Text.Json.JsonSerializer.Serialize(settings, AvailabilitySettings.Json);
        }
        for (var day = Monday.AddDays(-7); day <= Monday.AddDays(20); day = day.AddDays(1))
        {
            await db.AvailabilityDays.Where(d => d.Date == day).ExecuteDeleteAsync();
            db.AvailabilityDays.Add(new AvailabilityDayEntity { Date = day, ResponsibleId = Anna, FallbackId = ben, ChangedAt = Clock.UtcNow, ChangedBy = "test" });
        }
        var checklistSettings = await db.ChecklistSettings.SingleAsync();
        checklistSettingsJson = checklistSettings.Settings;
        checklistSettings.Settings = new ChecklistSettings(SensorHostId: host).ToJson();
        await db.SaveChangesAsync();
        Plan.Changed();
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        Clock.Provider = TimeProvider.System;
        var ours = people.ToList();
        await using (var db = app.NewDb())
        {
            await CleanAsync(db);
            await db.AvailabilityDays.Where(d => d.Date >= Monday.AddDays(-7) && d.Date <= Monday.AddDays(20)).ExecuteDeleteAsync();
            await db.AvailabilityEntries.Where(e => ours.Contains(e.UserId) || e.UserId == Anna).ExecuteDeleteAsync();
            var row = await db.AvailabilitySettings.SingleAsync();
            if (availabilityJson is null)
            {
                db.AvailabilitySettings.Remove(row);
            }
            else
            {
                row.Json = availabilityJson;
            }
            var global = await db.ResponsibilitySettings.SingleAsync();
            (global.GlobalResponsibleId, global.GlobalDeputyId) = globalPeople;
            (await db.ChecklistSettings.SingleAsync()).Settings = checklistSettingsJson!;
            await db.SaveChangesAsync();
            await db.Responsibilities.Where(r => r.Id == responsibility).ExecuteDeleteAsync();
            await db.UserNotificationPreferences.Where(p => ours.Contains(p.UserId) || p.UserId == Anna).ExecuteDeleteAsync();
            await db.Users.Where(u => ours.Contains(u.Id)).ExecuteDeleteAsync();
            await db.Groups.Where(g => g.Id == group).ExecuteDeleteAsync();
            await db.Hosts.Where(h => h.Id == host).ExecuteDeleteAsync();
            await db.Users.Where(u => u.Id == Anna).ExecuteUpdateAsync(u => u.SetProperty(x => x.InPlan, false).SetProperty(x => x.ShortCode, (string?)null)
                .SetProperty(x => x.Email, (string?)null));
        }
        Plan.Changed();
        app.Dispose();
    }

    [TestCleanup]
    public async Task Clean()
    {
        Clock.Provider = TimeProvider.System;
        await using var db = app.NewDb();
        await CleanAsync(db);
        // A test's own changes to the plan, back as the class set it.
        var ours = people.ToList();
        await db.AvailabilityEntries.Where(e => ours.Contains(e.UserId) || e.UserId == Anna).ExecuteDeleteAsync();
        await db.AvailabilityDays.Where(d => d.Date >= Monday.AddDays(-7) && d.Date <= Monday.AddDays(20))
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.ResponsibleId, Anna).SetProperty(d => d.FallbackId, ben));
        await db.UserNotificationPreferences.Where(p => ours.Contains(p.UserId) || p.UserId == Anna).ExecuteDeleteAsync();
        Plan.Changed();
    }

    /// <summary>The checklists of the tests (their assignments, runs and items go with them), their sensors, the e-mails about them.</summary>
    private static async Task CleanAsync(PnmtdDbContext db)
    {
        // Copies: EF takes a static readonly list for a constant, and keeps the query with its first contents.
        var ids = checklists.ToList();
        var sensors = await db.ChecklistAssignments.Where(a => ids.Contains(a.ChecklistId) && a.SensorId != null).Select(a => a.SensorId!.Value).ToListAsync();
        await db.Checklists.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
        await db.Sensors.Where(s => s.Type == SensorType.CHECKLIST && (sensors.Contains(s.Id) || s.ParentId == host)).ExecuteDeleteAsync();
        await db.UserNotifications.Where(n => n.Kind.StartsWith("checklist.")).ExecuteDeleteAsync();
        checklists.Clear();
    }

    private static AvailabilityPlan Plan => app.Services.GetRequiredService<AvailabilityPlan>();

    private static ChecklistScheduler Scheduler => app.Services.GetRequiredService<ChecklistScheduler>();

    private static async Task<Guid> PersonAsync(PnmtdDbContext db, string name, string? code, bool inPlan)
    {
        var id = Guid.NewGuid();
        var username = $"cl-{name.ToLowerInvariant()}-{id:N}"[..24];
        db.Users.Add(new UserEntity
        {
            Id = id, Username = username, NormalizedUsername = username, DisplayName = $"{name} Checklist", PasswordHash = "x", SecurityStamp = "x",
            CreatedAt = Clock.UtcNow, IsActive = true, Email = $"{username}@checklists.test", InPlan = inPlan, ShortCode = code,
        });
        await db.SaveChangesAsync();
        people.Add(id);
        return id;
    }

    private static DateTime At(DateOnly day, int hour, int minute = 0) => Clock.ToUtc(day.ToDateTime(new TimeOnly(hour, minute)));

    /// <summary>The fake clock at a whole minute.</summary>
    private static void Now(DateTime utc) => Clock.Provider = new FakeTimeProvider(new DateTimeOffset(utc, TimeSpan.Zero));

    private static Task RoundAsync() => Scheduler.RoundAsync(CancellationToken.None);

    /// <summary>A checklist with a revision of three items, as the checklists' service would save it.</summary>
    private static async Task<ChecklistEntity> ChecklistAsync(string name, Guid? owner = null)
    {
        await using var db = app.NewDb();
        var id = Guid.NewGuid();
        var unique = $"{name} {id:N}"[..(name.Length + 9)];
        var revision = new ChecklistRevisionEntity
        {
            Id = Guid.NewGuid(), ChecklistId = id, Number = 1, CreatedAt = Clock.UtcNow,
            Content = """{"sections":[{"key":"s1","title":"Systems"}],"items":[{"key":"i1","sectionKey":"s1","text":"Backups succeeded","kind":"Check","required":true},{"key":"i2","sectionKey":"s1","text":"Server room temperature","kind":"Value","required":true},{"key":"i3","sectionKey":"s1","text":"Tickets looked at","kind":"Check","required":true}]}""",
        };
        var checklist = new ChecklistEntity
        {
            Id = id, Name = unique, NormalizedName = unique.ToLowerInvariant(), OwnerId = owner, CurrentRevisionId = revision.Id, RevisionNumber = 1, CreatedAt = Clock.UtcNow,
            UpdatedAt = Clock.UtcNow,
        };
        db.Checklists.Add(checklist);
        await db.SaveChangesAsync();
        db.ChecklistRevisions.Add(revision);
        await db.SaveChangesAsync();
        checklists.Add(id);
        return checklist;
    }

    private static ChecklistAssignmentRequest Request(string name, ChecklistSchedule schedule, ChecklistAssignee assignee = ChecklistAssignee.DayResponsible,
        Guid? assigneeId = null, int? due = 60, bool atDayEnd = false, Guid? standIn = null, bool closedToo = false,
        ChecklistAlertLevel? level = null, Guid? sensorHost = null) =>
        new(name, assignee, assigneeId, schedule, StandInUserId: standIn, DueAfterMinutes: due, DueAtDayEnd: atDayEnd, AlsoOnClosedDays: closedToo,
            AlertLevel: level, SensorHostId: sensorHost);

    private static async Task<ChecklistAssignmentItem> AssignAsync(ChecklistEntity checklist, ChecklistAssignmentRequest request) =>
        await (await admin.PostJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments", request)).ReadAsync<ChecklistAssignmentItem>();

    private static async Task<List<ChecklistRunEntity>> RunsAsync(Guid assignment)
    {
        await using var db = app.NewDb();
        return await db.ChecklistRuns.AsNoTracking().Where(r => r.AssignmentId == assignment).OrderBy(r => r.OccurrenceDate).ToListAsync();
    }

    private static async Task<List<UserNotificationEntity>> NoticesAsync(Guid run)
    {
        await using var db = app.NewDb();
        return await db.UserNotifications.AsNoTracking().Where(n => n.SubjectId == run).OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync();
    }

    /// <summary>What the run service does when someone completes a run (docs/checklists-plan.md §5.2): the state, then the observers.</summary>
    private static async Task CompleteAsync(Guid runId, ChecklistRunState state, Guid by, string? note = null, bool late = false)
    {
        await using var db = app.NewDb();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var run = await db.ChecklistRuns.SingleAsync(r => r.Id == runId);
        run.State = state;
        run.StartedAt ??= Clock.UtcNow;
        run.StartedBy ??= by;
        run.CompletedAt = Clock.UtcNow;
        run.CompletedBy = by;
        run.CompletedByName = "Someone";
        run.HandoverNote = note;
        run.Late = late;
        if (state == ChecklistRunState.DoneWithProblems)
        {
            db.ChecklistRunItems.Add(new ChecklistRunItemEntity { Id = Guid.NewGuid(), RunId = runId, ItemKey = "i2", Outcome = ChecklistItemOutcome.Problem, Value = "31",
                Comment = "too warm", ByUserId = by, ByName = "Someone", At = Clock.UtcNow });
        }
        foreach (var observer in app.Services.GetServices<IChecklistRunObserver>())
        {
            await observer.RunChangedAsync(db, run, CancellationToken.None);
        }
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task<EventEntity?> LastEventAsync(Guid sensor)
    {
        await using var db = app.NewDb();
        return await db.Events.AsNoTracking().Where(e => e.SensorId == sensor).OrderByDescending(e => e.Created).FirstOrDefaultAsync();
    }

    [TestMethod]
    public async Task One_run_per_occurrence_across_a_restart_and_the_responsible_of_the_moment()
    {
        Now(At(Monday, 6));
        var checklist = await ChecklistAsync("Morning check");
        var morning = await AssignAsync(checklist, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart)));
        Assert.AreEqual(Monday, morning.Next!.Date);
        Assert.AreEqual(At(Monday, 8), morning.Next.OpensAt);
        Assert.AreEqual(("responsible", Anna), (morning.NextWho!.As, morning.NextWho.People.Single().Id), "the plan's responsible");
        Assert.AreEqual("Start of the working day", morning.ScheduleText);
        var runs = await RunsAsync(morning.Id);
        CollectionAssert.AreEqual(new[] { Monday, Monday.AddDays(1) }, runs.Select(r => r.OccurrenceDate!.Value).ToArray(), "today's and tomorrow's");
        Assert.IsTrue(runs.All(r => r.State == ChecklistRunState.Waiting && r.RevisionId == checklist.CurrentRevisionId));

        await RoundAsync();
        // A restart: another scheduler on the same database.
        var restarted = ActivatorUtilities.CreateInstance<ChecklistScheduler>(app.Services);
        await restarted.RoundAsync(CancellationToken.None);
        Assert.HasCount(2, await RunsAsync(morning.Id), "one run per occurrence");

        // The plan changes before it opens: the run is the fallback's, who is responsible now.
        await using (var db = app.NewDb())
        {
            await db.AvailabilityDays.Where(d => d.Date == Monday).ExecuteUpdateAsync(u => u.SetProperty(d => d.ResponsibleId, ben));
        }
        Now(At(Monday, 7, 59));
        await RoundAsync();
        Assert.AreEqual(ChecklistRunState.Waiting, (await RunsAsync(morning.Id))[0].State);
        Now(At(Monday, 8));
        await RoundAsync();
        var open = (await RunsAsync(morning.Id))[0];
        Assert.AreEqual((ChecklistRunState.Open, ben, "responsible", "Ben Checklist"), (open.State, open.AssigneeUserId, open.AssigneeAs, open.AssigneeName));
        Assert.AreEqual((At(Monday, 9), At(Monday.AddDays(1), 0)), (open.DueAt!.Value, open.WindowEndsAt!.Value));
        var opens = await NoticesAsync(open.Id);
        Assert.IsEmpty(opens, "A checklist of mine opens: off by default");

        // Tuesday's run is made the day before; Wednesday's at midnight.
        Now(At(Monday.AddDays(1), 0, 1));
        await RoundAsync();
        runs = await RunsAsync(morning.Id);
        CollectionAssert.AreEqual(new[] { ChecklistRunState.Missed, ChecklistRunState.Waiting, ChecklistRunState.Waiting }, runs.Select(r => r.State).ToArray());
    }

    [TestMethod]
    public void Who_the_days_responsible_through_the_chain_a_responsibility_a_group_the_stand_in_nobody()
    {
        var tuesday = Monday.AddDays(1);
        using (var db = app.NewDb())
        {
            var vacation = db.AvailabilityTypes.Single(t => t.Code == "VACA").Id;
            void Away(Guid user, DateOnly day) => db.AvailabilityEntries.Add(new AvailabilityEntryEntity { UserId = user, Date = day, TypeId = vacation, SetAt = Clock.UtcNow, SetBy = "test" });
            // Wednesday: Anna away, Ben responsible as the fallback; Thursday both away, Cleo as the global fallback; Friday… everyone away.
            Away(Anna, tuesday.AddDays(1));
            Away(Anna, tuesday.AddDays(2));
            Away(ben, tuesday.AddDays(2));
            Away(Anna, tuesday.AddDays(3));
            Away(ben, tuesday.AddDays(3));
            Away(cleo, tuesday.AddDays(3));
            Away(emil, tuesday);
            db.SaveChanges();
        }
        Plan.Changed();
        using var reading = app.NewDb();
        var day = new ChecklistAssignmentEntity { Assignee = ChecklistAssignee.DayResponsible };
        var settings = Plan.SettingsAsync(CancellationToken.None).GetAwaiter().GetResult();
        var groupA = new ChecklistAssignmentEntity { Assignee = ChecklistAssignee.Group, AssigneeId = group, StandInUserId = finn };
        var areaA = new ChecklistAssignmentEntity { Assignee = ChecklistAssignee.Responsibility, AssigneeId = responsibility };
        var personA = new ChecklistAssignmentEntity { Assignee = ChecklistAssignee.Person, AssigneeId = dora, StandInGroupId = group };
        var anyone = new ChecklistAssignmentEntity { Assignee = ChecklistAssignee.Anyone };
        var assignees = ChecklistAssignees.LoadAsync(reading, [day, groupA, areaA, personA, anyone], settings, CancellationToken.None).GetAwaiter().GetResult();
        var snapshot = Plan.ReadAsync(tuesday, tuesday.AddDays(5), CancellationToken.None, assignees.Members).GetAwaiter().GetResult();
        var label = new Dictionary<Guid, string> { [Anna] = "Anna", [ben] = "Ben", [cleo] = "Cleo", [dora] = "Dora", [emil] = "Emil", [finn] = "Finn" };
        string Steps(ChecklistAssignmentEntity a, DateOnly d) =>
            string.Join(" > ", assignees.Chain(a, d, snapshot).Select(s => $"{s.As}:{string.Join("+", s.Users.Select(u => label[u]).Order())}"));

        Assert.AreEqual("responsible:Anna > fallback:Ben > global fallback:Cleo", Steps(day, tuesday));
        Assert.AreEqual("fallback:Ben > global fallback:Cleo", Steps(day, tuesday.AddDays(1)));
        Assert.AreEqual("global fallback:Cleo", Steps(day, tuesday.AddDays(2)));
        Assert.AreEqual("", Steps(day, tuesday.AddDays(3)), "nobody");
        Assert.AreEqual("", Steps(day, tuesday.AddDays(4)), "a Saturday: closed");
        day.StandInUserId = finn;
        Assert.AreEqual("stand-in:Finn", Steps(day, tuesday.AddDays(3)));
        // A responsibility (§6.1): its responsible, its deputy, the global responsible (EscalationOrder).
        Assert.AreEqual("responsible:Anna > deputy:Ben > global responsible:Cleo", Steps(areaA, tuesday));
        // A group: its members who work that day, then the stand-in.
        Assert.AreEqual("member:Dora > stand-in:Finn", Steps(groupA, tuesday));
        Assert.AreEqual("member:Dora+Emil > stand-in:Finn", Steps(groupA, tuesday.AddDays(1)));
        Assert.AreEqual(group, assignees.Chain(groupA, tuesday, snapshot)[0].GroupId);
        Assert.AreEqual("person:Dora > stand-in:Emil", Steps(personA, tuesday), "a person, then the stand-in group's people");
        Assert.AreEqual("", Steps(anyone, tuesday));

        var run = new ChecklistRunEntity();
        ChecklistAssignees.Assign(run, assignees.Chain(groupA, tuesday.AddDays(1), snapshot), ChecklistAssignee.Group);
        Assert.AreEqual((null, group, "member"), (run.AssigneeUserId, run.AssigneeGroupId, run.AssigneeAs), "a group's run is each working member's");
        ChecklistAssignees.Assign(run, [], ChecklistAssignee.DayResponsible);
        Assert.AreEqual((null, null, "nobody"), (run.AssigneeUserId, run.AssigneeGroupId, run.AssigneeAs));
    }

    [TestMethod]
    public async Task Reminders_at_their_times_escalation_a_step_at_a_time_and_the_persons_choice()
    {
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("Morning check");
        var morning = await AssignAsync(checklist, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), standIn: finn));
        await using (var db = app.NewDb())
        {
            // Ben turned the overdue e-mails off: he is skipped, and the next one is told.
            db.UserNotificationPreferences.Add(new UserNotificationPreferenceEntity
            {
                UserId = ben, Kind = UserNotificationKinds.ChecklistOverdue, Channel = UserNotificationChannel.Email, Enabled = false, ChangedAt = Clock.UtcNow,
            });
            await db.SaveChangesAsync();
        }
        Now(At(Monday, 8));
        await RoundAsync();
        var run = (await RunsAsync(morning.Id))[0];
        Now(At(Monday, 8, 44));
        await RoundAsync();
        Assert.IsEmpty(await NoticesAsync(run.Id));
        Now(At(Monday, 8, 45));
        await RoundAsync();
        var soon = (await NoticesAsync(run.Id)).Single();
        Assert.AreEqual((UserNotificationKinds.ChecklistDueSoon, Anna, At(Monday, 8, 45)), (soon.Kind, soon.UserId, soon.DueAt), "at once, not batched");
        Now(At(Monday, 9));
        await RoundAsync();
        Assert.AreEqual((UserNotificationKinds.ChecklistOverdue, Anna), ((await NoticesAsync(run.Id))[1].Kind, (await NoticesAsync(run.Id))[1].UserId));
        Now(At(Monday, 9, 29));
        await RoundAsync();
        Assert.HasCount(2, await NoticesAsync(run.Id));
        Now(At(Monday, 9, 30));
        await RoundAsync();
        Assert.HasCount(2, await NoticesAsync(run.Id), "Ben, the next, turned it off");
        Assert.AreEqual(3, (await RunsAsync(morning.Id))[0].RemindersSent);
        Now(At(Monday, 10));
        await RoundAsync();
        var third = (await NoticesAsync(run.Id))[2];
        Assert.AreEqual((cleo, $"{UserNotificationKinds.ChecklistOverdue}:escalated:2:{run.Id}"), (third.UserId, third.BatchKey), "the global fallback");
        StringAssert.Contains(third.Detail, "the deadline of Test Viewer was ");
        Now(At(Monday, 10, 30));
        await RoundAsync();
        Assert.AreEqual(finn, (await NoticesAsync(run.Id))[3].UserId, "the stand-in last");
        Now(At(Monday, 11));
        await RoundAsync();
        Assert.HasCount(4, await NoticesAsync(run.Id), "nobody further");

        // The e-mail as it is sent: the run's link, why one gets it.
        await using (var db = app.NewDb())
        {
            var rows = await db.UserNotifications.Where(n => n.Id == third.Id).ToListAsync();
            var renderer = app.Services.GetServices<IUserNotificationRenderer>().Single(r => r.Kind == UserNotificationKinds.ChecklistOverdue);
            var mail = (await renderer.RenderAsync(db, new UserNotificationBatch(UserNotificationKinds.Find(third.Kind)!, cleo, "Cleo", run.Id, rows),
                "https://pnmt.example.com", CancellationToken.None))!;
            StringAssert.StartsWith(mail.Subject, $"PNMT: {checklist.Name} (Morning) is overdue");
            StringAssert.Contains(mail.Body, $"https://pnmt.example.com/pnmt-admin/operations/checklists/runs/{run.Id}");
            StringAssert.Contains(mail.Because, "you are next in line");
        }
        // Completed: nothing left to say.
        await CompleteAsync(run.Id, ChecklistRunState.Done, Anna, late: true);
        await using (var db = app.NewDb())
        {
            var rows = await db.UserNotifications.Where(n => n.Id == soon.Id).ToListAsync();
            var renderer = app.Services.GetServices<IUserNotificationRenderer>().Single(r => r.Kind == UserNotificationKinds.ChecklistDueSoon);
            Assert.IsNull(await renderer.RenderAsync(db, new UserNotificationBatch(UserNotificationKinds.Find(soon.Kind)!, Anna, "Anna", run.Id, rows), null, CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task Reminders_outside_working_hours_wait_and_also_on_closed_days_remind_when_due()
    {
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("UPS check");
        // Due at 12:00, the end of the morning: the deadline then; the escalation at 12:30 waits for 13:00.
        var ups = await AssignAsync(checklist, Request("Midday", new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "11:00", [DayOfWeek.Monday, DayOfWeek.Saturday])));
        Now(At(Monday, 11));
        await RoundAsync();
        var run = (await RunsAsync(ups.Id))[0];
        Now(At(Monday, 11, 45));
        await RoundAsync();
        Now(At(Monday, 12));
        await RoundAsync();
        Assert.AreEqual(UserNotificationKinds.ChecklistOverdue, (await NoticesAsync(run.Id))[1].Kind, "the deadline at the end of the morning: still in it");
        Now(At(Monday, 12, 45));
        await RoundAsync();
        Assert.HasCount(2, await NoticesAsync(run.Id), "the lunch break");
        Now(At(Monday, 13));
        await RoundAsync();
        Assert.AreEqual(ben, (await NoticesAsync(run.Id))[2].UserId);

        // Saturday, also on closed days: the reminder at 10:45, whatever the hours.
        var saturday = Monday.AddDays(5);
        var weekend = await AssignAsync(checklist, Request("Weekend", new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "10:00", [DayOfWeek.Saturday]),
            ChecklistAssignee.Person, dora, closedToo: true));
        Now(At(saturday, 0, 5));
        await RoundAsync();
        Now(At(saturday, 10));
        await RoundAsync();
        var weekendRun = (await RunsAsync(weekend.Id)).Single(r => r.OccurrenceDate == saturday);
        Assert.AreEqual((ChecklistRunState.Open, dora), (weekendRun.State, weekendRun.AssigneeUserId));
        Now(At(saturday, 10, 45));
        await RoundAsync();
        Assert.AreEqual(dora, (await NoticesAsync(weekendRun.Id)).Single().UserId);
    }

    [TestMethod]
    public async Task Closed_days_are_skipped_and_a_changed_assignment_moves_its_waiting_runs()
    {
        var friday = Monday.AddDays(4);
        Now(At(friday, 7));
        var checklist = await ChecklistAsync("Evening check");
        var evening = await AssignAsync(checklist, Request("Evening", new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), due: null, atDayEnd: true));
        Assert.AreEqual((At(friday, 16), At(friday, 17)), (evening.Next!.OpensAt, evening.Next.DueAt));
        Now(At(friday.AddDays(1), 0, 1));
        await RoundAsync();
        var saturday = (await RunsAsync(evening.Id)).Single(r => r.OccurrenceDate == friday.AddDays(1));
        Assert.AreEqual((ChecklistRunState.Skipped, "Closed: Saturday"), (saturday.State, saturday.Reason));
        Assert.IsFalse((await RunsAsync(evening.Id)).Any(r => r.OccurrenceDate == friday.AddDays(2)), "Sunday's on Sunday");

        // The holiday of the second week.
        Now(At(HolidayDate, 0, 1));
        await RoundAsync();
        Assert.AreEqual("Closed: Test holiday", (await RunsAsync(evening.Id)).Single(r => r.OccurrenceDate == HolidayDate).Reason);

        // An assignment changed with runs waiting: Thursday's open run stays, Friday's… moves; disabled, it goes.
        var thursday = HolidayDate.AddDays(-1);
        var ups = await ChecklistAsync("UPS check");
        Now(At(thursday, 7));
        var midday = await AssignAsync(ups, Request("Midday", new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "11:00",
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]), closedToo: true));
        Now(At(thursday, 11));
        await RoundAsync();
        var runs = await RunsAsync(midday.Id);
        Assert.AreEqual((ChecklistRunState.Open, ChecklistRunState.Waiting), (runs[0].State, runs[1].State));
        Assert.AreEqual(At(HolidayDate, 11), runs[1].OpensAt, "also on closed days: the holiday too");
        Now(At(thursday, 11, 30));
        var request = Request("Midday", new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "15:00",
            [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]), closedToo: true);
        (await admin.PutJsonAsync($"/api/v1/checklists/{ups.Id}/assignments/{midday.Id}", request)).EnsureSuccessStatusCode();
        runs = await RunsAsync(midday.Id);
        Assert.AreEqual((At(thursday, 11), At(HolidayDate, 15)), (runs[0].OpensAt!.Value, runs[1].OpensAt!.Value), "the open run stays, the waiting one moves");
        (await admin.PutJsonAsync($"/api/v1/checklists/{ups.Id}/assignments/{midday.Id}", request with { Enabled = false })).EnsureSuccessStatusCode();
        runs = await RunsAsync(midday.Id);
        Assert.AreEqual(ChecklistRunState.Open, runs.Single().State, "disabled: no waiting runs; the open one stays");
        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == AuditEvents.ChecklistAssignmentChanged && l.Detail!.Contains("Midday") && l.Detail.Contains("disabled")));
    }

    [TestMethod]
    public async Task The_sensor_its_codes_acknowledging_its_host_no_hand_edits_no_reports()
    {
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("Morning check", owner: dora);
        var morning = await AssignAsync(checklist, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart)));
        var sensorId = morning.Sensor!.Id;
        Assert.AreEqual((host, ChecklistAlertLevel.Warning), (morning.Sensor.HostId, morning.AlertLevel), "on the settings' host, at Warning (§16, question 10)");
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, (await LastEventAsync(sensorId))!.Code, "nothing due yet");
        await using (var db = app.NewDb())
        {
            var sensor = await db.Sensors.AsNoTracking().SingleAsync(s => s.Id == sensorId);
            Assert.AreEqual((SensorType.CHECKLIST, $"Checklist: {checklist.Name} · Morning", true, PNMTStatusCodes.CHECKLIST_DONE),
                (sensor.Type, sensor.Name, sensor.Acknowledgeable, sensor.AcknowledgeCode));
        }
        Now(At(Monday, 8));
        await RoundAsync();
        Now(At(Monday, 9));
        await RoundAsync();
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_OVERDUE_WARNING, (await LastEventAsync(sensorId))!.Code);
        var monday = (await RunsAsync(morning.Id))[0];
        Now(At(Monday, 9, 20));
        await CompleteAsync(monday.Id, ChecklistRunState.Done, Anna, late: true);
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, (await LastEventAsync(sensorId))!.Code, "completed late: OK again, at once");

        // Tuesday's missed at the day's end.
        Now(At(Monday.AddDays(2), 0, 1));
        await RoundAsync();
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED_WARNING, (await LastEventAsync(sensorId))!.Code);
        // Acknowledged: CHECKLIST_DONE with the name, until the next state. A second later, so the two events don't share their time.
        Now(At(Monday.AddDays(2), 0, 2));
        var acknowledged = await admin.PostJsonAsync($"/api/v1/sensors/{sensorId}/acknowledge", new { note = "Anna was ill", confirmed = true });
        Assert.AreEqual(HttpStatusCode.OK, acknowledged.StatusCode, await acknowledged.Content.ReadAsStringAsync());
        var ack = (await LastEventAsync(sensorId))!;
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, ack.Code);
        StringAssert.Contains(ack.Message, "Acknowledged by");
        StringAssert.Contains(ack.Message, "Anna was ill");
        Now(At(Monday.AddDays(2), 8));
        await RoundAsync();
        Assert.AreEqual(ack.Id, (await LastEventAsync(sensorId))!.Id, "Wednesday's run open, not yet due: the acknowledgement stands");
        Now(At(Monday.AddDays(2), 8, 30));
        var wednesday = (await RunsAsync(morning.Id)).Single(r => r.OccurrenceDate == Monday.AddDays(2));
        await CompleteAsync(wednesday.Id, ChecklistRunState.DoneWithProblems, Anna);
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_PROBLEM_WARNING, (await LastEventAsync(sensorId))!.Code);
        var owner = (await NoticesAsync(wednesday.Id)).Single();
        Assert.AreEqual((UserNotificationKinds.ChecklistProblem, dora), (owner.Kind, owner.UserId), "the owner's e-mail");
        await using (var db = app.NewDb())
        {
            var rows = await db.UserNotifications.Where(n => n.Id == owner.Id).ToListAsync();
            var renderer = app.Services.GetServices<IUserNotificationRenderer>().Single(r => r.Kind == UserNotificationKinds.ChecklistProblem);
            var mail = (await renderer.RenderAsync(db, new UserNotificationBatch(UserNotificationKinds.Find(owner.Kind)!, dora, "Dora", wednesday.Id, rows), null,
                CancellationToken.None))!;
            StringAssert.Contains(mail.Body, "Server room temperature: too warm");
            Assert.AreEqual($"you own {checklist.Name}", mail.Because);
        }

        // Failure: the 4xx codes; another host, chosen on the assignment. A minute later, so its event doesn't share the problem's time.
        Now(At(Monday.AddDays(2), 8, 31));
        var other = Guid.NewGuid();
        await using (var db = app.NewDb())
        {
            db.Hosts.Add(new HostEntity { Id = other, Name = $"cl-other-{other:N}"[..20], Enabled = true, Created = Clock.UtcNow });
            await db.SaveChangesAsync();
        }
        try
        {
            var changed = await (await admin.PutJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments/{morning.Id}",
                    Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), level: ChecklistAlertLevel.Failure, sensorHost: other)))
                .ReadAsync<ChecklistAssignmentItem>();
            Assert.AreEqual((sensorId, other), (changed.Sensor!.Id, changed.Sensor.HostId), "the same sensor, moved");
            Assert.AreEqual(PNMTStatusCodes.CHECKLIST_PROBLEM, (await LastEventAsync(sensorId))!.Code);

            // Nobody changes it by hand or reports to it.
            var detail = await (await admin.GetAsync($"/api/v1/sensors/{sensorId}")).ReadAsync<SensorDetail>();
            using var put = await admin.PutJsonAsync($"/api/v1/sensors/{sensorId}", new { hostId = host, type = "CHECKLIST", name = "renamed", enabled = true, notes = "a note" });
            Assert.AreEqual(HttpStatusCode.OK, put.StatusCode, await put.Content.ReadAsStringAsync());
            await using (var db = app.NewDb())
            {
                var sensor = await db.Sensors.AsNoTracking().SingleAsync(s => s.Id == sensorId);
                Assert.AreEqual((detail.Name, other, "a note"), (sensor.Name, sensor.ParentId, sensor.Notes), "its name and host follow the assignment");
            }
            using var retype = await admin.PutJsonAsync($"/api/v1/sensors/{sensorId}", new { hostId = other, type = "SIMPLE", name = "x", enabled = true });
            Assert.AreEqual(HttpStatusCode.BadRequest, retype.StatusCode);
            using var create = await admin.PostJsonAsync("/api/v1/sensors", new { hostId = host, type = "CHECKLIST", name = "x" });
            Assert.AreEqual(HttpStatusCode.BadRequest, create.StatusCode);
            using var delete = await admin.DeleteAsync($"/api/v1/sensors/{sensorId}");
            Assert.AreEqual("checklist_sensor", await V1.CodeOf(delete));
            string token;
            await using (var db = app.NewDb())
            {
                token = (await db.Sensors.AsNoTracking().SingleAsync(s => s.Id == sensorId)).SecretWriteToken;
            }
            using var reported = await app.Client().GetAsync($"/event/{token}/200/fine");
            Assert.AreEqual(HttpStatusCode.Conflict, reported.StatusCode);
            using var posted = await app.Client().PostAsync($"/event/{token}/200", new StringContent("fine"));
            Assert.AreEqual(HttpStatusCode.Conflict, posted.StatusCode);

            // Off: the sensor goes; removed, the assignment's runs stay.
            await (await admin.PutJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments/{morning.Id}",
                Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), level: ChecklistAlertLevel.Off))).ReadAsync<ChecklistAssignmentItem>();
            await using (var db = app.NewDb())
            {
                Assert.IsFalse(await db.Sensors.AnyAsync(s => s.Id == sensorId));
            }
            (await admin.DeleteAsync($"/api/v1/checklists/{checklist.Id}/assignments/{morning.Id}")).EnsureSuccessStatusCode();
            await using (var db = app.NewDb())
            {
                Assert.AreEqual(3, await db.ChecklistRuns.CountAsync(r => r.ChecklistId == checklist.Id && r.AssignmentId == null && r.State != ChecklistRunState.Waiting));
            }
        }
        finally
        {
            await using var db = app.NewDb();
            await db.Sensors.Where(s => s.ParentId == other).ExecuteDeleteAsync();
            await db.Hosts.Where(h => h.Id == other).ExecuteDeleteAsync();
        }
    }

    /// <summary>A completed run of the day's responsible, put straight into the database, at the occurrence's times.</summary>
    private static async Task<Guid> PastRunAsync(PnmtdDbContext db, ChecklistEntity checklist, Guid assignment, DateOnly day, int hour, ChecklistRunState state,
        string? note, Guid? assignee = null)
    {
        var id = Guid.NewGuid();
        db.ChecklistRuns.Add(new ChecklistRunEntity
        {
            Id = id, ChecklistId = checklist.Id, RevisionId = checklist.CurrentRevisionId!.Value, AssignmentId = assignment, OccurrenceDate = day,
            OccurrenceKey = ChecklistTimes.Key(day), OpensAt = At(day, hour), DueAt = At(day, hour + 1), WindowEndsAt = At(day.AddDays(1), 0), State = state,
            AssigneeUserId = assignee ?? Anna, AssigneeName = "Test Viewer", AssigneeAs = "responsible", CompletedAt = state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems ? At(day, hour, 30) : null,
            CompletedBy = Anna, CompletedByName = "Test Viewer", HandoverNote = note, CreatedAt = At(day, 0), UpdatedAt = At(day, hour, 30),
        });
        if (state == ChecklistRunState.DoneWithProblems)
        {
            db.ChecklistRunItems.Add(new ChecklistRunItemEntity { Id = Guid.NewGuid(), RunId = id, ItemKey = "i1", Outcome = ChecklistItemOutcome.Problem, Comment = "nas-01 failed",
                ByName = "Test Viewer", At = At(day, hour, 10) });
        }
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>
    /// docs/checklists-plan.md §5.2, §7.2, §16 question 12: the run service's observers write the sensor in the request's own transaction.
    /// Missed, then completed the next morning through the API by the day's responsible without any right: done and late, and the sensor
    /// back to CHECKLIST_DONE at once, before any round.
    /// </summary>
    [TestMethod]
    public async Task The_sensor_follows_a_run_completed_through_the_API_missed_then_completed_late()
    {
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("Morning check");
        var morning = await AssignAsync(checklist, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart)));
        var sensorId = morning.Sensor!.Id;
        Now(At(Monday, 8));
        await RoundAsync();
        Now(At(Monday.AddDays(1), 0, 1));
        await RoundAsync();
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED_WARNING, (await LastEventAsync(sensorId))!.Code);
        var run = (await RunsAsync(morning.Id)).Single(r => r.OccurrenceDate == Monday);
        Assert.AreEqual((ChecklistRunState.Missed, (Guid?)Anna), (run.State, run.AssigneeUserId));

        Now(At(Monday.AddDays(1), 7, 30));
        var anna = app.ClientWithRights("");
        foreach (var (key, value) in new[] { ("i1", (string?)null), ("i2", "21.5"), ("i3", null) })
        {
            using var tick = await anna.PutJsonAsync($"/api/v1/checklists/runs/{run.Id}/items/{key}", new { outcome = value is null ? "Done" : null, value });
            Assert.AreEqual(HttpStatusCode.OK, tick.StatusCode, await tick.Content.ReadAsStringAsync());
        }
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED_WARNING, (await LastEventAsync(sensorId))!.Code, "a tick changes no state");
        Now(At(Monday.AddDays(1), 7, 35));
        using var completed = await anna.PostJsonAsync($"/api/v1/checklists/runs/{run.Id}/complete", new { handoverNote = "Done a day late." });
        Assert.AreEqual(HttpStatusCode.OK, completed.StatusCode, await completed.Content.ReadAsStringAsync());
        var detail = await completed.ReadAsync<ChecklistRunDetail>();
        Assert.AreEqual((ChecklistRunState.Done, true), (detail.State, detail.Late), "completed late: done, and late");
        var done = (await LastEventAsync(sensorId))!;
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, done.Code, "the sensor back to CHECKLIST_DONE at once");
        StringAssert.Contains(done.Message, "completed late");
        await using var db = app.NewDb();
        Assert.AreEqual($"{PNMTStatusCodes.CHECKLIST_DONE}:{run.Id}", (await db.ChecklistAssignments.AsNoTracking().SingleAsync(a => a.Id == morning.Id)).SensorKey);
        Now(At(Monday.AddDays(1), 7, 40));
        await RoundAsync();
        Assert.AreEqual(done.Id, (await LastEventAsync(sensorId))!.Id, "the round agrees: no second event");
    }

    [TestMethod]
    public async Task The_handover_across_a_weekend_and_a_holiday_and_who_may_read_it()
    {
        Now(At(Monday.AddDays(-7), 7));
        var morningList = await ChecklistAsync("Morning check");
        var eveningList = await ChecklistAsync("Evening check");
        var morning = await AssignAsync(morningList, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), level: ChecklistAlertLevel.Off));
        var evening = await AssignAsync(eveningList, Request("Evening", new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), atDayEnd: true, level: ChecklistAlertLevel.Off));
        var friday = Monday.AddDays(4);
        var thursday = HolidayDate.AddDays(-1);
        Guid mondayMorning, mondayEvening, tuesdayMorning, nextMonday;
        await using (var db = app.NewDb())
        {
            await db.ChecklistRuns.Where(r => r.AssignmentId == morning.Id || r.AssignmentId == evening.Id).ExecuteDeleteAsync();
            await PastRunAsync(db, eveningList, evening.Id, friday, 16, ChecklistRunState.Done, "Friday's note: the UPS beeps");
            mondayMorning = await PastRunAsync(db, morningList, morning.Id, Monday.AddDays(7), 8, ChecklistRunState.Done, "Monday morning's note");
            mondayEvening = await PastRunAsync(db, eveningList, evening.Id, Monday.AddDays(7), 16, ChecklistRunState.Missed, null);
            tuesdayMorning = await PastRunAsync(db, morningList, morning.Id, Monday.AddDays(8), 8, ChecklistRunState.Open, null);
            await PastRunAsync(db, eveningList, evening.Id, thursday, 16, ChecklistRunState.DoneWithProblems, "Before the holiday: tape 7 is full");
            nextMonday = await PastRunAsync(db, morningList, morning.Id, HolidayDate.AddDays(3), 8, ChecklistRunState.Open, null);
        }
        var viewer = app.Client(Roles.Viewer);
        var handover = await (await viewer.GetAsync($"/api/v1/checklists/runs/{mondayMorning}/handover")).ReadAsync<ChecklistHandover>();
        Assert.AreEqual(("Friday's note: the UPS beeps", friday), (handover.Note, handover.Date), "the evening's note first in the next working day's morning");
        var evenings = await (await viewer.GetAsync($"/api/v1/checklists/runs/{mondayEvening}/handover")).ReadAsync<ChecklistHandover>();
        Assert.AreEqual("Monday morning's note", evenings.Note, "the day's runs in a row");
        var missedBefore = await (await viewer.GetAsync($"/api/v1/checklists/runs/{tuesdayMorning}/handover")).ReadAsync<ChecklistHandover>();
        Assert.AreEqual("Monday morning's note", missedBefore.Note, "a missed run hands nothing over");
        var holiday = await (await viewer.GetAsync($"/api/v1/checklists/runs/{nextMonday}/handover")).ReadAsync<ChecklistHandover>();
        Assert.AreEqual(("Before the holiday: tape 7 is full", thursday, 1), (holiday.Note, holiday.Date, holiday.Problems), "over the holiday and the weekend");
        // Someone else without a right may not read it; with View one may.
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.Client(Roles.User).GetAsync($"/api/v1/checklists/runs/{nextMonday}/handover")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await app.ClientWithRights("Checklists:View").GetAsync($"/api/v1/checklists/runs/{nextMonday}/handover")).StatusCode);
    }

    [TestMethod]
    public async Task Today_the_shift_log_and_the_plans_marks()
    {
        var wednesday = Monday.AddDays(2);
        Now(At(Monday.AddDays(-7), 7));
        var morningList = await ChecklistAsync("Morning check");
        var morning = await AssignAsync(morningList, Request("Morning", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), level: ChecklistAlertLevel.Off));
        Guid open;
        await using (var db = app.NewDb())
        {
            await db.ChecklistRuns.Where(r => r.AssignmentId == morning.Id).ExecuteDeleteAsync();
            await PastRunAsync(db, morningList, morning.Id, Monday, 8, ChecklistRunState.Done, "All quiet");
            await PastRunAsync(db, morningList, morning.Id, Monday.AddDays(1), 8, ChecklistRunState.DoneWithProblems, null);
            open = await PastRunAsync(db, morningList, morning.Id, wednesday, 8, ChecklistRunState.Open, null);
        }
        Now(At(wednesday, 8, 20));

        // Today for the assignee without a right: their run, nothing of everyone's; the dashboard line asks with mine=true.
        var viewer = app.Client(Roles.Viewer);
        var mine = await (await viewer.GetAsync("/api/v1/checklists/today?mine=true")).ReadAsync<ChecklistToday>();
        Assert.HasCount(1, mine.Mine, string.Join("; ", mine.Mine.Select(r => $"{r.ChecklistName} {r.AssignmentName} {r.Date} {r.State} {r.AssigneeName}")));
        var line = mine.Mine.Single();
        Assert.AreEqual((open, true, ChecklistRunState.Open, 3, 0), (line.Id, line.Mine, line.State, line.Items, line.Filled));
        Assert.IsNull(mine.Everyone);
        Assert.AreEqual((Monday.AddDays(1), (string?)null), (mine.Handover!.Date, mine.Handover.Note), "the last completed run of the chain: Tuesday's, without a note");
        var other = await (await app.Client(Roles.User).GetAsync("/api/v1/checklists/today")).ReadAsync<ChecklistToday>();
        Assert.IsEmpty(other.Mine);
        Assert.IsNull(other.Everyone, "without View: one's own only");
        var everyone = await (await app.ClientWithRights("Checklists:Run").GetAsync("/api/v1/checklists/today")).ReadAsync<ChecklistToday>();
        Assert.IsTrue(everyone.Everyone!.Any(r => r.Id == open));
        Assert.IsTrue(everyone.CanStart && everyone.Startable!.Any(c => c.Id == morningList.Id));

        // Cookie's per-person summary: what needs one first (§8.4).
        await using (var db = app.NewDb())
        {
            var needs = await ChecklistDays.NeedsYouAsync(db, Anna, CancellationToken.None);
            Assert.AreEqual(open, needs[0].RunId);
            StringAssert.StartsWith(needs[0].Text, $"Your {morningList.Name} is due at ");
        }

        // The shift log: a day per row, newest first, with the plan's responsible, the problems in words, the handover notes.
        var log = await (await admin.GetAsync($"/api/v1/checklists/log?from={Monday:yyyy-MM-dd}&to={wednesday:yyyy-MM-dd}")).ReadAsync<ChecklistLog>();
        CollectionAssert.AreEqual(new[] { wednesday, Monday.AddDays(1), Monday }, log.Days.Select(d => d.Date).ToArray());
        Assert.AreEqual("Test Viewer", log.Days[2].Responsible);
        var monday = log.Days[2].Runs.Single(r => r.ChecklistId == morningList.Id);
        Assert.AreEqual(("All quiet", ChecklistRunState.Done), (monday.HandoverNote, monday.State));
        var problem = log.Days[1].Runs.Single(r => r.ChecklistId == morningList.Id).Problems.Single();
        Assert.AreEqual(("Backups succeeded", "nas-01 failed"), (problem.Text, problem.Comment));
        var csv = await (await admin.GetAsync($"/api/v1/checklists/log/export.csv?from={Monday:yyyy-MM-dd}&to={wednesday:yyyy-MM-dd}&checklistId={morningList.Id}"))
            .Content.ReadAsStringAsync();
        StringAssert.Contains(csv, "Backups succeeded: nas-01 failed");
        StringAssert.Contains(csv, "All quiet");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync("/api/v1/checklists/log")).StatusCode, "the log needs View");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/v1/checklists/log?from={Monday.AddDays(-100):yyyy-MM-dd}&to={Monday:yyyy-MM-dd}")).StatusCode);

        // The plan's marks and its Status column, for whoever sees the plan.
        var marks = await (await viewer.GetAsync($"/api/v1/checklists/plan-marks?from={Monday:yyyy-MM-dd}&to={wednesday:yyyy-MM-dd}")).ReadAsync<List<ChecklistPlanDay>>();
        CollectionAssert.AreEqual(new[] { ChecklistRunState.Done, ChecklistRunState.DoneWithProblems, ChecklistRunState.Open },
            marks.SelectMany(d => d.Marks.Where(m => m.ChecklistName == morningList.Name).Select(m => m.State)).ToArray());
        Assert.IsTrue(marks.Single(d => d.Date == Monday.AddDays(1)).Marks.Single(m => m.ChecklistName == morningList.Name).Problems);
        Assert.IsEmpty(await (await app.Client(Roles.User).GetAsync($"/api/v1/checklists/plan-marks?from={Monday:yyyy-MM-dd}&to={wednesday:yyyy-MM-dd}"))
            .ReadAsync<List<ChecklistPlanDay>>(), "not in the plan, no right");
        var status = await (await viewer.GetAsync($"/api/v1/checklists/plan-status?year={Monday.Year}")).ReadAsync<ChecklistPlanStatus>();
        var row = status.People.Single(p => p.UserId == Anna);
        Assert.AreEqual((2, 0, 0, 1), (row.Done, row.Late, row.Missed, row.Open));
        Assert.IsGreaterThanOrEqualTo(3, row.Days, "Monday to Wednesday as the responsible at least");
    }

    [TestMethod]
    public async Task Assignments_are_checked_skipped_by_hand_and_audited()
    {
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("Server room walk");
        using (var bad = await admin.PostJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments",
                   Request("", new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", []), ChecklistAssignee.Person, null)))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
            var errors = await V1.ErrorsOf(bad);
            Assert.IsTrue(errors.TryGetProperty("name", out _) && errors.TryGetProperty("assigneeId", out _) && errors.TryGetProperty("schedule.weekdays", out _));
        }
        var walk = await AssignAsync(checklist, Request("Walk", new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday]),
            ChecklistAssignee.Group, group));
        Assert.AreEqual("Mondays at 10:00", walk.ScheduleText);
        using (var twice = await admin.PostJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments",
                   Request("walk", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart))))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, twice.StatusCode, "a name once per checklist");
        }
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Checklists:Run").PostJsonAsync($"/api/v1/checklists/{checklist.Id}/assignments",
            Request("Other", new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart)))).StatusCode, "Edit makes assignments");

        // Next Monday's skipped by hand; today's open run too; a finished one can't be.
        var next = Monday.AddDays(7);
        using (var notThatDay = await admin.PostJsonAsync($"/api/v1/checklists/assignments/{walk.Id}/skip", new ChecklistSkipRequest(next.AddDays(1), "away")))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, notThatDay.StatusCode);
        }
        var skipped = await (await admin.PostJsonAsync($"/api/v1/checklists/assignments/{walk.Id}/skip", new ChecklistSkipRequest(next, "Team offsite"))).ReadAsync<ChecklistAssignmentItem>();
        Assert.AreEqual(Monday, skipped.Next!.Date);
        var run = (await RunsAsync(walk.Id)).Single(r => r.OccurrenceDate == next);
        Assert.AreEqual((ChecklistRunState.Skipped, "Team offsite"), (run.State, run.Reason));
        Now(At(Monday, 10));
        await RoundAsync();
        var today = (await RunsAsync(walk.Id)).Single(r => r.OccurrenceDate == Monday);
        Assert.AreEqual((ChecklistRunState.Open, group, "member"), (today.State, today.AssigneeGroupId, today.AssigneeAs));
        await CompleteAsync(today.Id, ChecklistRunState.Done, dora);
        using (var finished = await admin.PostJsonAsync($"/api/v1/checklists/assignments/{walk.Id}/skip", new ChecklistSkipRequest(Monday, "late")))
        {
            Assert.AreEqual("run_finished", await V1.CodeOf(finished));
        }
        var list = await (await app.ClientWithRights("Checklists:View").GetAsync($"/api/v1/checklists/{checklist.Id}/assignments")).ReadAsync<List<ChecklistAssignmentItem>>();
        Assert.AreEqual((ChecklistRunState.Done, Monday.AddDays(14)), (list.Single().LastRun!.State, list.Single().Next!.Date), "skipped next Monday: the one after");
        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == AuditEvents.ChecklistOccurrenceSkipped && l.Detail!.Contains("Team offsite") && l.TargetId == checklist.Id.ToString()));
        Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == AuditEvents.ChecklistAssignmentCreated && l.Detail!.Contains("Walk") && l.Detail.Contains("Mondays at 10:00")));
    }

    [TestMethod]
    public async Task The_settings_are_read_with_view_and_changed_with_manage()
    {
        var item = await (await app.ClientWithRights("Checklists:View").GetAsync("/api/v1/checklists/settings")).ReadAsync<ChecklistSettingsItem>();
        Assert.AreEqual((60, 15, 30, host), (item.Settings.DueAfterMinutes, item.Settings.RemindBeforeMinutes, item.Settings.EscalateAfterMinutes, item.Settings.SensorHostId));
        Assert.AreEqual(0, item.KeepRunsYears, "kept for good by default");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.ClientWithRights("Checklists:Edit").PutJsonAsync("/api/v1/checklists/settings", item.Settings)).StatusCode);
        using (var bad = await admin.PutJsonAsync("/api/v1/checklists/settings", item.Settings with { RemindBeforeMinutes = 0 }))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        var saved = await (await admin.PutJsonAsync("/api/v1/checklists/settings", item.Settings with { DueAfterMinutes = null, AlertLevel = ChecklistAlertLevel.Failure }))
            .ReadAsync<ChecklistSettingsItem>();
        Assert.AreEqual((null, ChecklistAlertLevel.Failure), (saved.Settings.DueAfterMinutes, saved.Settings.AlertLevel));
        Now(At(Monday, 7));
        var checklist = await ChecklistAsync("Evening check");
        var evening = await AssignAsync(checklist, Request("Evening", new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), due: null));
        Assert.AreEqual((null, ChecklistAlertLevel.Failure), (evening.DueAfterMinutes, evening.AlertLevel), "the defaults of new assignments");
        (await admin.PutJsonAsync("/api/v1/checklists/settings", item.Settings)).EnsureSuccessStatusCode();
    }
}
