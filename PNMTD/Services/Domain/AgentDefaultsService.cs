using Microsoft.EntityFrameworkCore;
using PNMTD.Agents;
using PNMTD.Alarms;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Services.Domain;

/// <summary>
/// <i>Admin → Servers → Defaults</i> (docs/fix-run1-plan.md §5.7): per platform the conditions and login warnings a joining server
/// gets, and for Linux the OS update switches; <i>Apply to existing servers…</i> with the panels and servers chosen, a preview of each
/// server's change, and one step that applies exactly that (audited as <see cref="AuditEvents.ServerDefaultsApplied"/>, each server's
/// change in its own history through the agent row). Servers: Manage.
/// </summary>
public sealed class AgentDefaultsService(PnmtdDbContext db, SensorAlarmService alarms, AgentHub hub, AgentKeyStore keys, OsUpdates.OsUpdateConditions osConditions,
    OsUpdates.OsAdvisoryNudge nudge, IHttpContextAccessor accessor)
{
    public async Task<IReadOnlyList<AgentSettingDefaults>> ListAsync(CancellationToken ct)
    {
        var list = new List<AgentSettingDefaults>();
        foreach (var platform in new[] { AgentPlatform.Windows, AgentPlatform.Linux })
        {
            list.Add(View(await ServerSettingsChanges.DefaultsAsync(db, platform, ct)));
        }
        return list;
    }

    private static AgentSettingDefaults View(AgentSettingDefaultsEntity d) => new(d.Platform, ServerAlarmSettings.Read(d.AlarmSettings), d.OsUpdatesEnabled,
        d.HighRiskEvents, d.UpdateFailedEvents, d.ChangedAt is { } at ? Instants.Utc(at) : null, d.ChangedByName);

    /// <summary>Saves a platform's defaults; servers that joined keep their own settings. Audited.</summary>
    public async Task<AgentSettingDefaults> SaveAsync(AgentPlatform platform, AgentSettingDefaultsRequest request, CancellationToken ct)
    {
        var v = new ApiValidator();
        var settings = (request.Alarms ?? ServerAlarmSettings.Defaults).Normalized(v, "alarms.");
        v.ThrowIfInvalid();
        var row = await db.AgentSettingDefaults.SingleOrDefaultAsync(d => d.Platform == platform, ct);
        if (row is null)
        {
            row = new AgentSettingDefaultsEntity { Platform = platform };
            db.AgentSettingDefaults.Add(row);
        }
        var before = ServerAlarmSettings.Read(row.AlarmSettings);
        row.AlarmSettings = settings.Serialize();
        if (platform == AgentPlatform.Linux)
        {
            row.OsUpdatesEnabled = request.OsUpdatesEnabled;
            row.HighRiskEvents = request.HighRiskEvents;
            row.UpdateFailedEvents = request.UpdateFailedEvents;
        }
        var (_, name) = UdpViews.User(accessor);
        row.ChangedAt = Clock.UtcNow;
        row.ChangedByName = Cuts.CutOrNull(name, 200);
        var changes = settings.Changes(before, platform);
        UdpViews.Audit(db, accessor, AuditEvents.ServerDefaultsChanged,
            $"{platform} servers' defaults: {(changes.Count == 0 ? "the conditions unchanged" : string.Join("; ", changes))}"
            + (platform == AgentPlatform.Linux ? $"; OS updates {On(row.OsUpdatesEnabled)}, high-risk alerts {On(row.HighRiskEvents)}, update failures {On(row.UpdateFailedEvents)}" : ""));
        await db.SaveChangesAsync(ct);
        return View(row);
    }

    private static string On(bool value) => value ? "on" : "off";

    /// <summary>What applying would change (§5.7): each server of the scope whose chosen panels differ from the defaults, and how.</summary>
    public Task<AgentDefaultsPreview> PreviewAsync(AgentPlatform platform, AgentDefaultsApplyRequest request, CancellationToken ct) =>
        RunAsync(platform, request, apply: false, ct);

    /// <summary>Applies the preview's changes (it is computed again, the same way); needs <c>confirmed</c>. Audited.</summary>
    public Task<AgentDefaultsPreview> ApplyAsync(AgentPlatform platform, AgentDefaultsApplyRequest request, CancellationToken ct)
    {
        new ApiValidator().Check(request.Confirmed, "confirmed", "Confirm applying: the servers' own settings are replaced.").ThrowIfInvalid();
        return RunAsync(platform, request, apply: true, ct);
    }

    private async Task<AgentDefaultsPreview> RunAsync(AgentPlatform platform, AgentDefaultsApplyRequest request, bool apply, CancellationToken ct)
    {
        var panels = (request.Panels ?? []).Distinct().Where(p => p != DefaultsPanel.OsUpdates || platform == AgentPlatform.Linux).ToHashSet();
        new ApiValidator()
            .Check(panels.Count > 0, "panels", platform == AgentPlatform.Linux ? "Choose the conditions, the logins or the OS updates." : "Choose the conditions or the logins.")
            .Check(request.Scope != DefaultsScope.Location || request.LocationId is not null, "locationId", "Choose a location.")
            .Check(request.Scope != DefaultsScope.Selection || request.SensorIds is { Count: > 0 and <= 1000 }, "sensorIds", "Choose one or more servers.")
            .ThrowIfInvalid();
        var defaults = await ServerSettingsChanges.DefaultsAsync(db, platform, ct);
        var target = ServerAlarmSettings.Read(defaults.AlarmSettings);
        await using var transaction = apply ? await db.Database.BeginTransactionAsync(ct) : null;
        var query = db.Agents.Include(a => a.Sensor).ThenInclude(s => s.Parent).Where(a => a.Platform == platform && AgentPlatformInfo.SensorTypes.Contains(a.Sensor.Type));
        if (request.Scope == DefaultsScope.Location)
        {
            var tree = await Locations.LocationTree.LoadAsync(db, ct);
            var locations = tree.SelfAndDescendants(request.LocationId!.Value).ToList();
            query = query.Where(a => a.Sensor.Parent.LocationId != null && locations.Contains(a.Sensor.Parent.LocationId.Value));
        }
        else if (request.Scope == DefaultsScope.Selection)
        {
            var ids = request.SensorIds!.ToList();
            query = query.Where(a => ids.Contains(a.SensorId));
        }
        var agents = await (apply ? query : query.AsNoTracking()).OrderBy(a => a.Sensor.Parent.Name).ThenBy(a => a.Sensor.Name).ToListAsync(ct);
        var changes = new List<AgentDefaultsChange>();
        var pushConfig = new List<Guid>();
        foreach (var agent in agents)
        {
            var own = ServerAlarmSettings.Read(agent.AlarmSettings);
            var after = own;
            if (panels.Contains(DefaultsPanel.Conditions))
            {
                after = after.WithConditions(target);
            }
            if (panels.Contains(DefaultsPanel.Logins))
            {
                after = after.WithLogins(target);
            }
            var lines = after.Changes(own, platform, panels.Contains(DefaultsPanel.Conditions), panels.Contains(DefaultsPanel.Logins)).ToList();
            var os = panels.Contains(DefaultsPanel.OsUpdates);
            if (os)
            {
                Os(lines, "OS updates", agent.OsUpdatesEnabled, defaults.OsUpdatesEnabled);
                Os(lines, "High-risk alerts (466)", agent.HighRiskEvents, defaults.HighRiskEvents);
                Os(lines, "Update failures (467)", agent.UpdateFailedEvents, defaults.UpdateFailedEvents);
            }
            if (lines.Count == 0)
            {
                continue;
            }
            changes.Add(new AgentDefaultsChange(agent.SensorId, new Ref(agent.Sensor.ParentId, agent.Sensor.Parent.Name), agent.Sensor.Name, lines));
            if (!apply)
            {
                continue;
            }
            var condition = !after.Same(own) && await ServerSettingsChanges.ApplyAsync(db, agent, after, ct);
            if (os)
            {
                if (agent.OsUpdatesEnabled != defaults.OsUpdatesEnabled)
                {
                    pushConfig.Add(agent.SensorId);
                }
                condition |= agent.HighRiskEvents != defaults.HighRiskEvents || agent.UpdateFailedEvents != defaults.UpdateFailedEvents
                    || agent.OsUpdatesEnabled != defaults.OsUpdatesEnabled;
                agent.OsUpdatesEnabled = defaults.OsUpdatesEnabled;
                agent.HighRiskEvents = defaults.HighRiskEvents;
                agent.UpdateFailedEvents = defaults.UpdateFailedEvents;
                await osConditions.RefreshAsync(db, agent, ct);
            }
            await db.SaveChangesAsync(ct);
            if (condition)
            {
                await alarms.WriteConditionAsync(db, agent.SensorId, null, ct);
            }
        }
        if (apply)
        {
            UdpViews.Audit(db, accessor, AuditEvents.ServerDefaultsApplied,
                $"{platform} servers' defaults ({string.Join(", ", panels.Order().Select(p => p.ToString().ToLowerInvariant()))}) applied to {changes.Count} of "
                + $"{agents.Count} {(agents.Count == 1 ? "server" : "servers")}{(changes.Count == 0 ? "" : ": " + string.Join(", ", changes.Take(20).Select(c => $"{c.Host.Name} / {c.Name}")))}");
            if (pushConfig.Count > 0)
            {
                // The daily update follows the OS updates switch (docs/linux-os-updates-plan.md §3): a new configuration goes to them.
                (await keys.SettingsAsync(db, ct)).ConfigVersion++;
            }
            await db.SaveChangesAsync(ct);
            await transaction!.CommitAsync(ct);
            if (pushConfig.Count > 0)
            {
                await hub.PushConfigAsync(pushConfig, ct);
            }
            foreach (var change in changes)
            {
                nudge.Sensor(change.SensorId);
            }
        }
        return new AgentDefaultsPreview(platform, agents.Count, changes, apply);
    }

    private static void Os(List<string> lines, string what, bool was, bool now)
    {
        if (was != now)
        {
            lines.Add($"{what}: {On(was)} → {On(now)}");
        }
    }
}
