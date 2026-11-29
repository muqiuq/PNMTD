using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;
using PNMTD.Cookie;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// The schedules' arithmetic (docs/checklists-plan.md §6.2, §15), in the run's zone (PNMTD_TEST_TZ) and in Europe/Zurich across its
/// daylight saving changes: the start and end of the working day with split periods and offsets, a holiday's own hours, closed days and
/// <i>also on closed days</i>, weekly, monthly, the last and the first working day; the texts; a reminder's time in working hours; the
/// sensor's codes with their warning twins.
/// </summary>
[TestClass]
public sealed class ChecklistTimesTests
{
    // A Monday in a week without a change of daylight saving time anywhere.
    private static readonly DateOnly Monday = new(2026, 2, 2);

    private static readonly List<HoursPeriod> Split = [new("07:30", "12:00"), new("13:00", "17:30")];

    private static WorkingCalendar Calendar(params Holiday[] holidays) => new(
        [.. new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday }.Select(d => new DayHours(d, Split)),
            new DayHours(DayOfWeek.Saturday, []), new DayHours(DayOfWeek.Sunday, [])], holidays);

    private static DateTime At(DateOnly day, int hour, int minute = 0) => Clock.ToUtc(day.ToDateTime(new TimeOnly(hour, minute)));

    private static ChecklistOccurrence? On(ChecklistSchedule s, DateOnly day, WorkingCalendar calendar, int? due = 60, bool closedToo = false) =>
        ChecklistTimes.On(s, day, calendar, due, closedToo, d => d == new DateOnly(2026, 2, 6) ? "Founders' day" : null);

    [TestMethod]
    public void The_start_and_end_of_the_working_day_with_split_periods_and_offsets()
    {
        var calendar = Calendar();
        var start = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), Monday, calendar)!;
        Assert.AreEqual((At(Monday, 7, 30), At(Monday, 8, 30), At(Monday.AddDays(1), 0)), (start.OpensAt, start.DueAt, start.WindowEndsAt));
        Assert.AreEqual(ChecklistTimes.Key(Monday), start.Key);
        var later = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart, 45), Monday, calendar)!;
        Assert.AreEqual(At(Monday, 8, 15), later.OpensAt);

        // The evening check (§6.2): an hour before the end of the last period, due at its end.
        var end = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), Monday, calendar, due: null)!;
        Assert.AreEqual((At(Monday, 16, 30), At(Monday, 17, 30)), (end.OpensAt, end.DueAt));
        var atEnd = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd), Monday, calendar, due: null)!;
        Assert.AreEqual(At(Monday, 17, 30), atEnd.OpensAt, "no offset: at the end");
        Assert.AreEqual(At(Monday.AddDays(1), 0), atEnd.DueAt, "opening at the end of the day: due at the day's end");
        var tooEarly = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 720), Monday, calendar)!;
        Assert.AreEqual(At(Monday, 7, 30), tooEarly.OpensAt, "never before the day's start");
    }

    [TestMethod]
    public void A_holidays_own_hours_and_closed_days()
    {
        var short_ = new Holiday(Monday.AddDays(2), "Half day", [new HoursPeriod("09:00", "12:00")]);
        var closed = new Holiday(Monday.AddDays(4), "Founders' day", []);
        var calendar = Calendar(short_, closed);
        var wednesday = Monday.AddDays(2);
        Assert.AreEqual(At(wednesday, 9), On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), wednesday, calendar)!.OpensAt);
        var evening = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), wednesday, calendar, due: null)!;
        Assert.AreEqual((At(wednesday, 11), At(wednesday, 12)), (evening.OpensAt, evening.DueAt));

        var friday = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), Monday.AddDays(4), calendar)!;
        Assert.IsTrue(friday.Closed);
        Assert.AreEqual("Closed: Founders' day", friday.ClosedReason);
        var saturday = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd), Monday.AddDays(5), calendar, closedToo: true)!;
        Assert.IsTrue(saturday.Closed, "the working day's start or end has none on a closed day, also on closed days");
        Assert.AreEqual("Closed: Saturday", saturday.ClosedReason);
    }

    [TestMethod]
    public void A_time_on_chosen_weekdays_and_also_on_closed_days()
    {
        var calendar = Calendar();
        var ups = new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "13:00", [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday]);
        Assert.AreEqual(At(Monday, 13), On(ups, Monday, calendar)!.OpensAt);
        Assert.IsNull(On(ups, Monday.AddDays(1), calendar), "not on Tuesdays");
        var saturday = Monday.AddDays(5);
        Assert.IsTrue(On(ups, saturday, calendar)!.Closed, "a closed day skips it");
        var weekend = On(ups, saturday, calendar, closedToo: true)!;
        Assert.IsFalse(weekend.Closed, "also on closed days");
        Assert.AreEqual((At(saturday, 13), At(saturday, 14)), (weekend.OpensAt, weekend.DueAt));
        var toTheEnd = On(ups, saturday, calendar, due: null, closedToo: true)!;
        Assert.AreEqual(At(saturday.AddDays(1), 0), toTheEnd.DueAt, "the end of the working day on a closed day: the day's end");
        var late = On(new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "23:30", [DayOfWeek.Monday]), Monday, calendar)!;
        Assert.AreEqual(At(Monday.AddDays(1), 0, 30), late.WindowEndsAt, "the window never ends before the deadline");
    }

    [TestMethod]
    public void Weekly_monthly_the_last_and_the_first_working_day()
    {
        var calendar = Calendar(new Holiday(new DateOnly(2026, 6, 1), "Whit Monday", []));
        var walk = new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday]);
        Assert.AreEqual(At(Monday, 10), On(walk, Monday, calendar)!.OpensAt);
        Assert.IsNull(On(walk, Monday.AddDays(3), calendar));

        var fifteenth = new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "09:00", null, 15);
        Assert.IsNotNull(On(fifteenth, new DateOnly(2026, 4, 15), calendar));
        Assert.IsNull(On(fifteenth, new DateOnly(2026, 4, 14), calendar));
        Assert.IsTrue(On(fifteenth, new DateOnly(2026, 2, 15), calendar)!.Closed, "a Sunday");

        var last = new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "09:00", null, -1);
        Assert.IsNull(On(last, new DateOnly(2027, 2, 26), calendar));
        Assert.IsNull(On(last, new DateOnly(2027, 2, 27), calendar));
        Assert.IsNotNull(On(last, new DateOnly(2027, 2, 28), calendar), "February's last");
        Assert.IsNotNull(On(last, new DateOnly(2026, 3, 31), calendar));

        // The first working day: 1 August 2026 is a Saturday, so Monday the 3rd; 1 June is a holiday, so Tuesday the 2nd.
        var first = new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "08:00", null, 0);
        Assert.IsNull(On(first, new DateOnly(2026, 8, 1), calendar));
        Assert.AreEqual(At(new DateOnly(2026, 8, 3), 8), On(first, new DateOnly(2026, 8, 3), calendar)!.OpensAt);
        Assert.IsNull(On(first, new DateOnly(2026, 6, 1), calendar));
        Assert.IsNotNull(On(first, new DateOnly(2026, 6, 2), calendar));
        Assert.IsNull(On(first, new DateOnly(2026, 6, 3), calendar));
        Assert.IsNull(On(ChecklistSchedule.WhenNeeded, Monday, calendar));
    }

    [TestMethod]
    public void Daylight_saving_changes_keep_the_wall_clock()
    {
        var zone = Clock.TimeZone;
        Clock.TimeZone = Clock.FromName("Europe/Zurich");
        try
        {
            // Every day open, 08:00 to 17:00, so the Sundays of the changes have a working day too.
            var calendar = new WorkingCalendar(Enum.GetValues<DayOfWeek>().Select(d => new DayHours(d, [new HoursPeriod("08:00", "17:00")])), []);
            var start = new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart);
            var spring = new DateOnly(2027, 3, 28);
            Assert.AreEqual(new DateTime(2027, 3, 27, 7, 0, 0, DateTimeKind.Utc), On(start, spring.AddDays(-1), calendar)!.OpensAt);
            var changed = On(start, spring, calendar)!;
            Assert.AreEqual(new DateTime(2027, 3, 28, 6, 0, 0, DateTimeKind.Utc), changed.OpensAt, "08:00 summer time");
            Assert.AreEqual(TimeSpan.FromHours(23), changed.WindowEndsAt - new DateTime(2027, 3, 27, 23, 0, 0, DateTimeKind.Utc), "a 23-hour day");
            // 02:30 doesn't exist that night: an hour later.
            var gap = On(new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "02:30", [DayOfWeek.Sunday]), spring, calendar, closedToo: true)!;
            Assert.AreEqual(new DateTime(2027, 3, 28, 1, 30, 0, DateTimeKind.Utc), gap.OpensAt);
            var autumn = new DateOnly(2026, 10, 25);
            var back = On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), autumn, calendar, due: null)!;
            Assert.AreEqual((new DateTime(2026, 10, 25, 15, 0, 0, DateTimeKind.Utc), new DateTime(2026, 10, 25, 16, 0, 0, DateTimeKind.Utc)),
                (back.OpensAt, back.DueAt), "16:00 and 17:00 winter time");
            Assert.AreEqual(new DateTime(2026, 10, 24, 14, 0, 0, DateTimeKind.Utc), On(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60), autumn.AddDays(-1),
                calendar, due: null)!.OpensAt, "the day before, summer time");
        }
        finally
        {
            Clock.TimeZone = zone;
        }
    }

    [TestMethod]
    public void The_next_occurrence_skips_closed_days_and_ended_windows()
    {
        var calendar = Calendar();
        var friday = Monday.AddDays(4);
        var next = ChecklistTimes.Next(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), At(friday, 23, 59), calendar, 60, false)!;
        Assert.AreEqual(friday, next.Date, "Friday's window is still open");
        next = ChecklistTimes.Next(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), At(friday.AddDays(1), 9), calendar, 60, false)!;
        Assert.AreEqual(Monday.AddDays(7), next.Date, "over the weekend");
    }

    [TestMethod]
    public void Schedules_are_checked_and_written_in_words()
    {
        var v = new ApiValidator();
        ChecklistTimes.Validate(new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "25:00", []), v);
        ChecklistTimes.Validate(new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday, DayOfWeek.Friday]), v, "weekly");
        ChecklistTimes.Validate(new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "10:00", null, 29), v, "monthly");
        ChecklistTimes.Validate(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, -5), v, "end");
        var e = Assert.ThrowsExactly<ApiException>(v.ThrowIfInvalid);
        var fields = e.Errors!.Keys.ToList();
        CollectionAssert.AreEquivalent(new[] { "schedule.time", "schedule.weekdays", "weekly.weekdays", "monthly.dayOfMonth", "end.offsetMinutes" }, fields);

        Assert.AreEqual("Start of the working day", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart)));
        Assert.AreEqual("60 min before the end of the working day", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, 60)));
        Assert.AreEqual("13:00 on Mon–Fri", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "13:00",
            [DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday])));
        Assert.AreEqual("Mon, Wed, Sat, Sun", ChecklistTimes.Days([DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Saturday]));
        Assert.AreEqual("every day", ChecklistTimes.Days(Enum.GetValues<DayOfWeek>()));
        Assert.AreEqual("Mondays at 10:00", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday])));
        Assert.AreEqual("The first working day of the month at 09:00", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "09:00", null, 0)));
        Assert.AreEqual("The last day of the month at 09:00", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "09:00", null, -1)));
        Assert.AreEqual("The 22nd of the month at 09:00", ChecklistTimes.Text(new ChecklistSchedule(ChecklistScheduleKind.Monthly, 0, "09:00", null, 22)));
        Assert.AreEqual("When needed", ChecklistTimes.Text(ChecklistSchedule.WhenNeeded));
        Assert.AreEqual(ChecklistScheduleKind.WhenNeeded, ChecklistSchedule.Parse("{broken").Kind, "a broken row makes no runs");
        var round = new ChecklistSchedule(ChecklistScheduleKind.AtTime, 0, "13:00", [DayOfWeek.Monday]);
        Assert.AreEqual("{\"kind\":\"AtTime\",\"offsetMinutes\":0,\"time\":\"13:00\",\"weekdays\":[\"Monday\"]}", round.ToJson());
        Assert.AreEqual(round.Time, ChecklistSchedule.Parse(round.ToJson()).Time);
        var settings = ChecklistSettings.Parse("""{"dueAfterMinutes":60,"remindBeforeMinutes":15,"escalateAfterMinutes":30,"alertLevel":"Warning","sensorHostId":null}""");
        Assert.AreEqual(new ChecklistSettings(), settings, "the migration's row");
        StringAssert.Contains(settings.ToJson(), "\"sensorHostId\":null");
    }

    [TestMethod]
    public void A_reminders_time_waits_for_working_hours_unless_also_on_closed_days()
    {
        var calendar = Calendar();
        var a = new ChecklistAssignmentEntity();
        Assert.AreEqual(At(Monday, 9), ChecklistScheduler.Effective(At(Monday, 9), a, calendar));
        Assert.AreEqual(At(Monday, 13), ChecklistScheduler.Effective(At(Monday, 12, 20), a, calendar), "the lunch break");
        Assert.AreEqual(At(Monday, 17, 30), ChecklistScheduler.Effective(At(Monday, 17, 30), a, calendar), "at the end of the day: still in it");
        Assert.AreEqual(At(Monday.AddDays(7), 7, 30), ChecklistScheduler.Effective(At(Monday.AddDays(4), 18), a, calendar), "Friday evening: Monday");
        a.AlsoOnClosedDays = true;
        Assert.AreEqual(At(Monday.AddDays(5), 13), ChecklistScheduler.Effective(At(Monday.AddDays(5), 13), a, calendar));
    }

    private static ChecklistRunEntity Run(ChecklistRunState state, int day, bool late = false) => new()
    {
        Id = Guid.NewGuid(), State = state, Late = late, OccurrenceDate = Monday.AddDays(day), OpensAt = At(Monday.AddDays(day), 8), DueAt = At(Monday.AddDays(day), 9),
        CreatedAt = At(Monday.AddDays(day), 0), AssigneeName = "Anna", CompletedByName = state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems ? "Anna" : null,
        CompletedAt = state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems ? At(Monday.AddDays(day), 8, 40) : null,
    };

    [TestMethod]
    public void The_sensors_codes_with_their_twins_by_level()
    {
        var now = At(Monday.AddDays(2), 8, 30);
        int Code(ChecklistAlertLevel level, params ChecklistRunEntity[] runs) => ChecklistSensors.State(level, "Morning check · Morning", runs, now).Code;
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, Code(ChecklistAlertLevel.Warning), "nothing due yet");
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.Done, 1)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_PROBLEM_WARNING, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.DoneWithProblems, 1)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_PROBLEM, Code(ChecklistAlertLevel.Failure, Run(ChecklistRunState.DoneWithProblems, 1)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED_WARNING, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.Missed, 1)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED, Code(ChecklistAlertLevel.Failure, Run(ChecklistRunState.Missed, 1)));
        // Today's run open, not yet due: yesterday's state stands, until it is past its deadline.
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_MISSED_WARNING, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.Missed, 1), Run(ChecklistRunState.Open, 2)));
        now = At(Monday.AddDays(2), 9);
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_OVERDUE_WARNING, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.Missed, 1), Run(ChecklistRunState.InProgress, 2)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_OVERDUE, Code(ChecklistAlertLevel.Failure, Run(ChecklistRunState.Open, 2)));
        // Done, completed late: OK again (§16, question 12); skipped and cancelled don't count.
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.Missed, 0), Run(ChecklistRunState.Done, 1, late: true),
            Run(ChecklistRunState.Skipped, 2)));
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_PROBLEM_WARNING, Code(ChecklistAlertLevel.Warning, Run(ChecklistRunState.DoneWithProblems, 0), Run(ChecklistRunState.Cancelled, 1)));
        var problem = Run(ChecklistRunState.DoneWithProblems, 1);
        var state = ChecklistSensors.State(ChecklistAlertLevel.Warning, "Morning check · Morning", [problem], now);
        Assert.AreEqual($"{PNMTStatusCodes.CHECKLIST_PROBLEM_WARNING}:{problem.Id}", state.Key, "written once per run and state");
        StringAssert.StartsWith(state.Message, "Morning check · Morning: done with problems by Anna at ");
    }

    [TestMethod]
    public void A_run_reopened_to_put_a_tick_right_raises_no_alarm_and_completing_late_is_late()
    {
        // docs/checklists-plan.md §5.2: reopened (Manage) for a mistaken tick, in progress past its deadline: the run before it stands.
        var now = At(Monday.AddDays(2), 10);
        var reopened = Run(ChecklistRunState.InProgress, 2);
        reopened.ReopenedAt = At(Monday.AddDays(2), 9, 30);
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_DONE, ChecklistSensors.State(ChecklistAlertLevel.Warning, "Morning", [Run(ChecklistRunState.Done, 1), reopened], now).Code);
        Assert.AreEqual(PNMTStatusCodes.CHECKLIST_OVERDUE_WARNING, ChecklistSensors.State(ChecklistAlertLevel.Warning, "Morning",
            [Run(ChecklistRunState.Done, 1), Run(ChecklistRunState.InProgress, 2)], now).Code, "one never completed is overdue");
        // §5.2, §16 question 12: after the deadline, or once missed, completing is late; the run is done all the same.
        Assert.IsTrue(ChecklistRuns.IsLate(Run(ChecklistRunState.Missed, 2), At(Monday.AddDays(2), 8, 30)), "missed, though before its deadline");
        Assert.IsTrue(ChecklistRuns.IsLate(Run(ChecklistRunState.InProgress, 2), now));
        Assert.IsFalse(ChecklistRuns.IsLate(Run(ChecklistRunState.InProgress, 2), At(Monday.AddDays(2), 9)), "at its deadline: on time");
    }
}
