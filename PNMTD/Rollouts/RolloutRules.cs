using System.Globalization;
using System.Text.Json;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Rollouts;

/// <summary>
/// The rules of a rollout (docs/fix-run1-plan.md §8.4.1, §8.4.2), shared by the preview, the worker and the page: the options read, checked and
/// worded; the waves (the canary, then waves of N or N %); the window in a server's local time, across midnight too; the failures that halt it;
/// and the estimate.
/// </summary>
public static class RolloutRules
{
    /// <summary>At most this many servers in one rollout.</summary>
    public const int MaxServers = 2000;

    /// <summary>A gap in the heartbeats (they come every 60 s) this long breaks <i>Stable</i>.</summary>
    public static readonly TimeSpan HeartbeatGap = TimeSpan.FromMinutes(3);

    /// <summary>An assigned diagnostics set's result is waited for this long.</summary>
    public static readonly TimeSpan DiagnosticsWithin = TimeSpan.FromMinutes(10);

    /// <summary>The estimate's time for one server's update, before its stable period.</summary>
    private static readonly int AgentMinutes = 2, ListsMinutes = 2, UpgradeMinutes = 15;

    public static RolloutOptions ReadOptions(string? json, RolloutKind kind)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? RolloutOptions.Defaults(kind) : JsonSerializer.Deserialize<RolloutOptions>(json, AgentJson.Options) ?? RolloutOptions.Defaults(kind);
        }
        catch (JsonException)
        {
            return RolloutOptions.Defaults(kind);
        }
    }

    public static RolloutServers ReadServers(string? json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? new RolloutServers() : JsonSerializer.Deserialize<RolloutServers>(json, AgentJson.Options) ?? new RolloutServers();
        }
        catch (JsonException)
        {
            return new RolloutServers();
        }
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, AgentJson.Options);

    /// <summary>The options as the worker reads them: bounded, the OS updates' own only for OS updates.</summary>
    public static void Validate(RolloutKind kind, RolloutOptions o, ApiValidator v, string prefix = "options.")
    {
        v.Check(Enum.IsDefined(o.Order), prefix + "order", "One of the orders.")
            .Check(o.Canary is >= 0 and <= 100, prefix + "canary", "From 0 (no canary) to 100 servers.")
            .Check(o.WavePercent ? o.WaveSize is >= 1 and <= 100 : o.WaveSize is >= 1 and <= MaxServers, prefix + "waveSize", "From 1 server, or from 1 to 100 %.")
            .Check(o.Concurrency is >= 1 and <= 50, prefix + "concurrency", "From 1 to 50 servers at the same time.")
            .Check(o.PauseMinutes is >= 0 and <= 24 * 60, prefix + "pauseMinutes", "From 0 to 1440 minutes between waves.")
            .Check(o.BackMinutes is >= 1 and <= 24 * 60, prefix + "backMinutes", "From 1 to 1440 minutes.")
            .Check(o.StableMinutes is >= 0 and <= 24 * 60, prefix + "stableMinutes", "From 0 to 1440 minutes.")
            .Check(Enum.IsDefined(o.Reboot), prefix + "reboot", "One of the reboot choices.")
            .Check(o.StopAfterPercent ? o.StopAfter is >= 1 and <= 100 : o.StopAfter is >= 1 and <= MaxServers, prefix + "stopAfter", "From 1 failed server, or from 1 to 100 %.")
            .Check(Enum.IsDefined(o.OnFailure), prefix + "onFailure", "Pause, or go on.")
            .Check(Enum.IsDefined(o.Offline), prefix + "offline", "One of the choices for offline servers.")
            .Check(o.OfflineHours is >= 1 and <= 7 * 24, prefix + "offlineHours", "From 1 to 168 hours.")
            .Check(o.QuietMinutes is >= 1 and <= 24 * 60, prefix + "quietMinutes", "From 1 to 1440 minutes.")
            .Check(Enum.IsDefined(o.Mode), prefix + "mode", "Upgrade or full upgrade.");
        if (o.Window is { } w)
        {
            v.Check(LocalSchedule.TryParseTime(w.From, out _), prefix + "window.from", "A time, HH:mm.")
                .Check(LocalSchedule.TryParseTime(w.To, out _), prefix + "window.to", "A time, HH:mm.")
                .Check((w.Days ?? []).All(d => LocalSchedule.ParseDay(d) is not null), prefix + "window.days", "mon, tue, wed, thu, fri, sat, sun.");
        }
        v.Check(Enum.IsDefined(kind), "kind", "AgentUpdate or OsUpdate.");
    }

    /// <summary>The options bounded to the kind: what only OS updates have is off for agent updates.</summary>
    public static RolloutOptions ForKind(RolloutKind kind, RolloutOptions o) => kind == RolloutKind.AgentUpdate
        ? o with { OnlyWhenNeeded = false, ServicesCheck = false, WarningsFail = false, IncludeRemovals = false, ListsFirst = false, Mode = OsUpgradeMode.Upgrade }
        : o;

    public static string KindText(RolloutKind kind) => kind == RolloutKind.AgentUpdate ? "agent update" : "OS update";

    public static string ModeText(OsUpgradeMode mode) => mode == OsUpgradeMode.FullUpgrade ? "full upgrade" : "upgrade";

    // --- waves (§8.4.1) ---------------------------------------------------------------------------------------------------------

    public static int WaveSizeOf(RolloutOptions o, int servers) =>
        o.WavePercent ? Math.Max(1, (int)Math.Ceiling(servers * o.WaveSize / 100.0)) : Math.Max(1, o.WaveSize);

    /// <summary>The wave of the server at <paramref name="index"/> (from 0) of <paramref name="servers"/>: 1 is the first, the canary's when there is one.</summary>
    public static int WaveOf(RolloutOptions o, int index, int servers)
    {
        var canary = Math.Min(o.Canary, servers);
        if (index < canary)
        {
            return 1;
        }
        return (canary > 0 ? 2 : 1) + (index - canary) / WaveSizeOf(o, Math.Max(0, servers - canary));
    }

    public static string WaveLabel(RolloutOptions o, int wave) => o.Canary > 0 && wave == 1 ? "Canary" : $"Wave {wave}";

    // --- the window, in the server's local time (§8.4.1) -----------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="local"/> (the server's wall-clock time) is in the window: from <c>From</c> up to <c>To</c>; <c>To</c> at or before
    /// <c>From</c> runs across midnight (22:00 to 04:00), and the days are those the window starts on. No window: always.
    /// </summary>
    public static bool InWindow(RolloutWindow? window, DateTime local)
    {
        if (window is null)
        {
            return true;
        }
        if (!LocalSchedule.TryParseTime(window.From, out var from) || !LocalSchedule.TryParseTime(window.To, out var to))
        {
            return true;
        }
        var days = (window.Days ?? []).Select(LocalSchedule.ParseDay).Where(d => d is not null).Select(d => d!.Value).ToHashSet();
        bool On(DateTime day) => days.Count == 0 || days.Contains(day.DayOfWeek);
        var time = TimeOnly.FromDateTime(local);
        if (from < to)
        {
            return time >= from && time < to && On(local);
        }
        if (from == to)
        {
            return On(local);
        }
        // Across midnight: the evening part belongs to its own day, the morning part to the day before.
        return (time >= from && On(local)) || (time < to && On(local.AddDays(-1)));
    }

    /// <summary>"22:00–04:00, sat and sun", "any time".</summary>
    public static string WindowText(RolloutWindow? window) => window is null ? "any time"
        : $"{window.From}–{window.To}" + ((window.Days?.Count ?? 0) is 0 or 7 ? "" : ", " + string.Join(" and ", window.Days!));

    // --- problems (§8.4.1) ----------------------------------------------------------------------------------------------------------

    /// <summary>Whether <paramref name="failures"/> (since the start or the last resume) reach <c>Stop after</c>: N servers, or N % of those done or failed.</summary>
    public static bool Reached(RolloutOptions o, int failures, int finished) =>
        failures > 0 && (o.StopAfterPercent ? failures * 100 >= o.StopAfter * Math.Max(1, finished) : failures >= o.StopAfter);

    // --- the estimate (§8.4.3) ------------------------------------------------------------------------------------------------------

    /// <summary>One server's update and its stable period, in minutes, as the estimate counts it.</summary>
    public static int ServerMinutes(RolloutKind kind, RolloutOptions o) =>
        (kind == RolloutKind.AgentUpdate ? AgentMinutes : (o.ListsFirst ? ListsMinutes : 0) + UpgradeMinutes) + o.StableMinutes;

    /// <summary>The waves' servers in turn, <c>At the same time</c> at once, with the pause between waves; without a window or offline servers.</summary>
    public static int EstimateMinutes(RolloutKind kind, RolloutOptions o, IEnumerable<int> waveSizes)
    {
        var sizes = waveSizes.Where(s => s > 0).ToList();
        var each = ServerMinutes(kind, o);
        return sizes.Sum(s => (int)Math.Ceiling(s / (double)Math.Max(1, o.Concurrency)) * each) + Math.Max(0, sizes.Count - 1) * o.PauseMinutes;
    }

    /// <summary>"in 2 h 10 min" for the timeline.</summary>
    public static string Minutes(int minutes) => minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h{(minutes % 60 > 0 ? $" {minutes % 60} min" : "")}";

    /// <summary>A failure's kind for the state check: a success, a warning, a failure (§3.1).</summary>
    public static int Severity(int code) => (int)StatusCodeRules.KindOf(code);

    public static string At(DateTime utc) => Clock.ToLocal(utc).ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>
/// A server's local time (docs/fix-run1-plan.md §8.4.1: the window "in each server's local time, as reboots"): the zone its system section reports
/// (<c>timedatectl</c>'s on Linux, Windows' own id; .NET reads both), else the offset of the times the agent computes itself (the next reboot,
/// the pending one), else PNMT's own zone (<c>TZ</c>).
/// </summary>
public static class ServerClock
{
    /// <summary>The part of either platform's system section that names the zone.</summary>
    private sealed record SystemTime(TimePart? Time);

    private sealed record TimePart(string? TimeZone);

    public sealed record Zone(TimeZoneInfo Info, string Name, string Source);

    public static async Task<Zone> OfAsync(Data.PnmtdDbContext db, AgentEntity agent, CancellationToken ct)
    {
        var section = await Agents.AgentSections.ReadAsync<SystemTime>(db, agent.SensorId, SectionNames.System, ct);
        var heartbeat = string.IsNullOrEmpty(agent.Heartbeat) ? null : Read(agent.Heartbeat);
        return Resolve(section?.Time?.TimeZone, heartbeat?.NextRebootAt ?? heartbeat?.PendingReboot?.At);
    }

    public static Zone Resolve(string? reported, DateTimeOffset? agentTime)
    {
        if (Find(reported) is { } zone)
        {
            return new Zone(zone, reported!.Trim(), "the server's");
        }
        if (agentTime is { } at)
        {
            var offset = at.Offset;
            var name = $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
            return new Zone(TimeZoneInfo.CreateCustomTimeZone(name, offset, name, name), name, "the agent's offset");
        }
        return new Zone(Clock.TimeZone, Clock.TimeZone.Id, "PNMT's");
    }

    public static DateTime LocalNow(Zone zone, DateTime utcNow) => TimeZoneInfo.ConvertTimeFromUtc(Clock.AsUtc(utcNow), zone.Info);

    private static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id.Trim().TrimStart(':'));
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.TryConvertWindowsIdToIanaId(id.Trim(), out var iana) && iana is not null ? Find(iana) : null;
        }
    }

    private static Heartbeat? Read(string json)
    {
        try
        {
            return AgentJson.Deserialize<Heartbeat>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
