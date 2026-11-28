using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;

namespace PNMTD.Mikrotik;

/// <summary>
/// Login warnings on routers (docs/fix-run1-plan.md §6.2): the logins a poll newly stored (<see cref="Cookie.Access.RouterLoginStore"/>),
/// by the router's settings (successful, failed, the ways, except accounts and source networks), raise one alarm per outcome, account
/// and source (444/944) that ends only when acknowledged. PNMT's own logins never count (<see cref="RouterOwnLogins"/>): the poll's
/// <c>pnmt</c> and the admin jobs. Neither does the first read of a router's log, which is history, nor a login older than a day
/// (or two poll intervals, for a router polled daily).
/// Independent of Cookie's access watch, as on servers (§5.4). The poll writes the condition right after (<see cref="RouterConditions"/>).
/// </summary>
public static class RouterLoginAlarms
{
    /// <summary>A login older than this when it is read (a router that was unreachable for long) raises nothing, as on servers.</summary>
    public static readonly TimeSpan LateAfter = Cookie.Access.AccessWatch.LateAfter;

    /// <summary>The oldest login that still raises: a day ago, or two poll intervals, since a login shows up to one interval late.</summary>
    public static DateTime Since(DateTime now, int intervalSeconds)
    {
        var twice = RouterPoller.IntervalOf(intervalSeconds) * 2;
        return now - (twice > LateAfter ? twice : LateAfter);
    }

    /// <summary>Whether a login raises by the settings (§6.2), PNMT's own apart; <paramref name="since"/>: <see cref="Since"/>.</summary>
    public static bool Counts(RouterLoginAlarmSettings s, AgentLoginEntity l, DateTime since)
    {
        if (s.Level == AlarmLevel.Off || RouterLoginAlarmSettings.WayOf(l.Kind) is not { } way || !s.Ways.Contains(way))
        {
            return false;
        }
        if (l.Outcome == LogonOutcome.Success ? !s.Successful : !s.Failed)
        {
            return false;
        }
        return !s.ExceptAccounts.Any(a => string.Equals(a, l.User, StringComparison.OrdinalIgnoreCase))
            && !Agents.ServerLoginAlarms.ExceptedSource(s.ExceptNetworks, l.SourceAddress)
            && (l.LastAt ?? l.At) >= since;
    }

    /// <summary>
    /// "admin logged in from 10.0.0.5 via winbox", "3 failed logins for admin from 203.0.113.9 via winbox": RouterOS's own words for
    /// the way. <paramref name="count"/>: the failures this occurrence adds.
    /// </summary>
    public static string Message(AgentLoginEntity l, int count)
    {
        var from = l.SourceAddress is null ? "" : $" from {l.SourceAddress}";
        var via = l.AuthPackage is { Length: > 0 } v ? v : l.Kind.ToString().ToLowerInvariant();
        return l.Outcome == LogonOutcome.Failure
            ? $"{count} failed {(count == 1 ? "login" : "logins")} for {l.User}{from} via {via}"
            : $"{l.User} logged in{from} via {via}";
    }

    /// <summary>One alarm per outcome, account and source (§6.2, as §5.4): a second login by the same person from there adds to it.</summary>
    public static string Key(AgentLoginEntity l) =>
        $"{(l.Outcome == LogonOutcome.Success ? "ok" : "failed")}|{l.User.ToLowerInvariant()}|{l.SourceAddress?.ToLowerInvariant() ?? "local"}";

    /// <summary>
    /// Raises the alarms of a poll's new and grown records (<paramref name="grown"/>: each row with the count it gained), at the router's
    /// level. Nothing on the first read of its log. Not saved; returns how many occurrences raised or refreshed an alarm.
    /// </summary>
    public static async Task<int> RaiseAsync(PnmtdDbContext db, MikrotikRouterEntity router, IReadOnlyList<(AgentLoginEntity Row, int Added)> grown, bool firstRead,
        CancellationToken ct)
    {
        var settings = RouterLoginAlarmSettings.Of(router);
        if (firstRead || settings.Level == AlarmLevel.Off)
        {
            return 0;
        }
        var interval = await db.Sensors.AsNoTracking().Where(x => x.Id == router.SensorId).Select(x => x.Interval).SingleAsync(ct);
        var since = Since(Clock.UtcNow, interval);
        var code = ServerAlarmSettings.CodeAt(PNMTStatusCodes.MIKROTIK_LOGIN, settings.Level);
        var raised = 0;
        foreach (var (row, added) in grown.Where(g => g.Added > 0 && Counts(settings, g.Row, since)).OrderBy(g => g.Row.At))
        {
            if (await RouterOwnLogins.IsOwnAsync(db, router, row.User, row.SourceAddress, row.At, ct))
            {
                continue;
            }
            await SensorAlarmService.RaiseAsync(db, router.SensorId, new AlarmRaise(SensorAlarmKinds.Login, Key(row), settings.Level, code, Message(row, added), added), ct);
            raised++;
        }
        return raised;
    }

    /// <summary>
    /// The router's login setting changed (§6.2, as §5.2): switched off (or the router became <i>WireGuard only</i>) it ends the open
    /// login alarms (<see cref="SensorAlarmEntity.SettingOff"/>); at another level they take its level and code. Not saved. True when an
    /// alarm changed: the condition is written at once.
    /// </summary>
    public static async Task<bool> FollowAsync(PnmtdDbContext db, Guid sensorId, RouterLoginAlarmSettings before, RouterLoginAlarmSettings after, CancellationToken ct)
    {
        if (after.Level == AlarmLevel.Off)
        {
            return (await SensorAlarmService.EndAsync(db, sensorId, SensorAlarmKinds.Login, SensorAlarmEntity.SettingOff, ct)).Count > 0;
        }
        return after.Level != before.Level
            && await SensorAlarmService.RelevelAsync(db, sensorId, SensorAlarmKinds.Login, after.Level,
                ServerAlarmSettings.CodeAt(PNMTStatusCodes.MIKROTIK_LOGIN, after.Level), ct) > 0;
    }
}
