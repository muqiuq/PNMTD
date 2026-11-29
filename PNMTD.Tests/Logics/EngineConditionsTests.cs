using PNMTD.Cookie;
using PNMTD.Lib.Helper;
using PNMTD.Logics;

namespace PNMTD.Tests.Logics;

/// <summary>
/// The time condition (docs/logic-plan.md §4.2, §15), pure, in Europe/Zurich whatever the run's zone: working hours and closed days from a
/// <see cref="WorkingCalendar"/>, and weekdays with a from–to on the wall clock across both DST changes, over midnight too.
/// </summary>
[TestClass]
public sealed class EngineConditionsTests
{
    private static TimeZoneInfo saved = null!;

    [ClassInitialize]
    public static void Zone(TestContext _)
    {
        saved = Clock.TimeZone;
        Clock.TimeZone = Clock.FromName("Europe/Zurich");
    }

    [ClassCleanup]
    public static void Restore() => Clock.TimeZone = saved;

    /// <summary>Monday to Friday 08:00–17:00; 24 December 2026 (a Thursday) closed, 31 December 08:00–12:00.</summary>
    private static readonly WorkingCalendar Calendar = new(WorkingCalendar.DefaultWeek,
    [
        new Holiday(new DateOnly(2026, 12, 24), "Christmas Eve", []),
        new Holiday(new DateOnly(2026, 12, 31), "New Year's Eve", [new HoursPeriod("08:00", "12:00")]),
    ]);

    private static DateTime Local(int year, int month, int day, int hour, int minute = 0) => Clock.ToUtc(new DateTime(year, month, day, hour, minute, 0));

    private static bool Holds(LogicCondition c, DateTime utc) => LogicConditions.Time(c, Calendar, utc).Ok;

    private static LogicCondition When(LogicTimeWhen when) => new() { Kind = LogicConditionKind.Time, When = when };

    private static LogicCondition Window(string from, string to, params DayOfWeek[] days) =>
        new() { Kind = LogicConditionKind.Time, When = LogicTimeWhen.Window, From = from, To = to, Weekdays = days };

    [TestMethod]
    public void WorkingHoursAndClosedDays()
    {
        var tuesdayMorning = Local(2026, 12, 1, 9);
        var tuesdayNight = Local(2026, 12, 1, 22);
        var saturday = Local(2026, 12, 5, 10);
        var christmasEve = Local(2026, 12, 24, 10);
        var newYearsEveAfternoon = Local(2026, 12, 31, 14);

        Assert.IsTrue(Holds(When(LogicTimeWhen.WorkingHours), tuesdayMorning));
        Assert.IsFalse(Holds(When(LogicTimeWhen.WorkingHours), tuesdayNight));
        Assert.IsTrue(Holds(When(LogicTimeWhen.OutsideWorkingHours), tuesdayNight));
        Assert.IsFalse(Holds(When(LogicTimeWhen.WorkingHours), saturday));
        Assert.IsFalse(Holds(When(LogicTimeWhen.WorkingHours), christmasEve), "a holiday without hours");
        Assert.IsFalse(Holds(When(LogicTimeWhen.WorkingHours), newYearsEveAfternoon), "the holiday's hours replace the weekday's");
        Assert.IsTrue(Holds(When(LogicTimeWhen.WorkingHours), Local(2026, 12, 31, 11)));

        Assert.IsTrue(Holds(When(LogicTimeWhen.WorkingDay), tuesdayNight), "a working day, at night too");
        Assert.IsFalse(Holds(When(LogicTimeWhen.ClosedDay), tuesdayNight));
        Assert.IsTrue(Holds(When(LogicTimeWhen.ClosedDay), saturday));
        Assert.IsTrue(Holds(When(LogicTimeWhen.ClosedDay), christmasEve), "U9: a closed day");
        Assert.IsTrue(Holds(When(LogicTimeWhen.WorkingDay), newYearsEveAfternoon), "short hours are still a working day");
        Assert.AreEqual("Thu 24 Dec is a closed day.", LogicConditions.Time(When(LogicTimeWhen.ClosedDay), Calendar, christmasEve).Why);
    }

    [TestMethod]
    public void NoHoursAtAllIsAlwaysOpen()
    {
        var open = new WorkingCalendar([], []);
        Assert.IsTrue(LogicConditions.Time(When(LogicTimeWhen.WorkingHours), open, Local(2026, 12, 6, 3)).Ok);
        Assert.IsFalse(LogicConditions.Time(When(LogicTimeWhen.ClosedDay), open, Local(2026, 12, 6, 3)).Ok);
    }

    [TestMethod]
    public void AWindowKeepsTheWallClockAcrossDst()
    {
        var weekdays = Window("08:00", "17:00", DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday);
        // Spring forward on Sunday 29 March 2026, fall back on Sunday 25 October 2026: 08:00 local is 07:00 UTC in winter, 06:00 in summer.
        var fridayBefore = new DateTime(2026, 3, 27, 7, 0, 0, DateTimeKind.Utc);
        var mondayAfter = new DateTime(2026, 3, 30, 6, 0, 0, DateTimeKind.Utc);
        Assert.IsTrue(LogicConditions.Time(weekdays, Calendar, fridayBefore).Ok, "08:00 in winter");
        Assert.IsTrue(LogicConditions.Time(weekdays, Calendar, mondayAfter).Ok, "08:00 in summer is 06:00 UTC");
        Assert.IsFalse(LogicConditions.Time(weekdays, Calendar, mondayAfter.AddMinutes(-1)).Ok, "07:59 in summer");
        Assert.IsFalse(LogicConditions.Time(weekdays, Calendar, new DateTime(2026, 3, 30, 15, 0, 0, DateTimeKind.Utc)).Ok, "17:00 in summer: the end is out");
        Assert.IsTrue(LogicConditions.Time(weekdays, Calendar, new DateTime(2026, 10, 26, 7, 0, 0, DateTimeKind.Utc)).Ok, "Monday 08:00 after the fall back");
        Assert.IsFalse(LogicConditions.Time(weekdays, Calendar, new DateTime(2026, 10, 26, 6, 30, 0, DateTimeKind.Utc)).Ok, "07:30 after the fall back");
        Assert.AreEqual("Mon 08:00 is within Mon, Tue, Wed, Thu, Fri 08:00–17:00.", LogicConditions.Time(weekdays, Calendar, mondayAfter).Why);

        // The night of the change: 02:00–03:00 doesn't exist in spring, 02:00–03:00 comes twice in autumn.
        var night = Window("01:30", "03:30", DayOfWeek.Sunday);
        Assert.IsTrue(LogicConditions.Time(night, Calendar, new DateTime(2026, 3, 29, 1, 15, 0, DateTimeKind.Utc)).Ok, "03:15 summer time");
        Assert.IsFalse(LogicConditions.Time(night, Calendar, new DateTime(2026, 3, 29, 1, 45, 0, DateTimeKind.Utc)).Ok, "03:45 summer time");
        Assert.IsTrue(LogicConditions.Time(night, Calendar, new DateTime(2026, 10, 25, 0, 30, 0, DateTimeKind.Utc)).Ok, "02:30 the first time");
        Assert.IsTrue(LogicConditions.Time(night, Calendar, new DateTime(2026, 10, 25, 1, 30, 0, DateTimeKind.Utc)).Ok, "02:30 the second time");
        Assert.IsFalse(LogicConditions.Time(night, Calendar, new DateTime(2026, 10, 25, 2, 45, 0, DateTimeKind.Utc)).Ok, "03:45 winter time");
    }

    [TestMethod]
    public void AWindowOverMidnightBelongsToTheDayItStarts()
    {
        var friday = Window("22:00", "06:00", DayOfWeek.Friday);
        Assert.IsTrue(Holds(friday, Local(2026, 12, 4, 23)), "Friday 23:00");
        Assert.IsTrue(Holds(friday, Local(2026, 12, 5, 3)), "Saturday 03:00: Friday's night");
        Assert.IsFalse(Holds(friday, Local(2026, 12, 5, 6)), "Saturday 06:00: over");
        Assert.IsFalse(Holds(friday, Local(2026, 12, 4, 3)), "Friday 03:00 is Thursday's night");
        Assert.IsFalse(Holds(friday, Local(2026, 12, 5, 23)), "Saturday 23:00");

        var everyDay = Window("00:00", "24:00");
        Assert.IsTrue(Holds(everyDay, Local(2026, 12, 6, 23, 59)), "no weekdays: every day, the whole day");
        Assert.IsFalse(Holds(Window("x", "y"), Local(2026, 12, 6, 12)), "unreadable");
    }
}
