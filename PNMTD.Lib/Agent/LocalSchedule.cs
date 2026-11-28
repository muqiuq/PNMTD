using System.Globalization;

namespace PNMTD.Lib.Agent;

/// <summary>
/// Local times on a server (docs/fix-run1-plan.md §7.2; taken out of the OS updates' daily slot, docs/linux-os-updates-plan.md §4.2):
/// a day's wall-clock time as an instant across daylight saving time, and the next of a set of times on a set of days. Shared by the
/// agents, which decide when they reboot, and PNMTD, which says when that is.
/// </summary>
public static class LocalSchedule
{
    /// <summary>The days as config.yaml and remote-policy.json name them, in <see cref="DayOfWeek"/>'s order.</summary>
    public static readonly IReadOnlyList<string> DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    /// <summary>The days in the order people read them, Monday first.</summary>
    public static readonly IReadOnlyList<DayOfWeek> Week =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary><c>04:00</c> or <c>4:00</c>, from 00:00 to 23:59.</summary>
    public static bool TryParseTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static string Text(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary><c>sat</c>, <c>Sat</c>, <c>saturday</c>: a day; null for anything else.</summary>
    public static DayOfWeek? ParseDay(string? text)
    {
        var name = text?.Trim().ToLowerInvariant() ?? "";
        var index = name.Length < 3 ? -1 : DayNames.ToList().IndexOf(name[..3]);
        if (index < 0)
        {
            return null;
        }
        var day = (DayOfWeek)index;
        return name.Length == 3 || day.ToString().Equals(name, StringComparison.OrdinalIgnoreCase) ? day : null;
    }

    public static string DayName(DayOfWeek day) => DayNames[(int)day];

    /// <summary>
    /// A day's wall-clock time in <paramref name="zone"/>, with its offset then. A time that a DST switch skips moves an hour on; one it
    /// repeats is taken as the standard time's (the later one), as the OS updates' slot always did.
    /// </summary>
    public static DateTimeOffset At(DateOnly day, TimeOnly time, TimeZoneInfo zone) => At(day.ToDateTime(time), zone);

    /// <inheritdoc cref="At(DateOnly, TimeOnly, TimeZoneInfo)"/>
    public static DateTimeOffset At(DateTime local, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            unspecified = unspecified.AddHours(1);
        }
        return new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified));
    }

    /// <summary>
    /// The first of <paramref name="times"/> at or after <paramref name="now"/>, on one of <paramref name="days"/> (empty: every day),
    /// in <paramref name="zone"/>, with the zone's offset then. Null without a time.
    /// </summary>
    public static DateTimeOffset? Next(IReadOnlyCollection<TimeOnly> times, IReadOnlyCollection<DayOfWeek> days, DateTimeOffset now, TimeZoneInfo zone)
    {
        if (times.Count == 0)
        {
            return null;
        }
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        // Eight days: today's times may all have passed, and the only allowed day may be today's weekday.
        for (var offset = 0; offset <= 7; offset++)
        {
            var day = today.AddDays(offset);
            if (days.Count > 0 && !days.Contains(day.DayOfWeek))
            {
                continue;
            }
            var next = times.Select(t => At(day, t, zone)).Where(at => at >= now).Order().Cast<DateTimeOffset?>().FirstOrDefault();
            if (next is not null)
            {
                return next;
            }
        }
        return null;
    }

    /// <summary>"at 04:00", "at 04:00 and 22:30 on sat and sun": the times and days as a person reads them.</summary>
    public static string Describe(IReadOnlyCollection<TimeOnly> times, IReadOnlyCollection<DayOfWeek> days)
    {
        var at = times.Count == 0 ? "at no time" : "at " + And(times.Order().Select(Text).ToList());
        return days.Count == 0 || days.Count == 7 ? $"{at}, every day" : $"{at} on {And(Week.Where(days.Contains).Select(DayName).ToList())}";
    }

    private static string And(IReadOnlyList<string> items) => items.Count <= 1 ? string.Join("", items) : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
