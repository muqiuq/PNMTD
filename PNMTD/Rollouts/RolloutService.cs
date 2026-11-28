using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Agents;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.OsUpdates;

namespace PNMTD.Rollouts;

/// <summary>Who acts on a rollout: the person ("Anna Muster (amuster)"), their audit, and whether they hold Servers: Manage (agent updates' right).</summary>
public sealed record RolloutActor(Guid? UserId, string Name, AuditWho Audit, bool CanManage);

/// <summary>
/// Rollouts in the API (docs/fix-run1-plan.md §8.4): the list, a preview (the waves, the skipped servers and why, the estimate, for OS updates
/// the packages and the removals), creating one (now or at a time), its page with the servers and the timeline, <i>Pause</i>, <i>Resume</i>,
/// <i>Stop</i>, <i>Retry failed</i>, and the presets. Agent-update rollouts need Servers: Manage, OS-update ones Servers: Run (§11): the
/// endpoints ask for Run, this for Manage where the kind needs it. Each action is audited with the kind; the worker
/// (<see cref="RolloutWorker"/>) does the rest. State changes are compare-and-set, so a person and the worker never overwrite each other.
/// </summary>
public sealed class RolloutService(
    IDbContextFactory<PnmtdDbContext> dbs,
    AgentHub hub,
    IOptionsMonitor<OsUpdatesOptions> osOptions,
    RolloutWorker worker,
    RolloutSensor sensor,
    ILogger<RolloutService> logger)
{
    private static readonly RolloutTargetState[] Busy = Enum.GetValues<RolloutTargetState>()
        .Where(s => s is not (RolloutTargetState.Done or RolloutTargetState.Skipped or RolloutTargetState.Offline or RolloutTargetState.Refused
            or RolloutTargetState.RolledBack or RolloutTargetState.Failed)).ToArray();

    // --- rights ------------------------------------------------------------------------------------------------------------------

    /// <summary>§11: agent updates and their presets need Servers: Manage; the endpoints already asked for Servers: Run.</summary>
    public static void Require(RolloutKind kind, RolloutActor by)
    {
        if (kind == RolloutKind.AgentUpdate && !by.CanManage)
        {
            throw ApiException.MissingRight(Auth.Rights.Area.Servers, Auth.Rights.Level.Manage);
        }
    }

    // --- the list ----------------------------------------------------------------------------------------------------------------

    public async Task<Paged<RolloutItem>> ListAsync(RolloutQuery query, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rows = db.Rollouts.AsNoTracking();
        if (query.Kind is { } kind)
        {
            rows = rows.Where(r => r.Kind == kind);
        }
        if (query.State is { } state)
        {
            rows = rows.Where(r => r.State == state);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            rows = rows.Where(r => EF.Functions.ILike(r.Name, $"%{search}%"));
        }
        var size = Math.Clamp(query.PageSize, 1, PageQuery.MaxPageSize);
        var page = Math.Max(1, query.Page);
        var total = await rows.CountAsync(ct);
        var list = await rows.OrderByDescending(r => r.CreatedAt).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new Paged<RolloutItem>(await ItemsAsync(db, list, ct), page, size, total);
    }

    /// <summary>The rollouts that haven't ended, for Admin → Servers' strip and the dashboard's <i>OS updates</i> card (§8.4.3).</summary>
    public async Task<IReadOnlyList<RolloutItem>> RunningAsync(CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var list = await db.Rollouts.AsNoTracking().Where(r => r.State == RolloutState.Scheduled || r.State == RolloutState.Running || r.State == RolloutState.Paused)
            .OrderBy(r => r.CreatedAt).Take(50).ToListAsync(ct);
        return await ItemsAsync(db, list, ct);
    }

    // --- preview and create (§8.4.3) ---------------------------------------------------------------------------------------------

    public async Task<RolloutPreview> PreviewAsync(RolloutRequest request, RolloutActor by, CancellationToken ct)
    {
        Require(request.Kind, by);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var plan = await PlanAsync(db, request, ct);
        var waves = plan.Taken.GroupBy(t => t.Wave).OrderBy(g => g.Key)
            .Select(g => new RolloutPreviewWave(g.Key, RolloutRules.WaveLabel(plan.Options, g.Key), g.Select(t => t.View).ToList())).ToList();
        return new RolloutPreview(request.Kind, plan.Name, plan.Windows, plan.Linux, plan.Mode, waves, plan.Skipped, plan.Estimate, plan.Options, plan.Notes);
    }

    /// <summary>
    /// Creates a rollout: its servers in their waves (waiting) and the skipped ones with why, the versions it pins or its mode, its log's first
    /// entry, the audit's <c>RolloutStarted</c>. It starts at once (the worker's next round, nudged), or at <see cref="RolloutRequest.StartAt"/>.
    /// 409 <c>no_servers</c> when it would take none.
    /// </summary>
    public async Task<RolloutDetail> CreateAsync(RolloutRequest request, RolloutActor by, CancellationToken ct)
    {
        Require(request.Kind, by);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var plan = await PlanAsync(db, request, ct);
        if (plan.Taken.Count == 0)
        {
            throw ApiException.Conflict("no_servers", plan.Skipped.Count > 0
                ? $"No server to update: {plan.Skipped.Count} skipped ({plan.Skipped[0].Name}: {plan.Skipped[0].Reason})."
                : "No server to update: none matches.");
        }
        var now = Clock.UtcNow;
        var scheduled = request.StartAt is { } at && Clock.AsUtc(at) > now.AddSeconds(30);
        var rollout = new RolloutEntity
        {
            Id = Guid.NewGuid(), Kind = request.Kind, Name = plan.Name, Options = RolloutRules.Write(plan.Options), Servers = RolloutRules.Write(plan.Servers),
            State = scheduled ? RolloutState.Scheduled : RolloutState.Running, StateAt = now, StartAt = scheduled ? Clock.AsUtc(request.StartAt!.Value) : null,
            StartedAt = scheduled ? null : now, ResumedAt = scheduled ? null : now, WindowsVersion = plan.Windows, LinuxVersion = plan.Linux, Mode = plan.Mode,
            Total = plan.Taken.Count + plan.Skipped.Count, SkippedCount = plan.Skipped.Count, CreatedById = by.UserId, CreatedByName = Cuts.Cut(by.Name, 200), CreatedAt = now,
        };
        db.Rollouts.Add(rollout);
        var position = 0;
        foreach (var t in plan.Taken)
        {
            db.RolloutTargets.Add(new RolloutTargetEntity
            {
                Id = Guid.NewGuid(), RolloutId = rollout.Id, SensorId = t.View.SensorId, Name = Cuts.Cut(t.View.Name, 400), Platform = t.View.Platform, Wave = t.Wave,
                Position = position++, State = RolloutTargetState.Waiting, StateAt = now, FromVersion = t.View.From, ToVersion = t.View.To, Packages = t.View.Packages,
                Removals = t.View.Removals.ToList(), RemovalsHash = t.View.RemovalsHash,
            });
        }
        foreach (var s in plan.Skipped)
        {
            db.RolloutTargets.Add(new RolloutTargetEntity
            {
                Id = Guid.NewGuid(), RolloutId = rollout.Id, SensorId = s.SensorId, Name = Cuts.Cut(s.Name, 400), Platform = s.Platform, Wave = 0, Position = position++,
                State = RolloutTargetState.Skipped, StateAt = now, EndedAt = now, Reason = Cuts.CutOrNull(s.Reason, 1000), FromVersion = s.From, ToVersion = s.To,
            });
        }
        var waves = plan.Taken.Select(t => t.Wave).Distinct().Count();
        var what = request.Kind == RolloutKind.AgentUpdate ? $"agent {Versions(plan.Windows, plan.Linux)}" : $"apt-get {(plan.Mode == OsUpgradeMode.FullUpgrade ? "full-upgrade" : "upgrade")}";
        RolloutLog.Add(db, rollout.Id, RolloutLogKind.Person,
            $"Created by {by.Name}: {what} on {Count(plan.Taken.Count, "server")} in {Count(waves, "wave")}" + (plan.Skipped.Count > 0 ? $"; {plan.Skipped.Count} skipped" : "")
            + (scheduled ? $"; starts {rollout.StartAt:yyyy-MM-dd HH:mm} UTC." : "; started."));
        AuditLog.Record(db, AuditEvents.RolloutStarted,
            $"{RolloutRules.KindText(request.Kind)} \"{plan.Name}\": {what} on {Count(plan.Taken.Count, "server")}" + (scheduled ? $", from {rollout.StartAt:yyyy-MM-dd HH:mm} UTC" : ""),
            by.Audit, AuditTarget.Of(AuditTargets.Rollout, rollout.Id, plan.Name));
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Rollout {Name} ({Kind}) created by {By}: {Count} servers", plan.Name, request.Kind, by.Name, plan.Taken.Count);
        await sensor.RefreshAsync(ct);
        worker.Nudge();
        return await DetailAsync(rollout.Id, by, ct);
    }

    // --- a rollout's page (§8.4.3) ---------------------------------------------------------------------------------------------------

    public async Task<RolloutDetail> DetailAsync(Guid id, RolloutActor by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rollout = await db.Rollouts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Rollout");
        var options = RolloutRules.ReadOptions(rollout.Options, rollout.Kind);
        var targets = await db.RolloutTargets.AsNoTracking().Where(t => t.RolloutId == id).OrderBy(t => t.Wave == 0).ThenBy(t => t.Wave).ThenBy(t => t.Position)
            .ToListAsync(ct);
        var log = await db.RolloutLog.AsNoTracking().Where(l => l.RolloutId == id).OrderByDescending(l => l.At).Take(500).ToListAsync(ct);
        var now = Clock.UtcNow;
        var lines = new Dictionary<Guid, string>();
        var runs = new Dictionary<Guid, OsUpdateSummary?>();
        if (rollout.Kind == RolloutKind.AgentUpdate)
        {
            var started = targets.Where(t => t.StartedAt is not null).Select(t => (Guid?)t.SensorId).ToList();
            var from = targets.Where(t => t.StartedAt is not null).Select(t => t.StartedAt!.Value).DefaultIfEmpty(now).Min();
            foreach (var line in await db.AgentLog.AsNoTracking().Where(l => started.Contains(l.SensorId) && l.At >= from).OrderByDescending(l => l.At).Take(1000)
                         .Select(l => new { l.SensorId, l.Message }).ToListAsync(ct))
            {
                lines.TryAdd(line.SensorId!.Value, line.Message);
            }
        }
        else
        {
            var ids = targets.Where(t => t.RunId is not null).Select(t => t.RunId!.Value).ToList();
            foreach (var run in await db.OsUpdateRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.Summary }).ToListAsync(ct))
            {
                runs[run.Id] = OsUpdateRuns.ReadSummary(run.Summary);
            }
        }
        var views = targets.Select(t =>
        {
            var summary = t.RunId is { } run ? runs.GetValueOrDefault(run) : null;
            var left = t.State == RolloutTargetState.Stable && t.StableFrom is { } from
                ? (int?)Math.Max(0, (int)(from.AddMinutes(options.StableMinutes) - now).TotalSeconds) : null;
            var reboot = t.RebootedAt is { } booted ? $"rebooted {RolloutRules.At(booted)}"
                : t.State == RolloutTargetState.Rebooting ? $"reboots {t.RebootText ?? "at its next allowed time"}" : null;
            return new RolloutTargetView(t.Id, t.SensorId, t.Name, t.Platform, t.Wave, t.Position, t.State, t.StateAt, t.Reason, t.Failure, left, t.StartedAt, t.EndedAt,
                t.FromVersion, t.ToVersion, lines.GetValueOrDefault(t.SensorId), t.RunId, t.Outcome, t.Packages, summary?.Upgraded.Count, summary?.Installed.Count,
                summary?.Removed.Select(p => p.Name).ToList() ?? [], summary?.RebootRequired ?? false, summary?.ServicesToRestart ?? [], reboot);
        }).ToList();
        var item = Item(rollout, targets, options, now);
        return new RolloutDetail(item, options, RolloutRules.ReadServers(rollout.Servers), rollout.WindowsVersion, rollout.LinuxVersion, views,
            log.Select(l => new RolloutLogItem(l.At, l.Kind, l.Message, l.SensorId)).ToList(), rollout.Kind == RolloutKind.OsUpdate || by.CanManage);
    }

    // --- Pause, Resume, Stop, Retry failed (§8.4.2) ----------------------------------------------------------------------------------

    /// <summary><i>Pause</i>: the running servers finish, none starts. 409 once it has ended.</summary>
    public async Task<RolloutDetail> PauseAsync(Guid id, RolloutActor by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rollout = await RolloutAsync(db, id, by, ct);
        var now = Clock.UtcNow;
        var changed = await db.Rollouts.Where(r => r.Id == id && (r.State == RolloutState.Running || r.State == RolloutState.Scheduled))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, RolloutState.Paused).SetProperty(r => r.StateAt, now).SetProperty(r => r.NeedsPerson, false)
                .SetProperty(r => r.Reason, $"Paused by {Cuts.Cut(by.Name, 200)}."), ct);
        if (changed == 0)
        {
            throw ApiException.Conflict("not_running", $"The rollout is {Words(rollout.State)}: only a running or scheduled one pauses.");
        }
        RolloutLog.Add(db, id, RolloutLogKind.Person, $"Paused by {by.Name}: the running servers finish, none starts.");
        AuditLog.Record(db, AuditEvents.RolloutPaused, $"{RolloutRules.KindText(rollout.Kind)} \"{rollout.Name}\"", by.Audit, Target(rollout));
        await db.SaveChangesAsync(ct);
        await sensor.RefreshAsync(ct);
        return await DetailAsync(id, by, ct);
    }

    /// <summary>
    /// <i>Resume</i>: it goes on, failures count from now; an agent update takes the versions PNMT offers now (a change paused it); with the
    /// <i>Retry</i> option, the failed servers once more.
    /// </summary>
    public async Task<RolloutDetail> ResumeAsync(Guid id, RolloutActor by, CancellationToken ct) => await ResumeAsync(id, by, false, ct);

    /// <summary><i>Retry failed</i>: the failed servers once more, and it runs again (a stopped or done one too). 409 when none failed.</summary>
    public async Task<RolloutDetail> RetryAsync(Guid id, RolloutActor by, CancellationToken ct) => await ResumeAsync(id, by, true, ct);

    private async Task<RolloutDetail> ResumeAsync(Guid id, RolloutActor by, bool retry, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rollout = await RolloutAsync(db, id, by, ct);
        var options = RolloutRules.ReadOptions(rollout.Options, rollout.Kind);
        var now = Clock.UtcNow;
        var failed = await db.RolloutTargets.Where(t => t.RolloutId == id && t.Failure && (retry || !t.Retried)).ToListAsync(ct);
        if (retry && failed.Count == 0)
        {
            throw ApiException.Conflict("nothing_failed", "No server of this rollout failed.");
        }
        var from = retry ? new[] { RolloutState.Paused, RolloutState.Running, RolloutState.Stopped, RolloutState.Done } : [RolloutState.Paused];
        if (!from.Contains(rollout.State))
        {
            throw ApiException.Conflict("not_paused", $"The rollout is {Words(rollout.State)}: only a paused one resumes.");
        }
        var notes = new List<string>();
        var (windows, linux) = (rollout.WindowsVersion, rollout.LinuxVersion);
        if (rollout.Kind == RolloutKind.AgentUpdate)
        {
            // §8.4.1: the version is pinned; a person resuming after a change takes the new one.
            var settings = await db.AgentSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == AgentSettingsEntity.SingletonId, ct);
            var offered = AgentVersionService.Resolve(settings?.WindowsAgentVersion, settings?.LinuxAgentVersion);
            if (windows is not null && windows != offered.Windows)
            {
                notes.Add($"Windows agents now get {offered.Windows} (was {windows})");
                windows = offered.Windows;
            }
            if (linux is not null && linux != offered.Linux)
            {
                notes.Add($"Linux agents now get {offered.Linux} (was {linux})");
                linux = offered.Linux;
            }
        }
        var state = rollout.StartedAt is null && rollout.StartAt > now ? RolloutState.Scheduled : RolloutState.Running;
        var startedAt = rollout.StartedAt ?? (state == RolloutState.Running ? now : (DateTime?)null);
        var changed = await db.Rollouts.Where(r => r.Id == id && from.Contains(r.State))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, state).SetProperty(r => r.StateAt, now).SetProperty(r => r.NeedsPerson, false)
                .SetProperty(r => r.Reason, (string?)null).SetProperty(r => r.ResumedAt, now).SetProperty(r => r.EndedAt, (DateTime?)null)
                .SetProperty(r => r.StartedAt, startedAt)
                .SetProperty(r => r.WindowsVersion, windows).SetProperty(r => r.LinuxVersion, linux), ct);
        if (changed == 0)
        {
            throw ApiException.Conflict("not_paused", "The rollout changed meanwhile: look again.");
        }
        var again = retry || options.Retry ? failed : [];
        foreach (var t in again)
        {
            RolloutWorker.Reset(t, now);
            if (rollout.Kind == RolloutKind.AgentUpdate)
            {
                t.ToVersion = t.Platform == AgentPlatform.Linux ? linux : windows;
            }
        }
        var names = again.Count == 0 ? "" : $"; once more: {string.Join(", ", again.Take(10).Select(t => t.Name))}{(again.Count > 10 ? $" and {again.Count - 10} more" : "")}";
        RolloutLog.Add(db, id, RolloutLogKind.Person, $"{(retry ? "Failed servers retried" : "Resumed")} by {by.Name}{names}" + (notes.Count > 0 ? $"; {string.Join("; ", notes)}" : "") + ".");
        AuditLog.Record(db, AuditEvents.RolloutResumed, $"{RolloutRules.KindText(rollout.Kind)} \"{rollout.Name}\"{(retry ? ": retry failed" : "")}{names}",
            by.Audit, Target(rollout));
        await db.SaveChangesAsync(ct);
        await sensor.RefreshAsync(ct);
        worker.Nudge();
        return await DetailAsync(id, by, ct);
    }

    /// <summary>
    /// <i>Stop</i>: as Pause, and it ends; the servers that haven't started are skipped. On a rollout that stopped by itself (435), it marks it
    /// handled.
    /// </summary>
    public async Task<RolloutDetail> StopAsync(Guid id, RolloutActor by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rollout = await RolloutAsync(db, id, by, ct);
        var now = Clock.UtcNow;
        if (rollout.Ended)
        {
            if (!rollout.NeedsPerson)
            {
                throw ApiException.Conflict("ended", $"The rollout is {Words(rollout.State)} already.");
            }
            await db.Rollouts.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.NeedsPerson, false), ct);
            RolloutLog.Add(db, id, RolloutLogKind.Person, $"Marked handled by {by.Name}.");
            AuditLog.Record(db, AuditEvents.RolloutStopped, $"{RolloutRules.KindText(rollout.Kind)} \"{rollout.Name}\": marked handled", by.Audit, Target(rollout));
            await db.SaveChangesAsync(ct);
            await sensor.RefreshAsync(ct);
            return await DetailAsync(id, by, ct);
        }
        var changed = await db.Rollouts.Where(r => r.Id == id && (r.State == RolloutState.Scheduled || r.State == RolloutState.Running || r.State == RolloutState.Paused))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, RolloutState.Stopped).SetProperty(r => r.StateAt, now).SetProperty(r => r.EndedAt, now)
                .SetProperty(r => r.NeedsPerson, false).SetProperty(r => r.Reason, $"Stopped by {Cuts.Cut(by.Name, 200)}."), ct);
        if (changed == 0)
        {
            throw ApiException.Conflict("ended", "The rollout changed meanwhile: look again.");
        }
        var skipped = await RolloutWorker.SkipWaitingAsync(db, id, $"The rollout was stopped by {Cuts.Cut(by.Name, 200)}.", now, ct);
        RolloutLog.Add(db, id, RolloutLogKind.Person, $"Stopped by {by.Name}: the running servers finish{(skipped > 0 ? $", {Count(skipped, "server")} not started" : "")}.");
        AuditLog.Record(db, AuditEvents.RolloutStopped, $"{RolloutRules.KindText(rollout.Kind)} \"{rollout.Name}\"", by.Audit, Target(rollout));
        await db.SaveChangesAsync(ct);
        await sensor.RefreshAsync(ct);
        return await DetailAsync(id, by, ct);
    }

    // --- presets (§8.4.1) ----------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<RolloutPresetItem>> PresetsAsync(RolloutKind? kind, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rows = await db.RolloutPresets.AsNoTracking().Where(p => kind == null || p.Kind == kind).OrderBy(p => p.Kind).ThenByDescending(p => p.IsDefault).ThenBy(p => p.Name)
            .ToListAsync(ct);
        return rows.Select(Preset).ToList();
    }

    public async Task<RolloutPresetItem> CreatePresetAsync(RolloutPresetRequest request, RolloutActor by, CancellationToken ct)
    {
        var (name, options) = Valid(request);
        Require(request.Kind, by);
        await using var db = await dbs.CreateDbContextAsync(ct);
        if (await db.RolloutPresets.AnyAsync(p => p.Kind == request.Kind && p.Name == name, ct))
        {
            throw ApiException.Conflict("duplicate_name", $"A preset \"{name}\" exists for {RolloutRules.KindText(request.Kind)}s.");
        }
        var preset = new RolloutPresetEntity
        {
            Id = Guid.NewGuid(), Kind = request.Kind, Name = name, Options = RolloutRules.Write(options), ChangedAt = Clock.UtcNow, ChangedByName = Cuts.Cut(by.Name, 200),
        };
        db.RolloutPresets.Add(preset);
        AuditLog.Record(db, AuditEvents.RolloutPresetChanged, $"{RolloutRules.KindText(request.Kind)} preset \"{name}\" created: {Describe(options)}", by.Audit);
        await db.SaveChangesAsync(ct);
        return Preset(preset);
    }

    public async Task<RolloutPresetItem> UpdatePresetAsync(Guid id, RolloutPresetRequest request, RolloutActor by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var preset = await db.RolloutPresets.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Preset");
        Require(preset.Kind, by);
        if (request.Kind != preset.Kind)
        {
            throw ApiException.Invalid("kind", "A preset's kind can't change.");
        }
        var (name, options) = Valid(request);
        if (await db.RolloutPresets.AnyAsync(p => p.Kind == preset.Kind && p.Name == name && p.Id != id, ct))
        {
            throw ApiException.Conflict("duplicate_name", $"A preset \"{name}\" exists for {RolloutRules.KindText(preset.Kind)}s.");
        }
        var old = preset.Name;
        preset.Name = preset.IsDefault ? preset.Name : name;
        preset.Options = RolloutRules.Write(options);
        preset.ChangedAt = Clock.UtcNow;
        preset.ChangedByName = Cuts.Cut(by.Name, 200);
        AuditLog.Record(db, AuditEvents.RolloutPresetChanged,
            $"{RolloutRules.KindText(preset.Kind)} preset \"{old}\"{(old != preset.Name ? $" renamed \"{preset.Name}\"" : "")} changed: {Describe(options)}", by.Audit);
        await db.SaveChangesAsync(ct);
        return Preset(preset);
    }

    public async Task DeletePresetAsync(Guid id, RolloutActor by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var preset = await db.RolloutPresets.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw ApiException.NotFound("Preset");
        Require(preset.Kind, by);
        if (preset.IsDefault)
        {
            throw ApiException.Conflict("default_preset", "The Default preset stays: change it instead.");
        }
        db.RolloutPresets.Remove(preset);
        AuditLog.Record(db, AuditEvents.RolloutPresetChanged, $"{RolloutRules.KindText(preset.Kind)} preset \"{preset.Name}\" deleted", by.Audit);
        await db.SaveChangesAsync(ct);
    }

    private static (string Name, RolloutOptions Options) Valid(RolloutPresetRequest request)
    {
        var v = new ApiValidator().Check(request.Name?.Trim().Length is > 0 and <= 200, "name", "A name, at most 200 characters.")
            .Check(request.Options is not null, "options", "The preset's options.");
        if (request.Options is { } o)
        {
            RolloutRules.Validate(request.Kind, o, v);
        }
        v.ThrowIfInvalid();
        return (request.Name!.Trim(), RolloutRules.ForKind(request.Kind, request.Options!));
    }

    private static RolloutPresetItem Preset(RolloutPresetEntity p) =>
        new(p.Id, p.Kind, p.Name, RolloutRules.ReadOptions(p.Options, p.Kind), p.IsDefault, p.ChangedAt, p.ChangedByName);

    /// <summary>"canary 1, waves of 5, 2 at a time, 10 min between waves, any time, back within 5 min, stable 10 min, no reboot".</summary>
    public static string Describe(RolloutOptions o) =>
        $"canary {o.Canary}, waves of {o.WaveSize}{(o.WavePercent ? " %" : "")}, {o.Concurrency} at a time, {o.PauseMinutes} min between waves, {RolloutRules.WindowText(o.Window)}, "
        + $"back within {o.BackMinutes} min, stable {o.StableMinutes} min, "
        + (o.Reboot == RolloutReboot.Never ? "no reboot" : $"reboot {(o.OnlyWhenNeeded ? "when needed, " : "")}{(o.Reboot == RolloutReboot.NextAllowed ? "at the next allowed time" : "as soon as allowed")}")
        + $", {(o.OnFailure == RolloutOnFailure.Pause ? "pause" : "stop")} after {o.StopAfter}{(o.StopAfterPercent ? " %" : "")} failed";

    // --- the plan -------------------------------------------------------------------------------------------------------------------

    private sealed record Planned(RolloutPreviewServer View, int Wave);

    private sealed record Plan(string Name, RolloutOptions Options, RolloutServers Servers, string? Windows, string? Linux, OsUpgradeMode? Mode,
        IReadOnlyList<Planned> Taken, IReadOnlyList<RolloutPreviewServer> Skipped, int Estimate, IReadOnlyList<string> Notes);

    private sealed record ZoneOnly(ZonePart? Time);

    private sealed record ZonePart(string? TimeZone);

    /// <summary>
    /// The servers a request takes, in order and waves, and the ones it skips with why (§8.4.1): excluded; another platform; disabled; in another
    /// rollout that hasn't ended; not possible (an older agent, what the machine doesn't allow, with the line that would; OS updates off); on the
    /// version already, or with nothing pending (only when chosen by name); a full upgrade that would remove packages, unless that is wanted.
    /// </summary>
    private async Task<Plan> PlanAsync(PnmtdDbContext db, RolloutRequest request, CancellationToken ct)
    {
        var kind = request.Kind;
        var options = await OptionsAsync(db, request, ct);
        var spec = request.Servers ?? new RolloutServers();
        var v = new ApiValidator()
            .Check(request.Name is null || request.Name.Trim().Length <= 200, "name", "At most 200 characters.")
            .Check(spec.Ids is null || spec.Ids.Count <= RolloutRules.MaxServers, "servers.ids", $"At most {RolloutRules.MaxServers} servers.")
            .Check(spec.Platforms is null || spec.Platforms.All(Enum.IsDefined), "servers.platforms", "Windows or Linux.")
            .Check(Enum.IsDefined(spec.OsFilter), "servers.osFilter", "Pending, Security or HighRisk.");
        v.ThrowIfInvalid();
        var settings = await db.AgentSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == AgentSettingsEntity.SingletonId, ct);
        var offered = AgentVersionService.Resolve(settings?.WindowsAgentVersion, settings?.LinuxAgentVersion);
        var ids = spec.Ids?.Distinct().ToList();
        var chosen = ids is { Count: > 0 };
        var query = db.Agents.AsNoTracking().Include(a => a.Sensor).ThenInclude(s => s.Parent)
            .Where(a => AgentPlatformInfo.SensorTypes.Contains(a.Sensor.Type) && a.RevokedAt == null && a.UninstalledAt == null);
        if (chosen)
        {
            query = query.Where(a => ids!.Contains(a.SensorId));
        }
        else
        {
            var platforms = kind == RolloutKind.OsUpdate ? [AgentPlatform.Linux] : spec.Platforms is { Count: > 0 } p ? p.ToList() : [AgentPlatform.Windows, AgentPlatform.Linux];
            query = query.Where(a => platforms.Contains(a.Platform));
            if (spec.LocationId is { } location)
            {
                var within = await WithinAsync(db, location, ct);
                query = query.Where(a => a.Sensor.Parent.LocationId != null && within.Contains(a.Sensor.Parent.LocationId!.Value));
            }
            if (spec.Importances is { Count: > 0 } importances)
            {
                var list = importances.ToList();
                query = query.Where(a => list.Contains(a.Sensor.Importance ?? a.Sensor.Parent.Importance));
            }
        }
        var agents = await query.ToListAsync(ct);
        var sensorIds = agents.Select(a => a.SensorId).ToList();
        var locationIds = agents.Select(a => a.Sensor.Parent.LocationId).Where(l => l is not null).Select(l => l!.Value).Distinct().ToList();
        var locations = await db.Locations.AsNoTracking().Where(l => locationIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        var zones = new Dictionary<Guid, string?>();
        foreach (var row in await db.AgentSections.AsNoTracking().Where(s => sensorIds.Contains(s.SensorId) && s.Section == SectionNames.System)
                     .Select(s => new { s.SensorId, s.Content }).ToListAsync(ct))
        {
            zones[row.SensorId] = AgentSections.Parse<ZoneOnly>(row.Content)?.Time?.TimeZone;
        }
        var busy = await db.RolloutTargets.AsNoTracking().Where(t => sensorIds.Contains(t.SensorId) && Busy.Contains(t.State))
            .Join(db.Rollouts.Where(r => r.State != RolloutState.Done), t => t.RolloutId, r => r.Id, (t, r) => new { t.SensorId, r.Name, r.State })
            .ToListAsync(ct);
        var mode = kind == RolloutKind.OsUpdate ? options.Mode : (OsUpgradeMode?)null;
        var removals = new Dictionary<Guid, AptPlan?>();
        var highRisk = new Dictionary<Guid, int>();
        var os = osOptions.CurrentValue;
        if (kind == RolloutKind.OsUpdate)
        {
            foreach (var row in await db.AgentSections.AsNoTracking().Where(s => sensorIds.Contains(s.SensorId) && s.Section == SectionNames.OsUpdates)
                         .Select(s => new { s.SensorId, s.Content }).ToListAsync(ct))
            {
                var section = AgentSections.Parse<OsUpdatesSection>(row.Content);
                removals[row.SensorId] = mode == OsUpgradeMode.FullUpgrade ? section?.FullUpgrade : section?.Upgrade;
            }
            if (spec.OsFilter == RolloutOsFilter.HighRisk)
            {
                var now = Clock.UtcNow;
                foreach (var f in await db.OsUpdateFindings.AsNoTracking().Where(f => sensorIds.Contains(f.SensorId) && f.ResolvedAt == null && f.Rating == OsFindingRating.HighRisk)
                             .ToListAsync(ct))
                {
                    if (!f.IsAcknowledged(now))
                    {
                        highRisk[f.SensorId] = highRisk.GetValueOrDefault(f.SensorId) + 1;
                    }
                }
            }
        }
        var excluded = (spec.Excluded ?? []).ToHashSet();
        var taken = new List<(RolloutPreviewServer View, Importance Importance, string? Location, int Listed)>();
        var skipped = new List<RolloutPreviewServer>();
        var offline = 0;
        foreach (var a in agents)
        {
            var connected = a.Connected && hub.IsConnected(a.SensorId);
            var importance = a.Sensor.Importance ?? a.Sensor.Parent.Importance;
            var location = a.Sensor.Parent.LocationId is { } l ? locations.GetValueOrDefault(l) : null;
            var label = $"{a.Sensor.Parent.Name} / {a.Sensor.Name}";
            var zone = ServerClock.Resolve(zones.GetValueOrDefault(a.SensorId), null).Name;
            var to = kind == RolloutKind.AgentUpdate ? offered.For(a.Platform) : null;
            var plan = removals.GetValueOrDefault(a.SensorId);
            var view = new RolloutPreviewServer(a.SensorId, label, a.Platform, location, importance, connected, zone, a.AgentVersion, to,
                kind == RolloutKind.OsUpdate ? a.PendingUpdates : null, kind == RolloutKind.OsUpdate ? a.PendingSecurity : null,
                mode == OsUpgradeMode.FullUpgrade ? plan?.Removals ?? [] : [], mode == OsUpgradeMode.FullUpgrade ? plan?.RemovalsHash ?? AptPlan.HashOf([]) : null, null);
            string? reason = null;
            var listed = true;
            if (excluded.Contains(a.SensorId))
            {
                reason = "Excluded from this rollout.";
            }
            else if (kind == RolloutKind.OsUpdate && a.Platform != AgentPlatform.Linux)
            {
                reason = "OS updates are for Linux servers.";
            }
            else if (!a.Sensor.Enabled || !a.Sensor.Parent.Enabled)
            {
                reason = "The server's sensor or its host is disabled.";
            }
            else if (busy.FirstOrDefault(b => b.SensorId == a.SensorId) is { } other)
            {
                reason = $"In the rollout \"{other.Name}\" ({Words(other.State)}): a server is in one rollout at a time.";
            }
            else if (kind == RolloutKind.AgentUpdate)
            {
                if (a.AgentVersion == to || !AgentVersionService.IsOutdated(a.AgentVersion, to!))
                {
                    reason = a.AgentVersion == to ? $"Runs {to} already." : $"Runs {a.AgentVersion}, newer than {to}.";
                    listed = chosen || (!spec.OutdatedOnly && a.AgentVersion != to);
                }
                else if (AgentRemoteRules.UpdateRefusal(a, connected, to!) is { Code: not "agent_offline" and not "same_version" } refusal)
                {
                    reason = refusal.Message;
                }
            }
            else
            {
                reason = OsRefusal(a, os, options);
                if (reason is null)
                {
                    var pending = spec.OsFilter switch
                    {
                        RolloutOsFilter.Security => a.PendingSecurity > 0,
                        RolloutOsFilter.HighRisk => highRisk.GetValueOrDefault(a.SensorId) > 0,
                        _ => a.PendingUpdates > 0,
                    };
                    if (!pending)
                    {
                        reason = spec.OsFilter switch
                        {
                            RolloutOsFilter.Security => "No security update pending.",
                            RolloutOsFilter.HighRisk => "No high-risk finding open.",
                            _ => "Nothing pending.",
                        };
                        listed = chosen;
                    }
                    else if (mode == OsUpgradeMode.FullUpgrade && view.Removals.Count > 0 && !options.IncludeRemovals)
                    {
                        reason = $"Its full upgrade would remove {string.Join(", ", view.Removals.Take(10))}{(view.Removals.Count > 10 ? $" and {view.Removals.Count - 10} more" : "")} "
                                 + "(servers whose upgrade removes packages are skipped).";
                    }
                }
            }
            if (reason is not null)
            {
                if (listed)
                {
                    skipped.Add(view with { Reason = reason });
                }
                continue;
            }
            if (!connected)
            {
                offline++;
            }
            taken.Add((view, importance, location, chosen ? ids!.IndexOf(a.SensorId) : 0));
        }
        var ordered = (options.Order switch
        {
            RolloutOrder.LeastImportantFirst => taken.OrderBy(t => t.Importance).ThenBy(t => t.View.Name, StringComparer.OrdinalIgnoreCase),
            RolloutOrder.ByLocation => taken.OrderBy(t => t.Location is null).ThenBy(t => t.Location, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.View.Name, StringComparer.OrdinalIgnoreCase),
            _ => taken.OrderBy(t => t.Listed).ThenBy(t => t.View.Name, StringComparer.OrdinalIgnoreCase),
        }).ToList();
        var planned = ordered.Select((t, i) => new Planned(t.View, RolloutRules.WaveOf(options, i, ordered.Count))).ToList();
        var notes = new List<string>();
        string? windows = null, linux = null;
        if (kind == RolloutKind.AgentUpdate)
        {
            windows = planned.Any(p => p.View.Platform == AgentPlatform.Windows) ? offered.Windows : null;
            linux = planned.Any(p => p.View.Platform == AgentPlatform.Linux) ? offered.Linux : null;
            notes.Add($"The agents get {Versions(windows, linux)}, pinned: if PNMT offers another version meanwhile, the rollout pauses.");
        }
        else
        {
            notes.Add($"apt-get {(mode == OsUpgradeMode.FullUpgrade ? "full-upgrade" : "upgrade --with-new-pkgs")} on every server"
                      + (options.ListsFirst ? ", after apt-get update just before it." : "."));
            if (mode == OsUpgradeMode.FullUpgrade)
            {
                notes.Add("Each run repeats the removals shown here; a server whose removals changed is refused (removals changed), not failed.");
            }
        }
        if (offline > 0)
        {
            notes.Add($"{Count(offline, "server")} offline now: {options.Offline switch { RolloutOffline.Skip => "skipped at their turn", RolloutOffline.WaitHours => $"waited for at most {options.OfflineHours} h", _ => "taken when they are back, until the rollout ends" }}.");
        }
        if (options.Window is { } w)
        {
            notes.Add($"Only {RolloutRules.WindowText(w)}, in each server's local time.");
        }
        var estimate = RolloutRules.EstimateMinutes(kind, options, planned.GroupBy(p => p.Wave).Select(g => g.Count()));
        var name = request.Name?.Trim() is { Length: > 0 } given ? given
            : kind == RolloutKind.AgentUpdate
                ? planned.Count == 1 ? $"{planned[0].View.Name} to {planned[0].View.To}" : $"Agents to {Versions(windows, linux)}"
                : planned.Count == 1 ? $"{planned[0].View.Name}: OS {RolloutRules.ModeText(options.Mode)}"
                    : $"OS {RolloutRules.ModeText(options.Mode)}, {Clock.LocalNow.ToString("d MMM HH:mm", CultureInfo.InvariantCulture)}";
        return new Plan(name, options, spec with { Ids = ids }, windows, linux, mode, planned, skipped.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList(), estimate, notes);
    }

    /// <summary>The request's options: its own, else its preset's, else the kind's <i>Default</i> preset, else the built-in defaults; checked.</summary>
    private static async Task<RolloutOptions> OptionsAsync(PnmtdDbContext db, RolloutRequest request, CancellationToken ct)
    {
        var v = new ApiValidator().Check(Enum.IsDefined(request.Kind), "kind", "AgentUpdate or OsUpdate.");
        v.ThrowIfInvalid();
        var options = request.Options;
        if (options is null)
        {
            var preset = request.PresetId is { } id
                ? await db.RolloutPresets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.Kind == request.Kind, ct) ?? throw ApiException.NotFound("Preset")
                : await db.RolloutPresets.AsNoTracking().FirstOrDefaultAsync(p => p.Kind == request.Kind && p.IsDefault, ct);
            options = preset is null ? RolloutOptions.Defaults(request.Kind) : RolloutRules.ReadOptions(preset.Options, request.Kind);
        }
        RolloutRules.Validate(request.Kind, options, v);
        v.ThrowIfInvalid();
        return RolloutRules.ForKind(request.Kind, options);
    }

    /// <summary>Why an OS update isn't possible on a server (§8.4.1, "not possible"), with what allows it; null when it is.</summary>
    public static string? OsRefusal(AgentEntity a, OsUpdatesOptions os, RolloutOptions options)
    {
        if (!os.Enabled)
        {
            return "OS updates are off in PNMT (OsUpdates__Enabled=false).";
        }
        if (!a.OsUpdatesEnabled)
        {
            return "OS updates are off for this server in PNMT: its Settings tab switches them on.";
        }
        if (!a.Capabilities.Contains(AgentCapabilities.OsUpdates))
        {
            return $"The agent doesn't know OS updates yet: update it to {ServerInfo.Version} (pnmt-agent update).";
        }
        var rights = ServerRights.Read(a.Rights);
        if (ServerRights.IsRefused(rights))
        {
            return "/etc/pnmt-agent/config.yaml is refused on the server: it grants PNMT nothing.";
        }
        var granted = rights?.OsUpdates;
        var allowed = options.Mode == OsUpgradeMode.FullUpgrade ? granted?.FullUpgrade : granted?.Upgrade;
        return allowed == true ? null
            : $"Not allowed on the server: os_updates.{(options.Mode == OsUpgradeMode.FullUpgrade ? "full_upgrade" : "upgrade")}: true in /etc/pnmt-agent/config.yaml allows it.";
    }

    private static async Task<HashSet<Guid>> WithinAsync(PnmtdDbContext db, Guid location, CancellationToken ct)
    {
        var all = await db.Locations.AsNoTracking().Select(l => new { l.Id, l.ParentId }).ToListAsync(ct);
        var within = new HashSet<Guid> { location };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var l in all.Where(l => l.ParentId is { } p && within.Contains(p) && !within.Contains(l.Id)))
            {
                within.Add(l.Id);
                added = true;
            }
        }
        return within;
    }

    // --- views ----------------------------------------------------------------------------------------------------------------------

    private static async Task<List<RolloutItem>> ItemsAsync(PnmtdDbContext db, IReadOnlyList<RolloutEntity> rollouts, CancellationToken ct)
    {
        var ids = rollouts.Select(r => r.Id).ToList();
        var targets = (await db.RolloutTargets.AsNoTracking().Where(t => ids.Contains(t.RolloutId)).ToListAsync(ct)).ToLookup(t => t.RolloutId);
        var now = Clock.UtcNow;
        return rollouts.Select(r => Item(r, targets[r.Id].ToList(), RolloutRules.ReadOptions(r.Options, r.Kind), now)).ToList();
    }

    public static RolloutCounts CountsOf(IReadOnlyCollection<RolloutTargetEntity> targets) => new(targets.Count,
        targets.Count(t => t.State == RolloutTargetState.Done),
        targets.Count(t => t.Active),
        targets.Count(t => t.State == RolloutTargetState.Waiting),
        targets.Count(t => t.State is RolloutTargetState.Failed or RolloutTargetState.RolledBack || (t.State == RolloutTargetState.Refused && t.Failure)),
        targets.Count(t => t.State is RolloutTargetState.Skipped or RolloutTargetState.Offline || (t.State == RolloutTargetState.Refused && !t.Failure)));

    private static RolloutItem Item(RolloutEntity r, IReadOnlyCollection<RolloutTargetEntity> targets, RolloutOptions options, DateTime now)
    {
        DateTime? end = null;
        if (!r.Ended)
        {
            var waiting = targets.Where(t => t.State == RolloutTargetState.Waiting).GroupBy(t => t.Wave).Select(g => g.Count());
            var minutes = RolloutRules.EstimateMinutes(r.Kind, options, waiting) + (targets.Any(t => t.Active) ? RolloutRules.ServerMinutes(r.Kind, options) / 2 : 0);
            end = (r.State == RolloutState.Scheduled && r.StartAt > now ? r.StartAt.Value : now).AddMinutes(minutes);
        }
        return new RolloutItem(r.Id, r.Kind, r.Name, r.State, r.Kind == RolloutKind.AgentUpdate ? Versions(r.WindowsVersion, r.LinuxVersion) : null, r.Mode, CountsOf(targets),
            r.CreatedByName, r.CreatedAt, r.StartAt, r.StartedAt, r.EndedAt, end, r.NeedsPerson, r.Reason);
    }

    /// <summary>"1.35.0", "Linux 1.35.0, Windows 1.34.2".</summary>
    public static string Versions(string? windows, string? linux) =>
        windows is null ? linux ?? "–" : linux is null || linux == windows ? windows : $"Linux {linux}, Windows {windows}";

    public static string Words(RolloutState state) => state.ToString().ToLowerInvariant();

    public static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static AuditTarget Target(RolloutEntity r) => AuditTarget.Of(AuditTargets.Rollout, r.Id, r.Name);

    private static async Task<RolloutEntity> RolloutAsync(PnmtdDbContext db, Guid id, RolloutActor by, CancellationToken ct)
    {
        var rollout = await db.Rollouts.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Rollout");
        Require(rollout.Kind, by);
        return rollout;
    }
}

/// <summary>A rollout's timeline (§8.4.3).</summary>
public static class RolloutLog
{
    public static void Add(PnmtdDbContext db, Guid rolloutId, RolloutLogKind kind, string message, Guid? sensorId = null) =>
        db.RolloutLog.Add(new RolloutLogEntity { Id = Guid.NewGuid(), RolloutId = rolloutId, At = Clock.UtcNow, Kind = kind, Message = Cuts.Cut(message, 2000), SensorId = sensorId });
}
