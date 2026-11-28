using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Agents;

/// <summary>A server's condition: its code and message, and whether it is the restart (251, 261) or OK (250, 260).</summary>
public sealed record ServerCondition(int Code, string Message, bool Ok = false, bool Restart = false);

/// <summary>
/// A server's condition (docs/fix-run1-plan.md §5.2), taken out of the heartbeat: the worst of what lasts, in this order.
/// <list type="number">
/// <item>The agent's own problems, always failures (451, 461): the clock off, problems in three heartbeats in a row, a refused
///   config.yaml.</item>
/// <item>Failures: the open failure alarms, newest first; then on Linux 466 (a high-risk update), 467 (a failed upgrade) and 462
///   (security updates pending) when it is raised as a failure.</item>
/// <item>Warnings: the open warning alarms, newest first; then 962.</item>
/// <item>A restart (251, 261), only when nothing above holds. Otherwise the heartbeat writes it as an event of its own just before.</item>
/// <item>OK (250, 260).</item>
/// </list>
/// The message is the shown alarm's plus "(and 2 more open)", stable from heartbeat to heartbeat, so the dedupe keeps one row. As the
/// <see cref="ISensorConditionWriter"/> of WINDOWS and LINUX it writes the condition at once when an alarm is raised, acknowledged or
/// ended, between heartbeats: with the last heartbeat's clock and problems, never a restart, and nothing while the heartbeat check's
/// 460 holds (the agent offline: the alarms stay as they are).
/// </summary>
public sealed class ServerConditions(IOptionsMonitor<AgentOptions> options, IOptionsMonitor<OsUpdates.OsUpdatesOptions> osUpdateOptions) : ISensorConditionWriter
{
    public IReadOnlyCollection<SensorType> Types => AgentPlatformInfo.SensorTypes;

    /// <summary>The condition of a heartbeat (<paramref name="heartbeat"/>, <paramref name="restarted"/>) or, without one, of the agent row as it is.</summary>
    public async Task<ServerCondition> OfAsync(PnmtdDbContext db, AgentEntity agent, int skew, bool restarted, Heartbeat? heartbeat, CancellationToken ct)
    {
        var platform = AgentPlatformInfo.Of(agent.Platform);
        var linux = platform.Platform == AgentPlatform.Linux;
        var settings = ServerAlarmSettings.Read(agent.AlarmSettings);
        // 1. The agent's own problems.
        if (Math.Abs(skew) > options.CurrentValue.MaxClockSkewSeconds)
        {
            return new(platform.ProblemCode,
                $"{agent.Hostname}: the clock is off by {Durations.Text(TimeSpan.FromSeconds(skew))} ({(skew > 0 ? "ahead" : "behind")}{(platform.ClockNote is { } note ? "; " + note : "")})");
        }
        if (agent.ProblemHeartbeats >= 3)
        {
            return new(platform.ProblemCode, $"{agent.Hostname}: the agent reported problems in {agent.ProblemHeartbeats} heartbeats in a row (see the Agent tab)");
        }
        // docs/linux-sensor-plan.md §4.6: an unsafe or broken config.yaml grants nothing, and is a problem while it lasts.
        if (linux && ServerRights.Read(agent.Rights) is { } rights && ServerRights.IsRefused(rights))
        {
            return new(platform.ProblemCode,
                $"{agent.Hostname}: /etc/pnmt-agent/config.yaml is refused{(rights.Problem is { } problem ? $" ({Cuts.Cut(problem, 300)})" : "")}: it grants PNMT nothing");
        }
        var open = await SensorAlarmService.OpenAsync(db, agent.SensorId, ct);
        // 2. Failures.
        if (open.FirstOrDefault(a => a.Level == AlarmLevel.Failure) is { } failure)
        {
            return new(failure.Code, SensorAlarmService.Message(open, failure));
        }
        var securityUpdates = linux ? SecurityUpdatesMessage(agent, settings, Clock.UtcNow) : null;
        if (linux)
        {
            // docs/linux-os-updates-plan.md §5.4: its message is kept by the evaluator; 467's by OsUpdateConditions (null while OS updates are off).
            var updates = osUpdateOptions.CurrentValue;
            if (updates.Enabled && updates.Advisories.Enabled && agent.OsUpdatesEnabled && agent.HighRiskEvents && agent.HighRiskMessage is { Length: > 0 } highRisk)
            {
                return new(PNMTStatusCodes.LINUX_HIGH_RISK_UPDATE, highRisk);
            }
            if (agent.UpdateFailedEvents && agent.UpdateFailedMessage is { Length: > 0 } failed)
            {
                return new(PNMTStatusCodes.LINUX_UPDATE_FAILED, failed);
            }
            if (securityUpdates is not null && settings.SecurityUpdates == AlarmLevel.Failure)
            {
                return new(PNMTStatusCodes.LINUX_SECURITY_UPDATES, securityUpdates);
            }
        }
        // 3. Warnings.
        if (open.FirstOrDefault(a => a.Level == AlarmLevel.Warning) is { } warning)
        {
            return new(warning.Code, SensorAlarmService.Message(open, warning));
        }
        if (securityUpdates is not null && settings.SecurityUpdates == AlarmLevel.Warning)
        {
            return new(PNMTStatusCodes.LINUX_SECURITY_UPDATES_WARNING, securityUpdates);
        }
        // 4. A restart, 5. OK.
        if (restarted && heartbeat is not null)
        {
            return new(platform.RestartedCode, RestartMessage(platform, agent, heartbeat), Restart: true);
        }
        return new(platform.OkCode, platform.OkMessage(agent), Ok: true);
    }

    /// <summary>"web-01: restarted at 2026-11-28 04:02 UTC; …": on Linux whether the last shutdown was clean, or that it isn't known.</summary>
    public static string RestartMessage(AgentPlatformInfo platform, AgentEntity agent, Heartbeat heartbeat)
    {
        var at = heartbeat.BootTime.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var shutdown = !string.IsNullOrWhiteSpace(heartbeat.LastShutdown) ? "; " + Cuts.Cut(heartbeat.LastShutdown, 300)
            : platform.Platform == AgentPlatform.Linux ? "; whether the last shutdown was clean is not known" : "";
        return $"{agent.Hostname}: restarted at {at}{shutdown}";
    }

    /// <summary>
    /// 462's and 962's message (docs/linux-sensor-plan.md §9.2), when the condition is on and security updates have been pending longer
    /// than its days: "web-01: 12 security updates pending since 2026-11-05, more than 7 days: openssl, libssl3, …". Stable while the
    /// same updates are pending, so it collapses by the dedupe.
    /// </summary>
    public static string? SecurityUpdatesMessage(AgentEntity agent, ServerAlarmSettings settings, DateTime now)
    {
        if (settings.SecurityUpdates == AlarmLevel.Off || agent.SecurityUpdates <= 0 || agent.SecurityUpdatesSince is not { } since)
        {
            return null;
        }
        var days = Math.Clamp(settings.SecurityUpdateDays, 1, 365);
        if (now - since <= TimeSpan.FromDays(days))
        {
            return null;
        }
        var what = agent.SecurityUpdates == 1 ? "1 security update" : $"{agent.SecurityUpdates} security updates";
        return $"{agent.Hostname}: {what} pending since {since.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, more than {days} days"
            + (string.IsNullOrEmpty(agent.SecurityPackages) ? "" : ": " + agent.SecurityPackages);
    }

    /// <summary>
    /// Writes the condition now (§5.2, §5.6), between heartbeats: an acknowledgement's words first (<see cref="ConditionWrite.Prefix"/>),
    /// followed by what still holds ("; now: …") unless it is OK. Inside the caller's transaction.
    /// </summary>
    public async Task WriteAsync(PnmtdDbContext db, Guid sensorId, ConditionWrite? write, CancellationToken ct)
    {
        var agent = await db.Agents.Include(a => a.Sensor).ThenInclude(s => s.Parent).SingleOrDefaultAsync(a => a.SensorId == sensorId, ct);
        if (agent is null || !agent.Sensor.Enabled || !agent.Sensor.Parent.Enabled)
        {
            return;
        }
        // The agent offline: the heartbeat check's 460 takes over, as today, and stays until the agent is back.
        var last = await db.Events.Where(e => e.SensorId == sensorId).OrderByDescending(e => e.Created).Select(e => (int?)e.Code).FirstOrDefaultAsync(ct);
        if (last == PNMTStatusCodes.HEARTBEAT_MISSING)
        {
            return;
        }
        var condition = await OfAsync(db, agent, agent.ClockSkewSeconds ?? 0, restarted: false, heartbeat: null, ct);
        if (write?.OnlyIfProblem == true && condition.Ok)
        {
            return;
        }
        var message = write?.Prefix is { Length: > 0 } prefix ? condition.Ok ? prefix : $"{prefix}; now: {condition.Message}" : condition.Message;
        await SensorEventWriter.WriteAsync(db, sensorId, condition.Code, Cuts.Cut(message, 2000), write?.Source ?? AgentPlatformInfo.Of(agent.Platform).EventSource, ct);
    }

    /// <summary>
    /// An event written just before the condition in the same moment (a restart, a note such as 254): a microsecond earlier, so the
    /// condition is the newest event even under a clock that doesn't move (PostgreSQL keeps microseconds).
    /// </summary>
    public static void Before(EventEntity note) => note.Created = note.Created.AddTicks(-10);
}
