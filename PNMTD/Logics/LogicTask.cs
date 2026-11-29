using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Availability;
using PNMTD.Cookie;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Models.Enums;
using PNMTD.Rollouts;
using PNMTD.Tasks.Helpers;

namespace PNMTD.Logics;

/// <summary>
/// The logic task (docs/logic-plan.md §7.1): every Logic:IntervalSeconds, and at once on a nudge (Logic:Nudge), one run at a time. A run:
/// <list type="number">
/// <item><b>The safety net:</b> waiting and open runs of a logic that is off or gone, or of a sensor that is gone, end without their end
///   actions (the API ends them too when it switches a logic off).</item>
/// <item><b>Due runs:</b> an ended run's end actions after a restart; a run whose actions were cut off (the missing ones only, §7.3); a
///   wait that is over (the conditions, then the actions, or <i>not met</i>); an escalation step (§4.5).</item>
/// <item><b>Expired runs:</b> open longer than Logic:MaxOpenHours, ended with their end actions.</item>
/// <item><b>Hand-overs:</b> the oldest Logic:BatchSize not handled, each against every enabled logic in the page's order (§7.1 step 3).</item>
/// <item><b>Cleanup</b> hourly (handled hand-overs and origins after 24 h) and at night (runs after Logic:KeepRunsDays), and the
///   <i>Logic</i> sensor (§7.5).</item>
/// </list>
/// A run that acts is saved before its first action, and each action's result as soon as it returns. While its actions are under way its
/// <see cref="LogicRunEntity.DueAt"/> is its start, so a run cut off by a stop is due at once after the restart. One logic failing records a
/// failed run and the next logic goes on. <c>LAST_LOGIC_TASK_RUN</c> is written every run.
/// </summary>
public sealed class LogicTask(IDbContextFactory<PnmtdDbContext> dbs, LogicCatalog catalog, ILogicActionRunner runner, LogicSensor sensor,
    AvailabilityPlan plan, IOptionsMonitor<LogicOptions> options, ILogger<LogicTask> logger) : IHostedService, IDisposable
{
    /// <summary>States of a run whose actions ran: the rate guard counts them (§7.4), the cooldown looks at them (§4.5).</summary>
    public static readonly LogicRunState[] Acted = [LogicRunState.Open, LogicRunState.Done, LogicRunState.Ended, LogicRunState.Nobody, LogicRunState.Failed];

    private static readonly LogicRunState[] Live = [LogicRunState.Waiting, LogicRunState.Open];

    private readonly SemaphoreSlim running = new(1, 1);
    private readonly RunGuard guard = new();
    private Timer? timer;
    private CancellationTokenSource? stopping;
    private int pumping;
    private int dirty;
    private DateTime lastHourly = DateTime.MinValue;
    private DateOnly? lastNightly;
    private DateTime lastSensor = DateTime.MinValue;
    private string? lastLogics;

    /// <summary>What the last run did, for the tests and the log.</summary>
    internal LogicTaskRun? Last { get; private set; }

    /// <summary>A hand-over was saved: run now rather than at the next tick (Logic:Nudge). Only a started task runs (BackgroundTasks:Enabled).</summary>
    public void Nudge()
    {
        if (!options.CurrentValue.Nudge || stopping is not { IsCancellationRequested: false })
        {
            return;
        }
        Volatile.Write(ref dirty, 1);
        if (Interlocked.CompareExchange(ref pumping, 1, 0) == 0)
        {
            _ = Task.Run(PumpAsync);
        }
    }

    /// <summary>Runs while nudges keep coming; a nudge during a run is taken by the next one, straight after.</summary>
    private async Task PumpAsync()
    {
        var token = stopping?.Token ?? CancellationToken.None;
        try
        {
            while (Interlocked.Exchange(ref dirty, 0) == 1 && !token.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception e)
                {
                    logger.LogError(e, "The logic task failed");
                }
            }
        }
        finally
        {
            Volatile.Write(ref pumping, 0);
            if (Volatile.Read(ref dirty) == 1 && !token.IsCancellationRequested && Interlocked.CompareExchange(ref pumping, 1, 0) == 0)
            {
                _ = Task.Run(PumpAsync);
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        stopping = new CancellationTokenSource();
        var interval = TimeSpan.FromSeconds(options.CurrentValue.Interval);
        timer = new Timer(_ => Tick(), null, interval, interval);
        logger.LogInformation("Starting the logic task, every {Seconds} s", interval.TotalSeconds);
        return Task.CompletedTask;
    }

    private void Tick()
    {
        if (!guard.TryEnter())
        {
            return;
        }
        try
        {
            RunOnceAsync(stopping?.Token ?? CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (stopping?.IsCancellationRequested == true)
        {
        }
        catch (Exception e)
        {
            logger.LogError(e, "The logic task failed");
        }
        finally
        {
            guard.Exit();
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        timer?.Change(Timeout.Infinite, 0);
        stopping?.Cancel();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        timer?.Dispose();
        stopping?.Dispose();
    }

    /// <summary>One run (§7.1); the tests call it directly. The number of hand-overs handled.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await running.WaitAsync(ct);
        try
        {
            var o = options.CurrentValue;
            var stats = new LogicTaskRun();
            await using (var db = await dbs.CreateDbContextAsync(ct))
            {
                db.UpdateKeyValueTimestampToNow(KeyValueKeyEnums.LAST_LOGIC_TASK_RUN);
            }
            var logics = await catalog.EnabledAsync(ct);
            await SafetyNetAsync(stats, ct);
            await DueAsync(logics, stats, ct);
            await ExpireAsync(o, stats, ct);
            await HandOversAsync(logics, o, stats, ct);
            await CleanAsync(o, ct);
            var set = string.Join(",", logics.Select(l => l.Id));
            if (stats.Touched || set != lastLogics || Clock.UtcNow - lastSensor >= TimeSpan.FromMinutes(1) || Clock.UtcNow < lastSensor)
            {
                await sensor.RefreshAsync(ct);
                lastSensor = Clock.UtcNow;
                lastLogics = set;
            }
            if (stats.TooOld > 0)
            {
                logger.LogWarning("{Count} hand-overs were older than {Minutes} min: too old to act on", stats.TooOld, o.MaxEventAgeMinutes);
            }
            Last = stats;
            return stats.Handled;
        }
        finally
        {
            running.Release();
        }
    }

    private static DateTime Now() => LogicSteps.Micro(Clock.UtcNow);

    // --- 1. the safety net ------------------------------------------------------------------------------------------------------

    private async Task SafetyNetAsync(LogicTaskRun stats, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var enabled = db.Logics.Where(l => l.Enabled).Select(l => l.Id);
        var orphans = await db.LogicRuns.Where(r => !r.Test && Live.Contains(r.State)
            && (!enabled.Contains(r.LogicId) || !db.Sensors.Any(s => s.Id == r.SensorId))).ToListAsync(ct);
        foreach (var run in orphans)
        {
            var gone = !await db.Sensors.AnyAsync(s => s.Id == run.SensorId, ct);
            var why = gone ? "The sensor was deleted: ended without its end actions." : "The logic was switched off: ended without its end actions.";
            if (await LogicEnding.EndAsync(db, runner, run, null, endActions: false, why, Now(), ct))
            {
                stats.Touched = true;
            }
        }
    }

    // --- 2. due runs ------------------------------------------------------------------------------------------------------------

    private async Task DueAsync(IReadOnlyList<LogicEntry> logics, LogicTaskRun stats, CancellationToken ct)
    {
        List<Guid> due;
        var now = Now();
        await using (var db = await dbs.CreateDbContextAsync(ct))
        {
            due = await db.LogicRuns.Where(r => !r.Test && r.DueAt != null && r.DueAt <= now
                    && (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open || r.State == LogicRunState.Ended))
                .OrderBy(r => r.DueAt).Select(r => r.Id).ToListAsync(ct);
        }
        foreach (var id in due)
        {
            try
            {
                await DueRunAsync(id, logics, ct);
                stats.Touched = true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Logic run {Run}: its due work failed", id);
                await using var db = await dbs.CreateDbContextAsync(ct);
                // Not again every tick: a waiting run fails, an open one stops escalating; the run says why.
                var line = LogicTexts.Cut($"Failed: {e.Message}", LogicSteps.MaxDetail);
                await db.LogicRuns.Where(r => r.Id == id && r.State == LogicRunState.Waiting).ExecuteUpdateAsync(u => u
                    .SetProperty(r => r.State, LogicRunState.Failed).SetProperty(r => r.EndedAt, now).SetProperty(r => r.DueAt, (DateTime?)null)
                    .SetProperty(r => r.Detail, line), ct);
                await db.LogicRuns.Where(r => r.Id == id).ExecuteUpdateAsync(u => u.SetProperty(r => r.DueAt, (DateTime?)null).SetProperty(r => r.Detail, line), ct);
            }
        }
    }

    private async Task DueRunAsync(Guid id, IReadOnlyList<LogicEntry> logics, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var run = await db.LogicRuns.FirstOrDefaultAsync(r => r.Id == id, ct);
        var now = Now();
        if (run is null || run.DueAt is not { } dueAt || dueAt > now)
        {
            return;
        }
        var definition = LogicDefinitionShape.Read(run.Definition);
        if (run.State == LogicRunState.Ended)
        {
            // Its end actions were cut off by a stop.
            await LogicEnding.FinishAsync(db, runner, run, null, now, ct);
            return;
        }
        var mode = logics.FirstOrDefault(l => l.Id == run.LogicId)?.Mode
            ?? await db.Logics.Where(l => l.Id == run.LogicId).Select(l => (LogicMode?)l.Mode).FirstOrDefaultAsync(ct) ?? LogicMode.WhileItLasts;
        if (run.State == LogicRunState.Waiting)
        {
            var e = await LogicEvents.OfRunAsync(db, run, newest: false, ct);
            var calendar = await plan.CalendarAsync(ct);
            var conditions = await LogicConditions.CheckAsync(db, calendar, definition, run.LogicId, e, now, run.Id, ct);
            if (!conditions.Met)
            {
                var line = LogicTexts.Cut($"The wait was over; {conditions.NotMet}", LogicSteps.MaxDetail);
                await db.LogicRuns.Where(r => r.Id == run.Id && r.State == LogicRunState.Waiting).ExecuteUpdateAsync(u => u
                    .SetProperty(r => r.State, LogicRunState.NotMet).SetProperty(r => r.EndedAt, now).SetProperty(r => r.DueAt, (DateTime?)null)
                    .SetProperty(r => r.Detail, line), ct);
                await db.Entry(run).ReloadAsync(ct);
                await LogicSteps.ChangedAsync(db, run, ct);
                return;
            }
            var claimed = await db.LogicRuns.Where(r => r.Id == run.Id && r.State == LogicRunState.Waiting)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, LogicRunState.Open).SetProperty(r => r.DueAt, now), ct);
            await db.Entry(run).ReloadAsync(ct);
            if (claimed == 0)
            {
                return;
            }
            await LogicSteps.ChangedAsync(db, run, ct);
            await ActAsync(db, run, definition, mode, LogicEvents.Context(run, e, conditions.Count, now), ct);
            return;
        }
        if (!LogicSteps.ActionsDone(run, definition))
        {
            // Cut off by a stop (§7.3): only the missing actions.
            var e = await LogicEvents.OfRunAsync(db, run, newest: false, ct);
            await ActAsync(db, run, definition, mode, LogicEvents.Context(run, e, null, now), ct);
            return;
        }
        await EscalateAsync(db, run, definition, now, ct);
    }

    /// <summary>
    /// The run's missing actions, then its state: open while it lasts (with its first escalation due), else from its steps. Only while it is
    /// still open: <i>End now</i> may have ended it meanwhile.
    /// </summary>
    private async Task ActAsync(PnmtdDbContext db, LogicRunEntity run, LogicDefinition definition, LogicMode mode, LogicActionContext context,
        CancellationToken ct)
    {
        var steps = await LogicSteps.RunActionsAsync(db, runner, run, definition, context, ct);
        var now = Now();
        var lasts = mode == LogicMode.WhileItLasts;
        var state = lasts ? LogicRunState.Open : LogicSteps.Outcome(steps);
        DateTime? due = lasts && run.EscalationStep == 0 && LogicSteps.Escalating(definition) is { } x ? now.AddMinutes(x.Action.EscalateEveryMinutes!.Value) : null;
        DateTime? ended = lasts ? null : now;
        var detail = LogicSteps.Why(steps) ?? run.Detail;
        await db.LogicRuns.Where(r => r.Id == run.Id && r.State == LogicRunState.Open).ExecuteUpdateAsync(u => u.SetProperty(r => r.State, state)
            .SetProperty(r => r.DueAt, due).SetProperty(r => r.EndedAt, ended).SetProperty(r => r.Detail, detail), ct);
        await db.Entry(run).ReloadAsync(ct);
        await LogicSteps.ChangedAsync(db, run, ct);
    }

    /// <summary>
    /// The next escalation step (§4.5): the escalating action's chain one further, appended to the run's steps with its number. The chain
    /// ending (the runner's <i>skipped</i>) stops it; otherwise the next step is due after the same minutes.
    /// </summary>
    private async Task EscalateAsync(PnmtdDbContext db, LogicRunEntity run, LogicDefinition definition, DateTime now, CancellationToken ct)
    {
        if (run.State != LogicRunState.Open || LogicSteps.Escalating(definition) is not { } x)
        {
            await db.LogicRuns.Where(r => r.Id == run.Id && r.State == LogicRunState.Open)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.DueAt, (DateTime?)null), ct);
            return;
        }
        var steps = LogicRunItems.Steps(run.Steps);
        var step = run.EscalationStep + 1;
        var e = await LogicEvents.OfRunAsync(db, run, newest: false, ct);
        var context = LogicEvents.Context(run, e, null, now);
        var result = await LogicSteps.CallAsync(() => runner.EscalateAsync(context, x.Action, x.Index, step, steps, ct), x.Action.Kind, x.Index, step, ct);
        steps.Add(result);
        var json = LogicRunItems.Write(steps);
        // The chain ending stops it, and doesn't count as told. Only while it is still open: End now may have ended it meanwhile.
        var told = result.Outcome == LogicStepOutcome.Skipped ? run.EscalationStep : (short)step;
        DateTime? due = result.Outcome == LogicStepOutcome.Skipped ? null : now.AddMinutes(x.Action.EscalateEveryMinutes!.Value);
        await db.LogicRuns.Where(r => r.Id == run.Id && r.State == LogicRunState.Open).ExecuteUpdateAsync(u => u.SetProperty(r => r.Steps, json)
            .SetProperty(r => r.EscalationStep, told).SetProperty(r => r.DueAt, due), ct);
    }

    // --- 3. expired runs --------------------------------------------------------------------------------------------------------

    private async Task ExpireAsync(LogicOptions o, LogicTaskRun stats, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var now = Now();
        var hours = Math.Max(1, o.MaxOpenHours);
        var cutoff = now.AddHours(-hours);
        var expired = await db.LogicRuns.Where(r => !r.Test && r.State == LogicRunState.Open && r.StartedAt <= cutoff).ToListAsync(ct);
        foreach (var run in expired)
        {
            if (await LogicEnding.EndAsync(db, runner, run, null, endActions: true, $"Open longer than {hours} h: ended with its end actions.", now, ct))
            {
                stats.Touched = true;
            }
        }
    }

    // --- 4. hand-overs ----------------------------------------------------------------------------------------------------------

    private async Task HandOversAsync(IReadOnlyList<LogicEntry> logics, LogicOptions o, LogicTaskRun stats, CancellationToken ct)
    {
        List<LogicHandoffEntity> batch;
        IReadOnlyList<RolloutQuiet.Window> quiet;
        await using (var db = await dbs.CreateDbContextAsync(ct))
        {
            batch = await db.LogicHandoffs.AsNoTracking().Where(h => h.HandledAt == null).OrderBy(h => h.Id)
                .Take(Math.Clamp(o.BatchSize, 1, 10_000)).ToListAsync(ct);
            if (batch.Count == 0)
            {
                return;
            }
            quiet = RolloutQuiet.Load(db, Clock.UtcNow);
        }
        WorkingCalendar? calendar = null;
        foreach (var handoff in batch)
        {
            calendar ??= await plan.CalendarAsync(ct);
            try
            {
                await HandOverAsync(handoff, logics, o, quiet, calendar, stats, ct);
                stats.Handled++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // The database, most likely: the rest waits for the next run.
                logger.LogError(e, "Logic: the hand-over of event {Event} failed", handoff.EventId);
                return;
            }
        }
    }

    private async Task HandOverAsync(LogicHandoffEntity handoff, IReadOnlyList<LogicEntry> logics, LogicOptions o,
        IReadOnlyList<RolloutQuiet.Window> quiet, WorkingCalendar calendar, LogicTaskRun stats, CancellationToken ct)
    {
        var now = Now();
        var age = now - handoff.EventCreated;
        var tooOld = age > TimeSpan.FromMinutes(Math.Max(1, o.MaxEventAgeMinutes));
        await using var db = await dbs.CreateDbContextAsync(ct);
        var ev = await db.Events.AsNoTracking().Include(e => e.Sensor).ThenInclude(s => s.Parent).FirstOrDefaultAsync(e => e.Id == handoff.EventId, ct);
        if (ev is not null && !LogicHandover.IsLogicSensor(ev.Sensor))
        {
            var sensorRow = ev.Sensor;
            var previous = await PreviousEvent.OfAsync(db, sensorRow.Id, sensorRow.Type, ev.Id, ev.Created, ct);
            var origin = ev.Source?.StartsWith(LogicHandover.SourcePrefix, StringComparison.Ordinal) == true
                ? await db.LogicEventOrigins.AsNoTracking().FirstOrDefaultAsync(x => x.EventId == ev.Id, ct)
                : null;
            var work = new Work(ev, previous?.Code, origin?.Chain ?? [], LogicEvents.Of(ev.Id, sensorRow, sensorRow.Parent, ev.Code, ev.Message, ev.Created,
                previous?.Code, await LogicEvents.NamesPeopleAsync(db, sensorRow, ct)), new LogicNotifiedFacts(handoff.RulesFired, handoff.Reached), tooOld,
                age, quiet, calendar, o);
            var done = (await db.LogicRuns.AsNoTracking().Where(r => !r.Test && (r.EventId == ev.Id || r.EndedByEventId == ev.Id))
                .Select(r => r.LogicId).ToListAsync(ct)).ToHashSet();
            // The notification task's gates (§4.1): the sensor and its host enabled, the sensor not ignored, a timespan sensor's verdicts
            // only. An event they stop neither opens nor closes anything.
            var gated = !sensorRow.Enabled || sensorRow.Ignore || !sensorRow.Parent.Enabled || PreviousEvent.IsTimespanIntermediate(sensorRow.Type, ev.Code);
            var open = gated ? [] : (await db.LogicRuns.AsNoTracking().Where(r => r.SensorId == sensorRow.Id && !r.Test && Live.Contains(r.State))
                .Select(r => new { r.LogicId, r.Id }).ToListAsync(ct)).ToDictionary(r => r.LogicId, r => r.Id);
            foreach (var logic in gated ? [] : logics)
            {
                if (done.Contains(logic.Id))
                {
                    // Handled before a stop cut the hand-over off: never two runs for one event (§7.3).
                    continue;
                }
                try
                {
                    stats.Touched |= await LogicAsync(db, logic, logics, work, open.TryGetValue(logic.Id, out var run) ? run : null, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    logger.LogError(e, "Logic \"{Logic}\" failed on event {Event}", logic.Name, ev.Id);
                    await FailedAsync(logic, work, e, ct);
                    stats.Touched = true;
                }
                db.ChangeTracker.Clear();
            }
        }
        if (tooOld)
        {
            stats.TooOld++;
        }
        await db.LogicHandoffs.Where(h => h.Id == handoff.Id).ExecuteUpdateAsync(u => u.SetProperty(h => h.HandledAt, now)
            .SetProperty(h => h.Outcome, tooOld ? LogicHandoffOutcome.TooOld : LogicHandoffOutcome.Handled), ct);
    }

    /// <summary>What a hand-over brings to each logic.</summary>
    private sealed record Work(EventEntity Event, int? PreviousCode, Guid[] Chain, LogicEvent LogicEvent, LogicNotifiedFacts Notified, bool TooOld,
        TimeSpan Age, IReadOnlyList<RolloutQuiet.Window> Quiet, WorkingCalendar Calendar, LogicOptions Options);

    /// <summary>
    /// One logic on one event (§7.1 step 3.2), after the event's gates; <paramref name="openRun"/> is its waiting or open run on the sensor.
    /// True when it wrote or changed a run.
    /// </summary>
    private async Task<bool> LogicAsync(PnmtdDbContext db, LogicEntry logic, IReadOnlyList<LogicEntry> logics, Work w, Guid? openRun, CancellationToken ct)
    {
        var definition = logic.Definition;
        var ev = w.Event;
        var sensorRow = ev.Sensor;
        var host = sensorRow.Parent;
        // An open run is closed by its sensor's events even when an edit has narrowed the scope since: it keeps what it started with.
        var covered = LogicScopes.Covers(definition.Trigger.Scope, sensorRow.Id, host.Id, sensorRow.Importance ?? host.Importance);
        if (!covered && openRun is null)
        {
            return false;
        }
        // Quiet while a rollout updates the sensor (§4.1), unless the logic acts also during rollouts.
        if (!definition.DuringRollouts && RolloutQuiet.Covers(w.Quiet, sensorRow.Id, ev.Created))
        {
            return false;
        }
        var trigger = LogicMatcher.Match(definition.Trigger, ev.Code, w.PreviousCode, ev.Message, w.Notified);
        var matches = covered && trigger.Matches;
        var now = Now();

        // The chain's guards (§7.4): never twice in one chain, never deeper than Logic:MaxChainDepth.
        var depth = w.Options.ChainDepth;
        if (w.Chain.Contains(logic.Id) || w.Chain.Length >= depth)
        {
            if (!matches)
            {
                return false;
            }
            var names = string.Join(" → ", w.Chain.Append(logic.Id).Select(id => logics.FirstOrDefault(l => l.Id == id)?.Name ?? id.ToString()[..8]));
            var loop = w.Chain.Contains(logic.Id);
            await RecordAsync(db, NewRun(logic, w, now, loop ? LogicRunState.Loop : LogicRunState.TooDeep,
                loop ? $"Loop: {names}" : $"Too deep: {names} (Logic:MaxChainDepth {depth})"), ct);
            return true;
        }

        // An open run for the sensor (§4.4): a match counts, anything else closes it, by the trigger the run started with (its copy).
        if (openRun is { } openId && await db.LogicRuns.FirstOrDefaultAsync(r => r.Id == openId && Live.Contains(r.State), ct) is { } open)
        {
            var opened = LogicDefinitionShape.Read(open.Definition).Trigger;
            if (LogicMatcher.Match(opened, ev.Code, w.PreviousCode, ev.Message, w.Notified).StillMatches)
            {
                await db.LogicRuns.Where(r => r.Id == open.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Matches, r => r.Matches + 1), ct);
                return false;
            }
            var why = open.State == LogicRunState.Waiting
                ? $"Closed by {ev.Code} before the wait was over: nothing was sent."
                : $"Closed by {ev.Code} ({LogicTexts.State(ev.Code)}).";
            await LogicEnding.EndAsync(db, runner, open, w.LogicEvent, endActions: true, why, now, ct);
            return true;
        }

        if (!matches)
        {
            return false;
        }
        if (w.TooOld)
        {
            await RecordAsync(db, NewRun(logic, w, now, LogicRunState.TooOld,
                $"The event was {LogicTexts.Duration(w.Age)} old when logic got it (Logic:MaxEventAgeMinutes {w.Options.MaxEventAgeMinutes}): too old to act on."), ct);
            return true;
        }

        // The cooldown (each time, §4.5): at most once every N minutes per sensor.
        if (logic.Mode == LogicMode.EachTime && definition.CooldownMinutes > 0)
        {
            var since = now.AddMinutes(-definition.CooldownMinutes);
            var last = await db.LogicRuns.AsNoTracking().Where(r => r.LogicId == logic.Id && r.SensorId == sensorRow.Id && !r.Test
                    && Acted.Contains(r.State) && r.StartedAt > since)
                .OrderByDescending(r => r.StartedAt).Select(r => (DateTime?)r.StartedAt).FirstOrDefaultAsync(ct);
            if (last is { } at)
            {
                await RecordAsync(db, NewRun(logic, w, now, LogicRunState.Cooldown,
                    $"The last run for this sensor was at {Clock.ToLocal(at).ToString("HH:mm", CultureInfo.InvariantCulture)}: within the cooldown of {definition.CooldownMinutes} min."), ct);
                return true;
            }
        }

        // The rate guard (§7.4): more than Logic:MaxRunsPerHour runs with actions in the last hour.
        var hour = now.AddHours(-1);
        var max = Math.Max(1, w.Options.MaxRunsPerHour);
        if (await db.LogicRuns.CountAsync(r => r.LogicId == logic.Id && !r.Test && r.StartedAt > hour && Acted.Contains(r.State), ct) >= max)
        {
            await RecordAsync(db, NewRun(logic, w, now, LogicRunState.Throttled,
                $"{max} runs with actions in the last hour (Logic:MaxRunsPerHour): throttled until the hour's count drops."), ct);
            return true;
        }

        // The wait (while it lasts, §4.5): the conditions are checked when it is over.
        if (logic.Mode == LogicMode.WhileItLasts && definition.WaitMinutes is int wait && wait > 0)
        {
            var waiting = NewRun(logic, w, now, LogicRunState.Waiting, null);
            waiting.DueAt = now.AddMinutes(wait);
            await RecordAsync(db, waiting, ct);
            return true;
        }

        var conditions = await LogicConditions.CheckAsync(db, w.Calendar, definition, logic.Id, w.LogicEvent, now, null, ct);
        if (!conditions.Met)
        {
            await RecordAsync(db, NewRun(logic, w, now, LogicRunState.NotMet, conditions.NotMet), ct);
            return true;
        }

        // A new run: saved before its first action, due at once while its actions are under way (§7.3).
        var run = NewRun(logic, w, now, LogicRunState.Open, null);
        run.DueAt = now;
        await RecordAsync(db, run, ct);
        await ActAsync(db, run, LogicDefinitionShape.Read(run.Definition), logic.Mode, LogicEvents.Context(run, w.LogicEvent, conditions.Count, now), ct);
        return true;
    }

    private static LogicRunEntity NewRun(LogicEntry logic, Work w, DateTime now, LogicRunState state, string? detail)
    {
        var ended = state is not (LogicRunState.Waiting or LogicRunState.Open);
        return new LogicRunEntity
        {
            Id = Guid.NewGuid(),
            LogicId = logic.Id,
            LogicName = LogicTexts.Cut(logic.Name, 100),
            SensorId = w.Event.SensorId,
            HostId = w.Event.Sensor.ParentId,
            EventId = w.Event.Id,
            EventCode = w.Event.Code,
            EventMessage = w.Event.Message is { } m ? LogicTexts.Cut(m, 500) : null,
            EventCreated = w.Event.Created,
            State = state,
            Detail = detail is null ? null : LogicTexts.Cut(detail, LogicSteps.MaxDetail),
            StartedAt = now,
            EndedAt = ended ? now : null,
            Chain = [.. w.Chain, logic.Id],
            Definition = string.IsNullOrWhiteSpace(logic.DefinitionJson) ? "{}" : logic.DefinitionJson,
        };
    }

    private static async Task RecordAsync(PnmtdDbContext db, LogicRunEntity run, CancellationToken ct)
    {
        db.LogicRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await LogicSteps.StartedAsync(db, run, ct);
    }

    /// <summary>A logic that threw (§7.1): a failed run says why, unless its run was saved already (a stop or the database mid-way: due again).</summary>
    private async Task FailedAsync(LogicEntry logic, Work w, Exception e, CancellationToken ct)
    {
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            if (await db.LogicRuns.AnyAsync(r => r.LogicId == logic.Id && r.EventId == w.Event.Id && !r.Test, ct))
            {
                return;
            }
            await RecordAsync(db, NewRun(logic, w, Now(), LogicRunState.Failed, $"Failed: {e.Message}"), ct);
        }
        catch (Exception again) when (again is not OperationCanceledException)
        {
            logger.LogError(again, "Logic \"{Logic}\": its failed run could not be recorded", logic.Name);
        }
    }

    // --- 5. cleanup -------------------------------------------------------------------------------------------------------------

    private async Task CleanAsync(LogicOptions o, CancellationToken ct)
    {
        var now = Clock.UtcNow;
        if (now - lastHourly >= TimeSpan.FromHours(1) || now < lastHourly)
        {
            lastHourly = now;
            await CleanHourlyAsync(now, ct);
        }
        var local = Clock.LocalNow;
        if (local.Hour is >= 3 and < 6 && lastNightly != DateOnly.FromDateTime(local))
        {
            lastNightly = DateOnly.FromDateTime(local);
            await CleanNightlyAsync(now, o, ct);
        }
    }

    /// <summary>Hourly (§6): handled hand-overs and the origins of events after 24 hours.</summary>
    internal async Task<(int Handoffs, int Origins)> CleanHourlyAsync(DateTime now, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var cutoff = now.AddHours(-24);
        var handoffs = await db.LogicHandoffs.Where(h => h.HandledAt != null && h.HandledAt < cutoff).ExecuteDeleteAsync(ct);
        var origins = await db.LogicEventOrigins.Where(x => x.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
        return (handoffs, origins);
    }

    /// <summary>At night (§7.2): runs older than Logic:KeepRunsDays, except one still waiting or open.</summary>
    internal async Task<int> CleanNightlyAsync(DateTime now, LogicOptions o, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var cutoff = now.AddDays(-Math.Max(1, o.KeepRunsDays));
        return await db.LogicRuns.Where(r => r.StartedAt < cutoff && !Live.Contains(r.State)).ExecuteDeleteAsync(ct);
    }
}

/// <summary>What one run of the logic task did.</summary>
internal sealed class LogicTaskRun
{
    public int Handled { get; set; }

    public int TooOld { get; set; }

    public bool Touched { get; set; }
}
