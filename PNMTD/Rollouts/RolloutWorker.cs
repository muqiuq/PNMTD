using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Agents;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.OsUpdates;
using PNMTD.Services.Domain;
using PNMTD.Tasks.Helpers;

namespace PNMTD.Rollouts;

/// <summary>
/// Runs the rollouts (docs/fix-run1-plan.md §8.4.2): a round every 10 s (and at once when nudged), one at a time (<see cref="RunGuard"/>), its state
/// all in the database, so a restart of PNMTD goes on where it stopped. Per rollout:
/// <list type="number">
/// <item>a scheduled one starts at its time;</item>
/// <item>each server on the way is followed: the agent update's request (<see cref="AgentRemoteUpdates"/>) or the OS update's runs (the lists,
///   then the upgrade, through <see cref="OsUpdatesService"/> as a person's run); back, then <i>Stable</i> (heartbeats, no 451/461, no rollback),
///   then the <i>State</i>, <i>Services</i> and <i>Diagnostics</i> checks, then the reboot through <see cref="ServerReboots"/>;</item>
/// <item>failures that reach <i>Stop after</i> pause it (935) or stop it (435); a changed agent version pauses it;</item>
/// <item>the next servers start as the wave, the pause between waves, <i>At the same time</i>, each server's window and its being online
///   allow, never while another update runs on the server;</item>
/// <item>it ends when every server has.</item>
/// </list>
/// Then the system sensor <i>Rollouts</i>. Registered as a hosted service with <c>Rollouts:Worker</c> (by default as the background tasks); the
/// tests call <see cref="RoundAsync"/>.
/// </summary>
public sealed class RolloutWorker(
    IDbContextFactory<PnmtdDbContext> dbs,
    AgentHub hub,
    AgentKeyStore keys,
    AgentRemoteUpdates updates,
    ServerReboots reboots,
    IServiceScopeFactory scopes,
    IOptionsMonitor<OsUpdatesOptions> osOptions,
    RolloutSensor sensor,
    ILogger<RolloutWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>After PNMTD starts, the agents reconnect before the first round judges them offline or late.</summary>
    public static readonly TimeSpan AfterStart = TimeSpan.FromSeconds(90);

    /// <summary>The states the worker follows a server in, whatever its rollout's state.</summary>
    public static readonly RolloutTargetState[] OnTheWay =
    [
        RolloutTargetState.Lists, RolloutTargetState.Requested, RolloutTargetState.Downloading, RolloutTargetState.Installing, RolloutTargetState.Running,
        RolloutTargetState.Stable, RolloutTargetState.Checking, RolloutTargetState.Rebooting,
    ];

    private readonly RunGuard guard = new();
    private readonly SemaphoreSlim wake = new(0, 1);

    /// <summary>When this process started following: PNMTD's own downtime is no server's gap, nor its lateness.</summary>
    private DateTime since = DateTime.MinValue;

    /// <summary>A round soon, after a person's change (a new rollout, Resume).</summary>
    public void Nudge()
    {
        try
        {
            if (wake.CurrentCount == 0)
            {
                wake.Release();
            }
        }
        catch (SemaphoreFullException)
        {
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(AfterStart, stoppingToken);
        since = Clock.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RoundAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "A rollout round failed");
            }
            await wake.WaitAsync(Every, stoppingToken);
        }
    }

    /// <summary>One round over every rollout that hasn't ended or still has servers on the way, then the system sensor. False when one runs already.</summary>
    public async Task<bool> RoundAsync(CancellationToken ct)
    {
        if (!guard.TryEnter())
        {
            return false;
        }
        try
        {
            List<Guid> ids;
            await using (var db = await dbs.CreateDbContextAsync(ct))
            {
                ids = await db.Rollouts.AsNoTracking()
                    .Where(r => r.State == RolloutState.Scheduled || r.State == RolloutState.Running || r.State == RolloutState.Paused
                                || db.RolloutTargets.Any(t => t.RolloutId == r.Id && OnTheWay.Contains(t.State)))
                    .OrderBy(r => r.CreatedAt).Select(r => r.Id).ToListAsync(ct);
            }
            foreach (var id in ids)
            {
                try
                {
                    await StepAsync(id, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Rollout {Id}: the round failed", id);
                }
            }
            await sensor.RefreshAsync(ct);
            return true;
        }
        finally
        {
            guard.Exit();
        }
    }

    /// <summary>A rollout's round: what one needs, with the targets it changes tracked.</summary>
    private sealed class Run(PnmtdDbContext db, RolloutEntity rollout, RolloutOptions options, DateTime now, DateTime since)
    {
        public PnmtdDbContext Db { get; } = db;

        /// <summary>Times before this process followed don't count against a server (PNMTD was down).</summary>
        public DateTime Since { get; } = since;

        /// <summary>The later of a server's own time and <see cref="Since"/>.</summary>
        public DateTime From(DateTime? at)
        {
            var a = at ?? Now;
            return a > Since ? a : Since;
        }

        public RolloutEntity Rollout { get; set; } = rollout;

        public RolloutOptions Options { get; } = options;

        public DateTime Now { get; } = now;

        public List<RolloutTargetEntity> Failed { get; } = [];

        public Dictionary<Guid, ServerClock.Zone> Zones { get; } = [];

        /// <summary>To the agent and in PNMT's records: <i>rollout "Night", started by Anna Muster (amuster)</i>.</summary>
        public AgentRequester By => new(Rollout.CreatedById, Cuts.Cut($"rollout \"{Rollout.Name}\", started by {Rollout.CreatedByName}", 200));

        public bool Agent => Rollout.Kind == RolloutKind.AgentUpdate;

        public void Log(RolloutLogKind kind, string message, Guid? sensorId = null) => RolloutLog.Add(Db, Rollout.Id, kind, message, sensorId);
    }

    private async Task StepAsync(Guid id, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var rollout = await db.Rollouts.AsNoTracking().SingleAsync(r => r.Id == id, ct);
        var run = new Run(db, rollout, RolloutRules.ReadOptions(rollout.Options, rollout.Kind), Clock.UtcNow, since);
        if (rollout.State == RolloutState.Scheduled)
        {
            if ((rollout.StartAt ?? rollout.CreatedAt) > run.Now)
            {
                return;
            }
            if (await SetStateAsync(run, [RolloutState.Scheduled], RolloutState.Running, null, false, ct) == 0)
            {
                return;
            }
            await db.Rollouts.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.StartedAt, run.Now).SetProperty(r => r.ResumedAt, run.Now), ct);
            run.Log(RolloutLogKind.Info, "Started at its time.");
            await db.SaveChangesAsync(ct);
            rollout = await db.Rollouts.AsNoTracking().SingleAsync(r => r.Id == id, ct);
            run.Rollout = rollout;
        }
        if (rollout.State == RolloutState.Stopped)
        {
            await SkipWaitingAsync(db, id, "The rollout was stopped.", run.Now, ct);
        }
        var targets = await db.RolloutTargets.Where(t => t.RolloutId == id).OrderBy(t => t.Wave).ThenBy(t => t.Position).ToListAsync(ct);
        foreach (var t in targets.Where(t => t.Active).ToList())
        {
            await FollowAsync(run, t, ct);
            await db.SaveChangesAsync(ct);
        }
        // A person may have paused or stopped it meanwhile.
        run.Rollout = await db.Rollouts.AsNoTracking().SingleAsync(r => r.Id == id, ct);
        if (run.Rollout.State == RolloutState.Running && !await FailuresAsync(run, targets, ct) && !await VersionChangedAsync(run, targets, ct))
        {
            await StartNextAsync(run, targets, ct);
            // A server refused at its start counts at once.
            if (!await FailuresAsync(run, targets, ct))
            {
                await EndAsync(run, targets, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        var counts = RolloutService.CountsOf(targets);
        if (counts.Done != rollout.DoneCount || counts.Failed != rollout.FailedCount || counts.Skipped != rollout.SkippedCount || counts.Total != rollout.Total)
        {
            await db.Rollouts.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.DoneCount, counts.Done).SetProperty(r => r.FailedCount, counts.Failed)
                .SetProperty(r => r.SkippedCount, counts.Skipped).SetProperty(r => r.Total, counts.Total), ct);
        }
    }

    // --- following a server (§8.4.2) -----------------------------------------------------------------------------------------------

    private async Task FollowAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        switch (t.State)
        {
            case RolloutTargetState.Lists:
                await ListsAsync(run, t, ct);
                break;
            case RolloutTargetState.Requested or RolloutTargetState.Downloading or RolloutTargetState.Installing or RolloutTargetState.Running:
                if (run.Agent)
                {
                    await AgentUpdateAsync(run, t, ct);
                }
                else
                {
                    await UpgradeAsync(run, t, ct);
                }
                break;
            case RolloutTargetState.Stable:
                await StableAsync(run, t, ct);
                break;
            case RolloutTargetState.Checking:
                await DiagnosticsAsync(run, t, ct);
                break;
            case RolloutTargetState.Rebooting:
                await RebootingAsync(run, t, ct);
                break;
        }
    }

    /// <summary>Agent updates: the agent's steps, then the outcome its next hello reports; not back on the version within <i>Back</i> fails it.</summary>
    private async Task AgentUpdateAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var u = t.UpdateId is { } id ? await run.Db.AgentRemoteUpdates.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        if (u is null)
        {
            Fail(run, t, RolloutTargetState.Failed, "Its update request is gone.");
            return;
        }
        switch (u.State)
        {
            case AgentRemoteUpdateState.Updated:
                t.BackAt = u.FinishedAt ?? run.Now;
                run.Log(RolloutLogKind.Server, $"{t.Name}: back on {t.ToVersion}.", t.SensorId);
                Stable(run, t, t.BackAt.Value);
                await StableAsync(run, t, ct);
                return;
            case AgentRemoteUpdateState.RolledBack:
                Fail(run, t, RolloutTargetState.RolledBack, $"Rolled back: {u.Message ?? "the new version didn't run"}");
                return;
            case AgentRemoteUpdateState.Refused:
                Fail(run, t, RolloutTargetState.Refused, $"Refused by the server: {u.Message}");
                return;
            case AgentRemoteUpdateState.Failed or AgentRemoteUpdateState.Lost:
                Fail(run, t, RolloutTargetState.Failed, u.Message ?? "The update failed.");
                return;
        }
        var state = u.State switch
        {
            AgentRemoteUpdateState.Downloading or AgentRemoteUpdateState.Verified => RolloutTargetState.Downloading,
            AgentRemoteUpdateState.Installing => RolloutTargetState.Installing,
            _ => RolloutTargetState.Requested,
        };
        if (state != t.State)
        {
            t.State = state;
            t.StateAt = run.Now;
        }
        if (run.Now - run.From(t.StartedAt) > TimeSpan.FromMinutes(run.Options.BackMinutes))
        {
            Fail(run, t, RolloutTargetState.Failed, $"Not back on {t.ToVersion} within {run.Options.BackMinutes} min.");
        }
    }

    /// <summary>OS updates: <c>apt-get update</c> first; when it ended well, the upgrade.</summary>
    private async Task ListsAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var lists = t.ListsRunId is { } id ? await run.Db.OsUpdateRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) : null;
        if (lists is null)
        {
            Fail(run, t, RolloutTargetState.Failed, "Its apt-get update run is gone.");
            return;
        }
        if (!lists.Finished)
        {
            if (run.Now - run.From(t.StartedAt) > TimeSpan.FromMinutes(run.Options.BackMinutes))
            {
                Fail(run, t, RolloutTargetState.Failed, $"apt-get update didn't end within {run.Options.BackMinutes} min; it goes on on the server.");
            }
            return;
        }
        if (lists.State is OsUpdateState.Succeeded or OsUpdateState.Warnings)
        {
            await StartUpgradeAsync(run, t, ct);
            return;
        }
        Fail(run, t, RolloutTargetState.Failed, $"apt-get update {lists.State.ToString().ToLowerInvariant()}: {lists.Message ?? "no reason given"}");
    }

    /// <summary>
    /// OS updates: the upgrade's run to its end. Never killed: past <i>Back</i> the server fails and the run goes on; <i>Warnings</i> is done
    /// or failed as the option says; <i>Failed</i> and <i>Lost</i> fail; a refusal for changed removals isn't a failure.
    /// </summary>
    private async Task UpgradeAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var upgrade = t.RunId is { } id ? await run.Db.OsUpdateRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) : null;
        if (upgrade is null)
        {
            Fail(run, t, RolloutTargetState.Failed, "Its run is gone.");
            return;
        }
        if (!upgrade.Finished)
        {
            if (upgrade.State == OsUpdateState.Running && t.State != RolloutTargetState.Running)
            {
                t.State = RolloutTargetState.Running;
                t.StateAt = run.Now;
            }
            if (run.Now - run.From(upgrade.StartedAt ?? t.StartedAt) > TimeSpan.FromMinutes(run.Options.BackMinutes))
            {
                Fail(run, t, RolloutTargetState.Failed, $"The run didn't end within {run.Options.BackMinutes} min; it goes on on the server (PNMT never stops it).");
            }
            return;
        }
        t.Outcome = upgrade.State;
        switch (upgrade.State)
        {
            case OsUpdateState.Succeeded:
            case OsUpdateState.Warnings when !run.Options.WarningsFail:
                t.BackAt = upgrade.FinishedAt ?? run.Now;
                run.Log(RolloutLogKind.Server, $"{t.Name}: apt-get {RolloutRules.ModeText(run.Options.Mode)} {(upgrade.State == OsUpdateState.Warnings ? "ended with warnings" : "succeeded")}.",
                    t.SensorId);
                Stable(run, t, t.BackAt.Value);
                await StableAsync(run, t, ct);
                return;
            case OsUpdateState.Warnings:
                Fail(run, t, RolloutTargetState.Failed, $"The run ended with warnings: {upgrade.Message ?? "see its log"}");
                return;
            case OsUpdateState.Refused:
                Refusal(run, t, upgrade.Message);
                return;
            case OsUpdateState.Lost:
                Fail(run, t, RolloutTargetState.Failed, $"The run was lost: {upgrade.Message ?? "the server never reported its end"}");
                return;
            default:
                Fail(run, t, RolloutTargetState.Failed, $"The run failed: {upgrade.Message ?? $"exit code {upgrade.ExitCode}"}");
                return;
        }
    }

    /// <summary>
    /// <i>Stable</i> (§8.4.1): for N minutes heartbeats arrive, no 451/461, and an agent stays on its new version; then <i>State</i> (not
    /// worse than before), <i>Services</i> (OS updates: every service that ran before runs), and <i>Diagnostics</i>.
    /// </summary>
    private async Task StableAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var db = run.Db;
        var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == t.SensorId, ct);
        if (agent is null)
        {
            Fail(run, t, RolloutTargetState.Failed, "The server is gone.");
            return;
        }
        var from = t.StableFrom ?? t.BackAt ?? run.Now;
        var seen = run.From(agent.LastSeenAt is { } s && s > from ? s : from);
        if (run.Now - seen > RolloutRules.HeartbeatGap)
        {
            Fail(run, t, RolloutTargetState.Failed, $"No heartbeat for {(int)(run.Now - seen).TotalMinutes} min{(t.Rebooted ? " after its reboot" : " since it came back")}.");
            return;
        }
        var problemCode = AgentPlatformInfo.Of(agent.Platform).ProblemCode;
        if (await db.Events.AsNoTracking().Where(e => e.SensorId == t.SensorId && e.Created >= from && e.Code == problemCode).OrderBy(e => e.Created)
                .Select(e => e.Message).FirstOrDefaultAsync(ct) is { } problem)
        {
            Fail(run, t, RolloutTargetState.Failed, $"An agent problem ({problemCode}) since it came back: {problem}");
            return;
        }
        if (run.Agent && agent.AgentVersion != t.ToVersion)
        {
            Fail(run, t, RolloutTargetState.RolledBack, $"Runs {agent.AgentVersion} again, not {t.ToVersion}.");
            return;
        }
        if (run.Now < from.AddMinutes(run.Options.StableMinutes))
        {
            return;
        }
        t.StableAt = run.Now;
        if (run.Options.StateCheck && t.StateBefore is { } before
            && await db.Events.AsNoTracking().Where(e => e.SensorId == t.SensorId).OrderByDescending(e => e.Created).Select(e => new { e.Code, e.Message })
                .FirstOrDefaultAsync(ct) is { } current
            && RolloutRules.Severity(current.Code) > RolloutRules.Severity(before))
        {
            Fail(run, t, RolloutTargetState.Failed, $"Worse than before its update: {current.Code} {current.Message} (it was {before}).");
            return;
        }
        if (!run.Agent && run.Options.ServicesCheck && t.ServicesBefore.Count > 0 && await RunningServicesAsync(db, t.SensorId, ct) is { } running)
        {
            var stopped = t.ServicesBefore.Where(x => !running.Contains(x)).ToList();
            if (stopped.Count > 0)
            {
                Fail(run, t, RolloutTargetState.Failed,
                    $"Ran before its update and doesn't now: {string.Join(", ", stopped.Take(10))}{(stopped.Count > 10 ? $" and {stopped.Count - 10} more" : "")}.");
                return;
            }
        }
        if (run.Options.DiagnosticsCheck)
        {
            await StartDiagnosticsAsync(run, t, ct);
            return;
        }
        await AfterChecksAsync(run, t, ct);
    }

    /// <summary><i>Diagnostics</i>: the sets assigned to the server run now, as <i>Run now</i> does, and have to pass. None assigned passes.</summary>
    private async Task StartDiagnosticsAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var db = run.Db;
        var assignments = await db.DiagnosticAssignments.AsNoTracking().Where(a => a.TargetSensorId == t.SensorId && a.Enabled).ToListAsync(ct);
        if (assignments.Count == 0)
        {
            await AfterChecksAsync(run, t, ct);
            return;
        }
        if (hub.Connection(t.SensorId) is not { } connection)
        {
            Fail(run, t, RolloutTargetState.Failed, "Offline when its diagnostics should run.");
            return;
        }
        var ids = new List<Guid>();
        foreach (var a in assignments)
        {
            var diagnostic = new DiagnosticRunEntity
            {
                Id = Guid.NewGuid(), AssignmentId = a.Id, SensorId = a.SensorId, Trigger = "rollout", RequestedBy = Cuts.Cut(run.By.Name, 200), StartedAt = run.Now,
            };
            db.DiagnosticRuns.Add(diagnostic);
            await db.SaveChangesAsync(ct);
            try
            {
                var answer = await connection.RequestAsync(keys, AgentMessageTypes.RunDiagnostics, new RunDiagnosticsRequest(a.Id, diagnostic.Id), TimeSpan.FromSeconds(30), ct);
                if (AgentJson.Deserialize<Ack>(answer) is { Ok: false } refused)
                {
                    diagnostic.Outcome = DiagnosticOutcome.Error;
                    diagnostic.FinishedAt = Clock.UtcNow;
                    diagnostic.Summary = Cuts.Cut($"The agent refused: {refused.Error}", 1000);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                diagnostic.Outcome = DiagnosticOutcome.Error;
                diagnostic.FinishedAt = Clock.UtcNow;
                diagnostic.Summary = "The agent didn't answer within 30 s.";
            }
            ids.Add(diagnostic.Id);
        }
        t.DiagnosticRuns = ids;
        t.DiagnosticsStartedAt = run.Now;
        t.State = RolloutTargetState.Checking;
        t.StateAt = run.Now;
        run.Log(RolloutLogKind.Server, $"{t.Name}: stable; its diagnostics run.", t.SensorId);
        await DiagnosticsAsync(run, t, ct);
    }

    private async Task DiagnosticsAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var ids = t.DiagnosticRuns.ToList();
        var results = await run.Db.DiagnosticRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        if (results.FirstOrDefault(r => r.Outcome is DiagnosticOutcome.Fail or DiagnosticOutcome.Error) is { } failed)
        {
            Fail(run, t, RolloutTargetState.Failed, $"Diagnostics: {failed.Summary ?? "a check failed"}");
            return;
        }
        if (results.Count == ids.Count && results.All(r => r.Outcome == DiagnosticOutcome.Pass))
        {
            await AfterChecksAsync(run, t, ct);
            return;
        }
        if (run.Now - (t.DiagnosticsStartedAt ?? run.Now) > RolloutRules.DiagnosticsWithin)
        {
            Fail(run, t, RolloutTargetState.Failed, $"No diagnostics result within {RolloutRules.DiagnosticsWithin.TotalMinutes:0} min.");
        }
    }

    /// <summary>
    /// After the checks (§8.4.1, <i>After the update</i>): done, or the reboot PNMT asks for (never; at the next allowed time; as soon as allowed;
    /// OS updates only when the server needs one). After the reboot, the checks again before it counts as done (<i>After a reboot</i>).
    /// </summary>
    private async Task AfterChecksAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var o = run.Options;
        if (t.Rebooted || o.Reboot == RolloutReboot.Never)
        {
            Done(run, t, t.Rebooted ? "Rebooted and checked again." : null);
            return;
        }
        if (!run.Agent && o.OnlyWhenNeeded && !await RebootNeededAsync(run.Db, t, ct))
        {
            Done(run, t, null);
            return;
        }
        try
        {
            var result = await reboots.RequestAsync(t.SensorId, $"rollout \"{run.Rollout.Name}\"", run.By, ct);
            t.State = RolloutTargetState.Rebooting;
            t.StateAt = run.Now;
            t.RebootRequestedAt = run.Now;
            t.RebootAt = result.At;
            t.RebootText = Cuts.Cut(result.Anytime ? "within a minute" : $"{result.AtText} server time", 100);
            run.Log(RolloutLogKind.Server, $"{t.Name}: stable; reboot asked for: {(result.Anytime ? "within a minute" : $"{result.AtText} server time")}.", t.SensorId);
        }
        catch (ApiException e)
        {
            Done(run, t, $"It needs a reboot, which PNMT couldn't ask for: {e.Message}");
        }
    }

    /// <summary>The reboot waited for: the boot time moves; then the checks again, or done. A reboot cancelled or never coming ends it.</summary>
    private async Task RebootingAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var agent = await run.Db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == t.SensorId, ct);
        if (agent is null)
        {
            Fail(run, t, RolloutTargetState.Failed, "The server is gone.");
            return;
        }
        var requested = t.RebootRequestedAt ?? t.StateAt;
        if (agent.BootTime is { } boot && boot > requested.AddMinutes(-1))
        {
            t.RebootedAt = boot;
            run.Log(RolloutLogKind.Server, $"{t.Name}: rebooted.", t.SensorId);
            if (run.Options.ChecksAfterReboot)
            {
                t.Rebooted = true;
                Stable(run, t, run.Now);
            }
            else
            {
                Done(run, t, "Rebooted.");
            }
            return;
        }
        if (agent.PendingReboot is null && run.Now - requested > TimeSpan.FromMinutes(2))
        {
            Done(run, t, "Its reboot was cancelled (on the server or in PNMT): it didn't reboot.");
            return;
        }
        var by = (t.RebootAt ?? requested).AddMinutes(Math.Max(15, run.Options.BackMinutes));
        if (run.Now > by)
        {
            Fail(run, t, RolloutTargetState.Failed, $"Not rebooted: it should have {t.RebootText ?? "at its next allowed time"}.");
        }
    }

    // --- starting servers (§8.4.1, §8.4.2) ------------------------------------------------------------------------------------------

    private static bool Deferred(RolloutOptions o, RolloutTargetEntity t) => t.State == RolloutTargetState.Waiting && t.OfflineSince is not null && o.Offline != RolloutOffline.Skip;

    /// <summary>On the way and holding a place of <i>At the same time</i>: a reboot at the next allowed time doesn't (it waits for the server's time).</summary>
    private static bool Holding(RolloutOptions o, RolloutTargetEntity t) => t.Active && !(t.State == RolloutTargetState.Rebooting && o.Reboot == RolloutReboot.NextAllowed);

    private static bool Settled(RolloutOptions o, RolloutTargetEntity t) => t.Ended || (t.Active && !Holding(o, t)) || Deferred(o, t);

    private async Task StartNextAsync(Run run, List<RolloutTargetEntity> targets, CancellationToken ct)
    {
        var o = run.Options;
        var taken = targets.Where(t => t.Wave > 0).ToList();
        foreach (var t in taken.Where(t => Deferred(o, t) && o.Offline == RolloutOffline.WaitHours && run.Now - t.OfflineSince > TimeSpan.FromHours(o.OfflineHours)
                     && !hub.IsConnected(t.SensorId)))
        {
            Offline(run, t, $"Offline for more than {o.OfflineHours} h.");
        }
        var active = taken.Count(t => Holding(o, t));
        if (active >= o.Concurrency)
        {
            return;
        }
        // Servers that were offline at their turn go first once they are back.
        var candidates = taken.Where(t => Deferred(o, t) && hub.IsConnected(t.SensorId)).ToList();
        if (taken.Where(t => !Settled(o, t)).Select(t => (int?)t.Wave).Min() is { } wave)
        {
            var inWave = taken.Where(t => t.Wave == wave).ToList();
            var started = inWave.Any(t => t.StartedAt is not null || t.Ended || t.OfflineSince is not null);
            var before = taken.Where(t => t.Wave < wave).ToList();
            var opens = before.Count == 0 || started ? run.Now
                : before.Select(t => t.EndedAt ?? t.RebootRequestedAt ?? t.OfflineSince ?? t.StateAt).Max().AddMinutes(o.PauseMinutes);
            if (run.Now >= opens)
            {
                candidates.AddRange(inWave.Where(t => t.State == RolloutTargetState.Waiting && !Deferred(o, t)));
            }
        }
        foreach (var t in candidates)
        {
            if (active >= o.Concurrency)
            {
                break;
            }
            var first = !taken.Any(x => x.Wave == t.Wave && x.StartedAt is not null) && t.OfflineSince is null;
            if (await TryStartAsync(run, t, ct))
            {
                active++;
                if (first)
                {
                    run.Log(RolloutLogKind.Info, $"{RolloutRules.WaveLabel(o, t.Wave)} started.");
                }
            }
            await run.Db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// A server's start, if now is its time: online (or as <i>Offline servers</i> says), in its window (its local time), nothing else updating it
    /// (another rollout; an OS update for an agent update, an agent update for an OS update). True when it started and holds a place.
    /// </summary>
    private async Task<bool> TryStartAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var db = run.Db;
        if (!hub.IsConnected(t.SensorId))
        {
            Unreachable(run, t);
            return false;
        }
        if (run.Options.Window is { } window)
        {
            if (!run.Zones.TryGetValue(t.SensorId, out var zone))
            {
                var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == t.SensorId, ct);
                run.Zones[t.SensorId] = zone = agent is null ? ServerClock.Resolve(null, null) : await ServerClock.OfAsync(db, agent, ct);
            }
            if (!RolloutRules.InWindow(window, ServerClock.LocalNow(zone, run.Now)))
            {
                Waits(run, t, $"Waits for its window, {RolloutRules.WindowText(window)} server time ({zone.Name}).");
                return false;
            }
        }
        if (await db.RolloutTargets.AnyAsync(x => x.SensorId == t.SensorId && x.RolloutId != t.RolloutId && OnTheWay.Contains(x.State), ct))
        {
            Waits(run, t, "Waits: another rollout updates it.");
            return false;
        }
        if (run.Agent && await db.OsUpdateRuns.AnyAsync(r => r.SensorId == t.SensorId && (r.State == OsUpdateState.Requested || r.State == OsUpdateState.Running), ct))
        {
            Waits(run, t, "Waits for the OS update that runs on it.");
            return false;
        }
        if (!run.Agent && await db.AgentRemoteUpdates.AnyAsync(u => u.SensorId == t.SensorId && u.FinishedAt == null, ct))
        {
            Waits(run, t, "Waits: its agent is updating.");
            return false;
        }
        t.StateBefore = await db.Events.AsNoTracking().Where(e => e.SensorId == t.SensorId).OrderByDescending(e => e.Created).Select(e => (int?)e.Code).FirstOrDefaultAsync(ct);
        return run.Agent ? await StartAgentAsync(run, t, ct) : await StartOsAsync(run, t, ct);
    }

    private async Task<bool> StartAgentAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var agent = await run.Db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == t.SensorId, ct);
        var version = t.Platform == AgentPlatform.Linux ? run.Rollout.LinuxVersion : run.Rollout.WindowsVersion;
        if (agent is null || version is null)
        {
            Skip(run, t, "The server is gone.");
            return false;
        }
        t.FromVersion = Cuts.CutOrNull(agent.AgentVersion, 50);
        t.ToVersion = version;
        if (agent.AgentVersion == version)
        {
            Skip(run, t, $"Runs {version} already.");
            return false;
        }
        AgentRemoteUpdateEntity row;
        try
        {
            row = await updates.RequestAsync(t.SensorId, version, run.By, ct);
        }
        catch (ApiException e) when (e.Code == "agent_offline")
        {
            Unreachable(run, t);
            return false;
        }
        catch (ApiException e) when (e.Code is "update_in_progress" or "os_update_running")
        {
            Waits(run, t, e.Message);
            return false;
        }
        catch (ApiException e) when (e.Code == "version_not_offered")
        {
            // VersionChangedAsync pauses it in the next round.
            Waits(run, t, e.Message);
            return false;
        }
        catch (ApiException e)
        {
            Skip(run, t, $"Not possible now: {e.Message}");
            return false;
        }
        Started(run, t);
        t.UpdateId = row.Id;
        if (row.State is AgentRemoteUpdateState.Refused or AgentRemoteUpdateState.Lost)
        {
            Fail(run, t, row.State == AgentRemoteUpdateState.Refused ? RolloutTargetState.Refused : RolloutTargetState.Failed,
                row.State == AgentRemoteUpdateState.Refused ? $"Refused by the server: {row.Message}" : row.Message ?? "No answer.");
            return false;
        }
        t.State = RolloutTargetState.Requested;
        t.StateAt = run.Now;
        run.Log(RolloutLogKind.Server, $"{t.Name}: agent {t.FromVersion} → {version} requested.", t.SensorId);
        return true;
    }

    private async Task<bool> StartOsAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var agent = await run.Db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == t.SensorId, ct);
        if (agent is null)
        {
            Skip(run, t, "The server is gone.");
            return false;
        }
        if (RolloutService.OsRefusal(agent, osOptions.CurrentValue, run.Options) is { } refusal)
        {
            Skip(run, t, refusal);
            return false;
        }
        var services = run.Options.ServicesCheck ? (await RunningServicesAsync(run.Db, t.SensorId, ct))?.Order(StringComparer.Ordinal).ToList() ?? [] : [];
        var lists = run.Options.ListsFirst && ServerRights.Read(agent.Rights)?.OsUpdates?.Update == true;
        if (!lists)
        {
            t.ServicesBefore = services;
            return await StartUpgradeAsync(run, t, ct);
        }
        if (await StartRunAsync(run, t, OsUpdateKind.Update, null, null, ct) is not { } started)
        {
            return false;
        }
        Started(run, t);
        t.ServicesBefore = services;
        t.ListsRunId = started.RunId;
        if (started.State is OsUpdateState.Refused or OsUpdateState.Lost)
        {
            Fail(run, t, started.State == OsUpdateState.Refused ? RolloutTargetState.Refused : RolloutTargetState.Failed, $"apt-get update: {started.Message ?? "no answer"}");
            return false;
        }
        t.State = RolloutTargetState.Lists;
        t.StateAt = run.Now;
        run.Log(RolloutLogKind.Server, $"{t.Name}: apt-get update first.", t.SensorId);
        return true;
    }

    /// <summary>The upgrade in the rollout's mode, a full upgrade with the removals the preview showed.</summary>
    private async Task<bool> StartUpgradeAsync(Run run, RolloutTargetEntity t, CancellationToken ct)
    {
        var mode = run.Options.Mode;
        if (await StartRunAsync(run, t, OsUpdateKind.Upgrade, mode, mode == OsUpgradeMode.FullUpgrade ? t.RemovalsHash ?? AptPlan.HashOf([]) : null, ct) is not { } started)
        {
            return false;
        }
        if (t.StartedAt is null)
        {
            Started(run, t);
        }
        t.RunId = started.RunId;
        switch (started.State)
        {
            case OsUpdateState.Refused:
                Refusal(run, t, started.Message);
                return false;
            case OsUpdateState.Lost:
                Fail(run, t, RolloutTargetState.Failed, started.Message ?? "No answer.");
                return false;
        }
        t.State = started.State == OsUpdateState.Running ? RolloutTargetState.Running : RolloutTargetState.Requested;
        t.StateAt = run.Now;
        run.Log(RolloutLogKind.Server, $"{t.Name}: apt-get {(mode == OsUpgradeMode.FullUpgrade ? "full-upgrade" : "upgrade")} started.", t.SensorId);
        return true;
    }

    /// <summary>A run through <see cref="OsUpdatesService"/>, as a person's in the rollout's name; null when it can't start now (the server's reason noted).</summary>
    private async Task<OsUpdateStarted?> StartRunAsync(Run run, RolloutTargetEntity t, OsUpdateKind kind, OsUpgradeMode? mode, string? removalsHash, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var os = scope.ServiceProvider.GetRequiredService<OsUpdatesService>();
        try
        {
            return await os.StartForAsync(t.SensorId, kind, mode, removalsHash, run.Rollout.CreatedById, run.By.Name, ct);
        }
        catch (AgentOfflineException)
        {
            if (t.StartedAt is null)
            {
                Unreachable(run, t);
            }
            return null;
        }
        catch (ApiException e) when (e.Code is "run_in_progress" or "agent_updating")
        {
            Waits(run, t, e.Message);
            return null;
        }
        catch (ApiException e)
        {
            if (t.StartedAt is null)
            {
                Skip(run, t, $"Not possible now: {e.Message}");
            }
            else
            {
                Fail(run, t, RolloutTargetState.Failed, $"Its upgrade couldn't start: {e.Message}");
            }
            return null;
        }
    }

    /// <summary>The agent's refusal of a run: changed removals aren't a failure (§8.4.4), nothing to install is done, anything else is.</summary>
    private static void Refusal(Run run, RolloutTargetEntity t, string? message)
    {
        if (message?.StartsWith("The plan changed", StringComparison.Ordinal) == true)
        {
            Fail(run, t, RolloutTargetState.Refused, $"Refused (removals changed): {message} A new preview takes it again.", failure: false);
        }
        else if (message?.StartsWith("Nothing to install", StringComparison.Ordinal) == true)
        {
            Done(run, t, "Nothing to install: it was up to date.");
        }
        else
        {
            Fail(run, t, RolloutTargetState.Refused, $"Refused by the server: {message ?? "no reason given"}");
        }
    }

    // --- problems, the version, the end (§8.4.1, §8.4.2) ----------------------------------------------------------------------------

    /// <summary>
    /// The failures of this round reaching <i>Stop after</i> (counted since the start or the last resume; N, or N % of the servers done or failed):
    /// with <i>pause</i> it pauses and waits for a person (935); with <i>go on</i> it stops (435). Answers whether it halted.
    /// </summary>
    private async Task<bool> FailuresAsync(Run run, List<RolloutTargetEntity> targets, CancellationToken ct)
    {
        if (run.Failed.Count == 0)
        {
            return false;
        }
        var since = run.Rollout.ResumedAt ?? run.Rollout.StartedAt ?? run.Rollout.CreatedAt;
        var failures = targets.Where(t => t.Failure && t.EndedAt >= since).ToList();
        var finished = targets.Count(t => t.Wave > 0 && (t.State == RolloutTargetState.Done || t.Failure));
        if (!RolloutRules.Reached(run.Options, failures.Count, finished))
        {
            return false;
        }
        var names = string.Join("; ", failures.Take(5).Select(t => $"{t.Name} {Words(t.State)}: {t.Reason}"));
        var reason = Cuts.Cut($"After {RolloutService.Count(failures.Count, "failure")}: {names}{(failures.Count > 5 ? $"; and {failures.Count - 5} more" : "")}", 1000);
        if (run.Options.OnFailure == RolloutOnFailure.Pause)
        {
            if (await SetStateAsync(run, [RolloutState.Running], RolloutState.Paused, reason, true, ct) > 0)
            {
                run.Log(RolloutLogKind.Problem, $"Paused {char.ToLowerInvariant(reason[0])}{reason[1..]}. It waits for a person: Resume, Retry failed or Stop.");
            }
            return true;
        }
        if (await SetStateAsync(run, [RolloutState.Running], RolloutState.Stopped, reason, true, ct) > 0)
        {
            foreach (var t in targets.Where(t => t.State == RolloutTargetState.Waiting))
            {
                Skip(run, t, "The rollout stopped after failures.", log: false);
            }
            run.Log(RolloutLogKind.Problem, $"Stopped {char.ToLowerInvariant(reason[0])}{reason[1..]}.");
        }
        return true;
    }

    /// <summary>§8.4.1: the version is pinned; PNMT offering another one to a platform with servers still to go pauses the rollout.</summary>
    private async Task<bool> VersionChangedAsync(Run run, List<RolloutTargetEntity> targets, CancellationToken ct)
    {
        if (!run.Agent)
        {
            return false;
        }
        var settings = await run.Db.AgentSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == AgentSettingsEntity.SingletonId, ct);
        var offered = AgentVersionService.Resolve(settings?.WindowsAgentVersion, settings?.LinuxAgentVersion);
        var changes = new List<string>();
        foreach (var (platform, pinned) in new[] { (AgentPlatform.Windows, run.Rollout.WindowsVersion), (AgentPlatform.Linux, run.Rollout.LinuxVersion) })
        {
            if (pinned is not null && pinned != offered.For(platform) && targets.Any(t => t.Platform == platform && t.State == RolloutTargetState.Waiting))
            {
                changes.Add($"PNMT offers {offered.For(platform)} to {platform} agents now, not {pinned}");
            }
        }
        if (changes.Count == 0)
        {
            return false;
        }
        var reason = $"{string.Join("; ", changes)}. Resume takes the new version.";
        if (await SetStateAsync(run, [RolloutState.Running], RolloutState.Paused, reason, true, ct) > 0)
        {
            run.Log(RolloutLogKind.Problem, $"Paused: {reason}");
        }
        return true;
    }

    /// <summary>Every server ended (the ones offline at their turn too, with <i>wait until the rollout ends</i>): done.</summary>
    private async Task EndAsync(Run run, List<RolloutTargetEntity> targets, CancellationToken ct)
    {
        var o = run.Options;
        var taken = targets.Where(t => t.Wave > 0).ToList();
        if (taken.Any(t => t.Active) || taken.Any(t => t.State == RolloutTargetState.Waiting && !Deferred(o, t)))
        {
            return;
        }
        var deferred = taken.Where(t => Deferred(o, t)).ToList();
        if (deferred.Count > 0 && o.Offline == RolloutOffline.WaitHours)
        {
            return;
        }
        foreach (var t in deferred)
        {
            Offline(run, t, "Still offline when the others were done.");
        }
        if (await SetStateAsync(run, [RolloutState.Running], RolloutState.Done, null, false, ct) > 0)
        {
            var counts = RolloutService.CountsOf(targets);
            run.Log(RolloutLogKind.Info, $"Done: {counts.Done} of {counts.Total} updated, {counts.Failed} failed, {counts.Skipped} skipped.");
        }
    }

    // --- a server's state ----------------------------------------------------------------------------------------------------------

    private static void Started(Run run, RolloutTargetEntity t)
    {
        t.StartedAt = run.Now;
        t.OfflineSince = null;
        t.Reason = null;
        t.QuietUntil = run.Options.Quiet ? run.Now.AddMinutes(run.Options.QuietMinutes) : null;
    }

    private static void Stable(Run run, RolloutTargetEntity t, DateTime from)
    {
        t.State = RolloutTargetState.Stable;
        t.StateAt = run.Now;
        t.StableFrom = from;
    }

    private static void End(Run run, RolloutTargetEntity t, RolloutTargetState state, string? reason)
    {
        t.State = state;
        t.StateAt = run.Now;
        t.EndedAt = run.Now;
        t.Reason = Cuts.CutOrNull(reason, 1000);
        if (t.QuietUntil is { } until && until > run.Now)
        {
            t.QuietUntil = run.Now;
        }
    }

    private static void Done(Run run, RolloutTargetEntity t, string? note)
    {
        End(run, t, RolloutTargetState.Done, note);
        run.Log(RolloutLogKind.Server, $"{t.Name}: done{(note is null ? "." : $": {note}")}", t.SensorId);
    }

    private static void Fail(Run run, RolloutTargetEntity t, RolloutTargetState state, string reason, bool failure = true)
    {
        End(run, t, state, reason);
        t.Failure = failure;
        if (failure)
        {
            run.Failed.Add(t);
        }
        run.Log(failure ? RolloutLogKind.Problem : RolloutLogKind.Server, $"{t.Name} {Words(state)}: {reason}", t.SensorId);
    }

    private static void Skip(Run run, RolloutTargetEntity t, string reason, bool log = true)
    {
        End(run, t, RolloutTargetState.Skipped, reason);
        if (log)
        {
            run.Log(RolloutLogKind.Server, $"{t.Name} skipped: {reason}", t.SensorId);
        }
    }

    private static void Offline(Run run, RolloutTargetEntity t, string reason)
    {
        End(run, t, RolloutTargetState.Offline, reason);
        run.Log(RolloutLogKind.Server, $"{t.Name} offline: {reason}", t.SensorId);
    }

    /// <summary>Offline at its turn: skipped, or waited for (<i>Offline servers</i>).</summary>
    private static void Unreachable(Run run, RolloutTargetEntity t)
    {
        var o = run.Options;
        if (o.Offline == RolloutOffline.Skip)
        {
            Offline(run, t, "Offline at its turn: skipped.");
            return;
        }
        if (t.OfflineSince is null)
        {
            t.OfflineSince = run.Now;
            t.Reason = o.Offline == RolloutOffline.WaitHours ? $"Offline at its turn: waited for, at most {o.OfflineHours} h." : "Offline at its turn: taken when it is back.";
            run.Log(RolloutLogKind.Server, $"{t.Name}: offline at its turn; the others go on.", t.SensorId);
        }
    }

    /// <summary>What a waiting server waits for, logged once.</summary>
    private static void Waits(Run run, RolloutTargetEntity t, string why)
    {
        if (t.Reason == why)
        {
            return;
        }
        t.Reason = Cuts.Cut(why, 1000);
        run.Log(RolloutLogKind.Server, $"{t.Name}: {char.ToLowerInvariant(why[0])}{why[1..]}", t.SensorId);
    }

    private static string Words(RolloutTargetState state) => state switch
    {
        RolloutTargetState.RolledBack => "rolled back",
        _ => state.ToString().ToLowerInvariant(),
    };

    /// <summary>A server back to waiting, for <i>Retry failed</i> and the <i>Retry</i> option: what its last try left goes.</summary>
    public static void Reset(RolloutTargetEntity t, DateTime now)
    {
        t.State = RolloutTargetState.Waiting;
        t.StateAt = now;
        t.Reason = null;
        t.Failure = false;
        t.Retried = true;
        t.OfflineSince = null;
        t.StartedAt = t.BackAt = t.StableFrom = t.StableAt = t.RebootRequestedAt = t.RebootAt = t.RebootedAt = t.EndedAt = t.QuietUntil = t.DiagnosticsStartedAt = null;
        t.RebootText = null;
        t.StateBefore = null;
        t.UpdateId = t.ListsRunId = t.RunId = null;
        t.Outcome = null;
        t.ServicesBefore = [];
        t.DiagnosticRuns = [];
        t.Rebooted = false;
    }

    /// <summary>The servers that haven't started, skipped: the rollout stopped.</summary>
    public static Task<int> SkipWaitingAsync(PnmtdDbContext db, Guid rolloutId, string reason, DateTime now, CancellationToken ct) =>
        db.RolloutTargets.Where(t => t.RolloutId == rolloutId && t.State == RolloutTargetState.Waiting)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.State, RolloutTargetState.Skipped).SetProperty(t => t.StateAt, now).SetProperty(t => t.EndedAt, now)
                .SetProperty(t => t.Reason, reason), ct);

    /// <summary>Compare-and-set: the rollout's state changes only from one of <paramref name="from"/>.</summary>
    private static Task<int> SetStateAsync(Run run, RolloutState[] from, RolloutState to, string? reason, bool needsPerson, CancellationToken ct)
    {
        var now = run.Now;
        var rows = run.Db.Rollouts.Where(r => r.Id == run.Rollout.Id && from.Contains(r.State));
        return to is RolloutState.Stopped or RolloutState.Done
            ? rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.State, to).SetProperty(r => r.StateAt, now).SetProperty(r => r.Reason, reason)
                .SetProperty(r => r.NeedsPerson, needsPerson).SetProperty(r => r.EndedAt, now), ct)
            : rows.ExecuteUpdateAsync(u => u.SetProperty(r => r.State, to).SetProperty(r => r.StateAt, now).SetProperty(r => r.Reason, reason)
                .SetProperty(r => r.NeedsPerson, needsPerson), ct);
    }

    /// <summary>The services running now, from the Linux agent's <i>services</i> section; null without one.</summary>
    private static async Task<HashSet<string>?> RunningServicesAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct) =>
        (await AgentSections.ReadAsync<LinuxServicesSection>(db, sensorId, SectionNames.Services, ct))?.Services
        .Where(s => s.ActiveState == "active" && s.SubState == "running").Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary><i>Only when the server needs one</i>: its run says a reboot is required, or its os-updates section does (<c>/run/reboot-required</c>).</summary>
    private static async Task<bool> RebootNeededAsync(PnmtdDbContext db, RolloutTargetEntity t, CancellationToken ct)
    {
        if (t.RunId is { } id && await db.OsUpdateRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.Summary).SingleOrDefaultAsync(ct) is { } summary
            && OsUpdateRuns.ReadSummary(summary)?.RebootRequired == true)
        {
            return true;
        }
        return (await AgentSections.ReadAsync<OsUpdatesSection>(db, t.SensorId, SectionNames.OsUpdates, ct))?.RebootRequired == true;
    }
}
