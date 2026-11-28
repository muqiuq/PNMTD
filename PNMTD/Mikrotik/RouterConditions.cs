using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Mikrotik;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Models.Enums;
using PNMTD.Services.Events;

namespace PNMTD.Mikrotik;

/// <summary>A router's condition: its code and message, and whether it is OK (240).</summary>
public sealed record RouterCondition(int Code, string Message, bool Ok = false);

/// <summary>
/// A router's condition (docs/fix-run1-plan.md §6.2, docs/mikrotik-plan.md §5.3), the event that closes each poll: the worst of what
/// holds, in this order.
/// <list type="number">
/// <item>440: unreachable for longer than the grace period.</item>
/// <item>441: access refused, the host key changed, RouterOS below 7.13.</item>
/// <item>442: the last two backups failed.</item>
/// <item>The open failure alarms, newest first; then the open warning alarms (a login, 444/944).</item>
/// <item>240 (OK).</item>
/// </list>
/// The change events (241 to 244) are written before it. The message is the shown alarm's plus "(and 2 more open)", stable from poll
/// to poll, so the dedupe keeps one row. As the <see cref="ISensorConditionWriter"/> of MIKROTIK it writes the condition at once when
/// an alarm is acknowledged or its setting changes, between polls: from what the last poll stored.
/// </summary>
public sealed class RouterConditions : ISensorConditionWriter
{
    public IReadOnlyCollection<SensorType> Types { get; } = [SensorType.MIKROTIK];

    /// <summary>How long polls may fail before 440: the sensor's GracePeriod, or 10 minutes when it is 0 (docs/mikrotik-plan.md §5.2).</summary>
    public static TimeSpan Grace(SensorEntity sensor) =>
        TimeSpan.FromSeconds(sensor.GracePeriod > 0 ? sensor.GracePeriod : RouterPollService.DefaultGracePeriodSeconds);

    /// <summary>
    /// The poll's own problem (440, 441, 442) from what the router row holds after a poll, or null when none holds. Nothing before the
    /// first login: the router waits for its join script.
    /// </summary>
    public static RouterCondition? ProblemOf(MikrotikRouterEntity router, DateTime now)
    {
        if (router.LastSuccessAt is null && router.HostKeyPinnedAt is null)
        {
            return null;
        }
        if (router.LastErrorCode == PNMTStatusCodes.MIKROTIK_UNREACHABLE && router.FailingSince is { } since && router.LastError is { } error
            && now - since >= Grace(router.Sensor))
        {
            return new(PNMTStatusCodes.MIKROTIK_UNREACHABLE,
                router.Mode == MikrotikMode.WireGuardOnly ? $"Unreachable: {error}" : $"Unreachable since {RouterPollService.Time(since, now)}: {error}");
        }
        if (router.LastErrorCode == PNMTStatusCodes.MIKROTIK_ACCESS_DENIED && router.LastError is { } denied)
        {
            // A refused login keeps its words; a changed host key and RouterOS below the floor say what they are.
            return new(PNMTStatusCodes.MIKROTIK_ACCESS_DENIED,
                router.FailingSince is not null && router.PendingHostKeyFingerprint is null ? $"SSH login as {RouterPoll.UserName} refused" : denied);
        }
        if (router.Mode != MikrotikMode.WireGuardOnly && router.BackupFailures >= 2 && router.BackupIntervalHours is not null)
        {
            // It stays until a backup succeeds. Not with the schedule off: a failed "Back up now" says so itself (docs/mikrotik-backup-plan.md §2.3).
            return new(PNMTStatusCodes.MIKROTIK_BACKUP_FAILED, $"Backups failing: {router.LastBackupError}");
        }
        return null;
    }

    /// <summary>
    /// The condition: <paramref name="problem"/> (<see cref="ProblemOf"/>) when there is one, else the open failure alarms, then the
    /// open warning alarms, else 240 with <paramref name="okMessage"/>. Inside the caller's transaction.
    /// </summary>
    public static async Task<RouterCondition> OfAsync(PnmtdDbContext db, Guid sensorId, RouterCondition? problem, string okMessage, CancellationToken ct)
    {
        if (problem is not null)
        {
            return problem;
        }
        var open = await SensorAlarmService.OpenAsync(db, sensorId, ct);
        if (open.FirstOrDefault(a => a.Level == AlarmLevel.Failure) is { } failure)
        {
            return new(failure.Code, SensorAlarmService.Message(open, failure));
        }
        if (open.FirstOrDefault(a => a.Level == AlarmLevel.Warning) is { } warning)
        {
            return new(warning.Code, SensorAlarmService.Message(open, warning));
        }
        return new(PNMTStatusCodes.MIKROTIK_OK, okMessage, Ok: true);
    }

    /// <summary>240's words (§5.3): "RouterOS 7.25.1 (stable) · hAP ax³", plus " · 7.26 available"; "Tunnel up (WireGuard only)".</summary>
    public static string OkMessage(string? version, string? channel, string? model, string? available) =>
        $"RouterOS {version ?? "?"}{(channel is { Length: > 0 } ch ? $" ({ch})" : "")}{(model is { Length: > 0 } m ? $" · {m}" : "")}"
        + (available is null ? "" : $" · {available} available");

    public const string TunnelUp = "Tunnel up (WireGuard only)";

    /// <summary>240's words from what the router row holds, as its last successful poll wrote them.</summary>
    public static string OkMessage(PnmtdDbContext db, MikrotikRouterEntity router) => router.Mode == MikrotikMode.WireGuardOnly
        ? TunnelUp
        : OkMessage(router.Version, router.Channel, router.Model ?? router.BoardName,
            RouterOsVersion.TryParse(router.Version ?? "", out var installed) ? RouterPollService.Available(db, installed, router.Channel) : null);

    /// <summary>
    /// Writes the condition now (§5.6), between polls: an acknowledgement's words first (<see cref="ConditionWrite.Prefix"/>), followed by
    /// what still holds ("; now: …") unless it is OK. Nothing for a disabled router, or one that never answered. Inside the caller's
    /// transaction; the source is the poll's, so the next poll's dedupe compares like with like.
    /// </summary>
    public async Task WriteAsync(PnmtdDbContext db, Guid sensorId, ConditionWrite? write, CancellationToken ct)
    {
        var router = await db.MikrotikRouters.Include(r => r.Sensor).ThenInclude(s => s.Parent).SingleOrDefaultAsync(r => r.SensorId == sensorId, ct);
        if (router is null || !router.Sensor.Enabled || !router.Sensor.Parent.Enabled || router.LastSuccessAt is null && router.HostKeyPinnedAt is null)
        {
            return;
        }
        var condition = await OfAsync(db, sensorId, ProblemOf(router, Clock.UtcNow), OkMessage(db, router), ct);
        if (write?.OnlyIfProblem == true && condition.Ok)
        {
            return;
        }
        var tunnel = router.Mode.UsesWireGuard() && router.WgPeerId is { } peerId
            ? await db.WgPeers.AsNoTracking().Where(p => p.Id == peerId).Select(p => p.Address).SingleOrDefaultAsync(ct)
            : null;
        var message = write?.Prefix is { Length: > 0 } prefix ? condition.Ok ? prefix : $"{prefix}; now: {condition.Message}" : condition.Message;
        await SensorEventWriter.WriteAsync(db, sensorId, condition.Code, Agents.Cuts.Cut(message, 2000), write?.Source ?? RouterPollService.Source(router, tunnel), ct);
    }
}
