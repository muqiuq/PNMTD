using System.Globalization;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Cookie;
using PNMTD.Lib.Helper;

namespace PNMTD.Checklists;

/// <summary>
/// One occurrence of an assignment (docs/checklists-plan.md §6.2, §6.3): its local date and key, when it opens, its deadline and the end
/// of its window, all UTC. <see cref="Closed"/>: the day is closed and the assignment doesn't run on closed days, so the occurrence is
/// <i>skipped</i>; <see cref="ClosedReason"/> says why.
/// </summary>
public sealed record ChecklistOccurrence(DateOnly Date, string Key, DateTime OpensAt, DateTime DueAt, DateTime WindowEndsAt, bool Closed, string? ClosedReason);

/// <summary>
/// The schedules' arithmetic (docs/checklists-plan.md §6.2), from the availability plan's working hours and holidays in PNMT's time
/// zone. Every schedule has at most one occurrence a day, keyed by its date. Local times a daylight saving change skips are taken an
/// hour later (<see cref="Clock.ToUtc"/>).
/// </summary>
public static class ChecklistTimes
{
    /// <summary>The default offset of <i>End of the working day</i>: an hour before it (§6.2).</summary>
    public const int DefaultEndOffset = 60;

    /// <summary>The occurrence key of a day (§11): its date.</summary>
    public static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// The occurrence on <paramref name="day"/>, or null when the schedule has none that day. A closed day gives a <i>closed</i>
    /// occurrence (skipped) unless <paramref name="alsoOnClosedDays"/> and the schedule has a time of its own; the start or end of the
    /// working day has none on a closed day, whatever the assignment says.
    /// </summary>
    public static ChecklistOccurrence? On(ChecklistSchedule schedule, DateOnly day, WorkingCalendar calendar, int? dueAfterMinutes, bool alsoOnClosedDays,
        Func<DateOnly, string?>? holidayName = null)
    {
        var periods = calendar.PeriodsOn(day);
        var closed = periods.Count == 0;
        string ClosedReason() => holidayName?.Invoke(day) is { Length: > 0 } holiday
            ? $"Closed: {holiday}" : $"Closed: {day.DayOfWeek.ToString()}";
        DateTime? local = null;
        switch (schedule.Kind)
        {
            case ChecklistScheduleKind.WhenNeeded:
                return null;
            case ChecklistScheduleKind.WorkdayStart:
                if (closed)
                {
                    return ClosedOccurrence(day, ClosedReason());
                }
                local = periods[0].From.AddMinutes(Math.Max(0, schedule.OffsetMinutes));
                break;
            case ChecklistScheduleKind.WorkdayEnd:
                if (closed)
                {
                    return ClosedOccurrence(day, ClosedReason());
                }
                var end = periods[^1].To.AddMinutes(-Math.Max(0, schedule.OffsetMinutes));
                local = end < periods[0].From ? periods[0].From : end;
                break;
            case ChecklistScheduleKind.AtTime:
                if (schedule.Weekdays is not { Count: > 0 } days || !days.Contains(day.DayOfWeek) || ParseTime(schedule.Time) is not { } atTime)
                {
                    return null;
                }
                local = day.ToDateTime(atTime);
                break;
            case ChecklistScheduleKind.Weekly:
                if (schedule.Weekdays is not { Count: > 0 } weekly || weekly[0] != day.DayOfWeek || ParseTime(schedule.Time) is not { } weeklyTime)
                {
                    return null;
                }
                local = day.ToDateTime(weeklyTime);
                break;
            case ChecklistScheduleKind.Monthly:
                if (ParseTime(schedule.Time) is not { } monthlyTime || !IsMonthlyDay(schedule.DayOfMonth ?? 1, day, calendar))
                {
                    return null;
                }
                local = day.ToDateTime(monthlyTime);
                break;
        }
        if (local is not { } opensLocal)
        {
            return null;
        }
        if (closed && !alsoOnClosedDays)
        {
            return ClosedOccurrence(day, ClosedReason());
        }
        var opens = Clock.ToUtc(opensLocal);
        var dayEnd = Clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue));
        DateTime due;
        if (dueAfterMinutes is { } minutes)
        {
            due = opens.AddMinutes(Math.Max(1, minutes));
        }
        else
        {
            // The end of the working day: the end of the last period, or the day's end when it opens after it or the day is closed.
            var workEnd = periods.Count > 0 ? Clock.ToUtc(periods[^1].To) : dayEnd;
            due = workEnd > opens ? workEnd : dayEnd;
        }
        // The window (§6.2) ends at the day's end (the next occurrence is never sooner: one a day), never before the deadline.
        var window = due > dayEnd ? due : dayEnd;
        return new ChecklistOccurrence(day, Key(day), opens, due, window, false, null);
    }

    private static ChecklistOccurrence ClosedOccurrence(DateOnly day, string reason)
    {
        var start = Clock.ToUtc(day.ToDateTime(TimeOnly.MinValue));
        var end = Clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue));
        return new ChecklistOccurrence(day, Key(day), start, end, end, true, reason);
    }

    /// <summary>1–28 that day of the month; -1 the month's last day; 0 the month's first working day (§6.2).</summary>
    public static bool IsMonthlyDay(int dayOfMonth, DateOnly day, WorkingCalendar calendar)
    {
        if (dayOfMonth == -1)
        {
            return day.Day == DateTime.DaysInMonth(day.Year, day.Month);
        }
        if (dayOfMonth == 0)
        {
            for (var d = new DateOnly(day.Year, day.Month, 1); d.Month == day.Month; d = d.AddDays(1))
            {
                if (calendar.PeriodsOn(d).Count > 0)
                {
                    return d == day;
                }
            }
            return false;
        }
        return day.Day == dayOfMonth;
    }

    public static TimeOnly? ParseTime(string? time) =>
        TimeOnly.TryParseExact(time ?? "", "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>The next occurrence that isn't closed, opening at or after <paramref name="fromUtc"/>, within <paramref name="days"/> days.</summary>
    public static ChecklistOccurrence? Next(ChecklistSchedule schedule, DateTime fromUtc, WorkingCalendar calendar, int? dueAfterMinutes, bool alsoOnClosedDays,
        int days = 62)
    {
        var day = DateOnly.FromDateTime(Clock.ToLocal(fromUtc));
        for (var i = 0; i < days; i++, day = day.AddDays(1))
        {
            if (On(schedule, day, calendar, dueAfterMinutes, alsoOnClosedDays) is { Closed: false } occurrence && occurrence.WindowEndsAt > fromUtc)
            {
                return occurrence;
            }
        }
        return null;
    }

    /// <summary>
    /// Checks a schedule (§6.2): the kind's time, weekdays and day of the month; offsets of 0 to 720 minutes.
    /// </summary>
    public static void Validate(ChecklistSchedule? schedule, ApiValidator v, string field = "schedule")
    {
        if (schedule is null || !Enum.IsDefined(schedule.Kind))
        {
            v.Add(field, "A schedule: start or end of the working day, at a time, weekly, monthly, or when needed.");
            return;
        }
        v.Check(schedule.OffsetMinutes is >= 0 and <= 720, $"{field}.offsetMinutes", "0 to 720 minutes.");
        var needsTime = schedule.Kind is ChecklistScheduleKind.AtTime or ChecklistScheduleKind.Weekly or ChecklistScheduleKind.Monthly;
        if (needsTime)
        {
            v.Check(ParseTime(schedule.Time) is not null, $"{field}.time", "A time as HH:mm.");
        }
        if (schedule.Kind == ChecklistScheduleKind.AtTime)
        {
            v.Check(schedule.Weekdays is { Count: > 0 } && schedule.Weekdays.All(Enum.IsDefined) && schedule.Weekdays.Distinct().Count() == schedule.Weekdays.Count,
                $"{field}.weekdays", "At least one weekday, each once.");
        }
        if (schedule.Kind == ChecklistScheduleKind.Weekly)
        {
            v.Check(schedule.Weekdays is { Count: 1 } && Enum.IsDefined(schedule.Weekdays[0]), $"{field}.weekdays", "One weekday.");
        }
        if (schedule.Kind == ChecklistScheduleKind.Monthly)
        {
            v.Check(schedule.DayOfMonth is >= -1 and <= 28, $"{field}.dayOfMonth", "A day from 1 to 28, the last (-1), or the first working day (0).");
        }
    }

    /// <summary>
    /// The schedule in words, as the web UI's <c>scheduleText</c> writes it: <i>Start of the working day</i>, <i>60 min before the end of
    /// the working day</i>, <i>13:00 on Mon–Fri</i>, <i>Mondays at 10:00</i>, <i>The first working day of the month at 09:00</i>, <i>When needed</i>.
    /// </summary>
    public static string Text(ChecklistSchedule schedule) => schedule.Kind switch
    {
        ChecklistScheduleKind.WorkdayStart => schedule.OffsetMinutes > 0
            ? $"{schedule.OffsetMinutes} min after the start of the working day" : "Start of the working day",
        ChecklistScheduleKind.WorkdayEnd => schedule.OffsetMinutes > 0
            ? $"{schedule.OffsetMinutes} min before the end of the working day" : "End of the working day",
        ChecklistScheduleKind.AtTime => $"{schedule.Time} on {Days(schedule.Weekdays ?? [])}",
        ChecklistScheduleKind.Weekly => $"{(schedule.Weekdays is { Count: > 0 } w ? w[0].ToString() : "?")}s at {schedule.Time}",
        ChecklistScheduleKind.Monthly => schedule.DayOfMonth switch
        {
            -1 => $"The last day of the month at {schedule.Time}",
            0 => $"The first working day of the month at {schedule.Time}",
            { } d => $"The {Ordinal(d)} of the month at {schedule.Time}",
            null => $"The 1st of the month at {schedule.Time}",
        },
        _ => "When needed",
    };

    private static readonly DayOfWeek[] Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary>"Mon–Fri", "Mon, Wed, Fri", "every day".</summary>
    public static string Days(IReadOnlyList<DayOfWeek> days)
    {
        var set = days.ToHashSet();
        if (set.Count == 7)
        {
            return "every day";
        }
        var ordered = Week.Where(set.Contains).Select(d => Array.IndexOf(Week, d)).ToList();
        var runs = new List<string>();
        for (var i = 0; i < ordered.Count;)
        {
            var j = i;
            while (j + 1 < ordered.Count && ordered[j + 1] == ordered[j] + 1)
            {
                j++;
            }
            runs.Add(j - i >= 2 ? $"{Short(Week[ordered[i]])}–{Short(Week[ordered[j]])}"
                : string.Join(", ", ordered.GetRange(i, j - i + 1).Select(k => Short(Week[k]))));
            i = j + 1;
        }
        return string.Join(", ", runs);
    }

    private static string Short(DayOfWeek d) => d.ToString()[..3];

    private static string Ordinal(int n) => n switch
    {
        1 or 21 => $"{n}st",
        2 or 22 => $"{n}nd",
        3 or 23 => $"{n}rd",
        _ => $"{n}th",
    };
}
