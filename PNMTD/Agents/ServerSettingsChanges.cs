using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Models.Db;

namespace PNMTD.Agents;

/// <summary>
/// A server's conditions changed (docs/fix-run1-plan.md §5.2, §5.7), from its <i>Settings</i> tab or from the platform's defaults: a
/// condition switched off ends its open alarms (<see cref="SensorAlarmEntity.SettingOff"/>), one raised at another level gives its open
/// alarms the new level and code. And what a join copies: the platform's defaults.
/// </summary>
public static class ServerSettingsChanges
{
    private static readonly string[] Kinds = [SensorAlarmKinds.FailedLogins, SensorAlarmKinds.CriticalEntry, SensorAlarmKinds.KeyAdded, SensorAlarmKinds.Login];

    /// <summary>
    /// Stores the settings on the agent row and follows them with its open alarms. Not saved. True when the condition may have changed
    /// (alarms ended or relevelled, 462 changed): the caller writes it at once.
    /// </summary>
    public static async Task<bool> ApplyAsync(PnmtdDbContext db, AgentEntity agent, ServerAlarmSettings after, CancellationToken ct)
    {
        var before = ServerAlarmSettings.Read(agent.AlarmSettings);
        agent.AlarmSettings = after.Serialize();
        var platform = AgentPlatformInfo.Of(agent.Platform);
        var changed = before.SecurityUpdates != after.SecurityUpdates || before.SecurityUpdateDays != after.SecurityUpdateDays;
        foreach (var kind in Kinds)
        {
            var level = after.LevelOf(kind);
            if (level == AlarmLevel.Off)
            {
                changed |= (await SensorAlarmService.EndAsync(db, agent.SensorId, kind, SensorAlarmEntity.SettingOff, ct)).Count > 0;
            }
            else if (level != before.LevelOf(kind))
            {
                changed |= await SensorAlarmService.RelevelAsync(db, agent.SensorId, kind, level, ServerAlarmSettings.CodeAt(platform.CodeOf(kind), level), ct) > 0;
            }
        }
        return changed;
    }

    /// <summary>The platform's defaults (§5.7), or the built-in ones of §5.3 while it has no row.</summary>
    public static async Task<AgentSettingDefaultsEntity> DefaultsAsync(PnmtdDbContext db, AgentPlatform platform, CancellationToken ct) =>
        await db.AgentSettingDefaults.AsNoTracking().SingleOrDefaultAsync(d => d.Platform == platform, ct)
        ?? new AgentSettingDefaultsEntity { Platform = platform, AlarmSettings = ServerAlarmSettings.Defaults.Serialize() };

    /// <summary>A joining server gets its platform's defaults, copied: afterwards its settings are its own (§5.7).</summary>
    public static async Task CopyDefaultsAsync(PnmtdDbContext db, AgentEntity agent, AgentPlatform platform, CancellationToken ct)
    {
        var defaults = await DefaultsAsync(db, platform, ct);
        agent.AlarmSettings = ServerAlarmSettings.Read(defaults.AlarmSettings).Serialize();
        if (platform == AgentPlatform.Linux)
        {
            agent.OsUpdatesEnabled = defaults.OsUpdatesEnabled;
            agent.HighRiskEvents = defaults.HighRiskEvents;
            agent.UpdateFailedEvents = defaults.UpdateFailedEvents;
        }
    }
}
