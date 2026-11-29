using Microsoft.EntityFrameworkCore;
using Npgsql;
using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Cookie;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Notifications;
using PNMTD.Tasks.Helpers;

namespace PNMTD.Checklists;

/// <summary>
/// Makes and keeps the assignments' runs (docs/checklists-plan.md §6.3), one round a minute and after each change of an assignment:
/// <list type="number">
/// <item>today's and tomorrow's occurrences become <i>waiting</i> runs, one per occurrence (unique on assignment and key, so a restart
///   continues from the database); a closed day's is <i>skipped</i> on the day; waiting runs follow the assignment and the plan's hours;</item>
/// <item>a waiting run opens at its time, for the assignee of the day (§6.1), with the checklist's current revision;</item>
/// <item>the reminder before the deadline, the deadline, and the escalations to the next in the chain, one step at a time (§7.1), the
///   assignee resolved again at the reminder and the deadline until someone started the run; outside working hours they wait;</item>
/// <item>a run whose window ended is <i>missed</i>;</item>
/// <item>the assignments' sensors are kept and written (§7.2).</item>
/// </list>
/// Every change of a run calls the registered <see cref="IChecklistRunObserver"/>s in its transaction. Archived checklists and disabled
/// assignments make no runs; their waiting runs go.
/// </summary>
public sealed class ChecklistScheduler(IDbContextFactory<PnmtdDbContext> dbs, AvailabilityPlan plan, IEnumerable<IChecklistRunObserver> observers,
    UserNotifications notices, ChecklistSensors sensors, ILogger<ChecklistScheduler> logger)
{
    /// <summary>A run missed this long ago gets no deadline e-mail any more (PNMTD was down): the sensor tells the team.</summary>
    public static readonly TimeSpan LateNotice = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>One round over every assignment.</summary>
    public Task RoundAsync(CancellationToken ct) => LockedAsync(null, ct);

    /// <summary>One assignment at once, after it was made or changed (§6.3).</summary>
    public Task SyncAsync(Guid assignmentId, CancellationToken ct) => LockedAsync(assignmentId, ct);

    private async Task LockedAsync(Guid? only, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            await RoundLockedAsync(db, only, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record Context(ChecklistAssignees People, PlanSnapshot Plan, IReadOnlyDictionary<Guid, ChecklistEntity> Checklists);

    private async Task RoundLockedAsync(PnmtdDbContext db, Guid? only, CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var today = Clock.Today;
        var all = await db.ChecklistAssignments.Where(a => only == null || a.Id == only).ToListAsync(ct);
        var checklistIds = all.Select(a => a.ChecklistId).Distinct().ToList();
        var checklists = await db.Checklists.AsNoTracking().Where(c => checklistIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var active = all.Where(a => Active(a, checklists)).ToDictionary(a => a.Id);
        var settings = await plan.SettingsAsync(ct);
        var people = await ChecklistAssignees.LoadAsync(db, all, settings, ct);
        var snapshot = await plan.ReadAsync(today.AddDays(-1), today.AddDays(1), ct, people.Members);
        var context = new Context(people, snapshot, checklists);

        await KeepWaitingAsync(db, all, active, context, today, ct);
        await MakeAsync(db, active.Values, context, today, now, ct);

        var runs = await db.ChecklistRuns.Where(r => r.AssignmentId != null && (only == null || r.AssignmentId == only)
                && (r.State == ChecklistRunState.Waiting || r.State == ChecklistRunState.Open || r.State == ChecklistRunState.InProgress))
            .OrderBy(r => r.OpensAt).ToListAsync(ct);
        var byId = all.ToDictionary(a => a.Id);
        foreach (var run in runs)
        {
            // An open run of an assignment disabled or archived since goes on as it was (§6.3); only waiting ones went.
            if (!byId.TryGetValue(run.AssignmentId!.Value, out var a) || (run.State == ChecklistRunState.Waiting && !active.ContainsKey(a.Id)))
            {
                continue;
            }
            try
            {
                await StepAsync(db, run, a, context, now, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "The checklist run {Run} couldn't be advanced", run.Id);
                Revert(db);
            }
        }

        await sensors.KeepAsync(db, all, checklists, orphans: only is null, ct);
        foreach (var a in all.Where(a => a.SensorId is not null))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var runsOf = await ChecklistSensors.RecentRunsAsync(db, a.Id, ct);
            if (await ChecklistSensors.WriteAsync(db, a, checklists.GetValueOrDefault(a.ChecklistId)?.Name ?? "Checklist", runsOf, now, ct))
            {
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
    }

    /// <summary>What a failed step left unsaved, undone: the rest of the round goes on from the database's state.</summary>
    private static void Revert(PnmtdDbContext db)
    {
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
            else if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                entry.CurrentValues.SetValues(entry.OriginalValues);
                entry.State = EntityState.Unchanged;
            }
        }
    }

    public static bool Active(ChecklistAssignmentEntity a, IReadOnlyDictionary<Guid, ChecklistEntity> checklists) =>
        a.Enabled && checklists.TryGetValue(a.ChecklistId, out var c) && c.ArchivedAt is null && c.CurrentRevisionId is not null
        && ChecklistSchedule.Parse(a.Schedule).Kind != ChecklistScheduleKind.WhenNeeded;

    /// <summary>When the occurrences of the assignment count from: those due before it was made or last changed aren't made.</summary>
    private static DateTime NotBefore(ChecklistAssignmentEntity a) => a.UpdatedAt > a.CreatedAt ? a.UpdatedAt : a.CreatedAt;

    private static ChecklistOccurrence? Occurrence(ChecklistAssignmentEntity a, DateOnly day, PlanSnapshot snapshot) =>
        ChecklistTimes.On(ChecklistSchedule.Parse(a.Schedule), day, snapshot.Calendar, a.DueAfterMinutes, a.AlsoOnClosedDays,
            d => snapshot.HolidayOn(d)?.Name);

    /// <summary>
    /// The runs that haven't opened follow their assignment and the plan's hours (§6.3): moved to the occurrence as it is now, removed
    /// when there is none any more, it is closed, it was due before the assignment changed, or the assignment makes no runs.
    /// </summary>
    private async Task KeepWaitingAsync(PnmtdDbContext db, IReadOnlyList<ChecklistAssignmentEntity> all, IReadOnlyDictionary<Guid, ChecklistAssignmentEntity> active,
        Context context, DateOnly today, CancellationToken ct)
    {
        var ids = all.Select(a => a.Id).ToList();
        var waiting = await db.ChecklistRuns.Where(r => r.State == ChecklistRunState.Waiting && r.AssignmentId != null && ids.Contains(r.AssignmentId.Value))
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return;
        }
        foreach (var run in waiting)
        {
            if (!active.TryGetValue(run.AssignmentId!.Value, out var a) || run.OccurrenceDate is not { } day)
            {
                db.ChecklistRuns.Remove(run);
                continue;
            }
            var snapshot = day >= today.AddDays(-1) && day <= today.AddDays(1) ? context.Plan : await plan.DayAsync(day, ct, context.People.Members);
            var occurrence = Occurrence(a, day, snapshot);
            if (occurrence is null || occurrence.Closed || occurrence.DueAt <= NotBefore(a))
            {
                db.ChecklistRuns.Remove(run);
                continue;
            }
            if (run.OpensAt != occurrence.OpensAt || run.DueAt != occurrence.DueAt || run.WindowEndsAt != occurrence.WindowEndsAt)
            {
                run.OpensAt = occurrence.OpensAt;
                run.DueAt = occurrence.DueAt;
                run.WindowEndsAt = occurrence.WindowEndsAt;
                run.UpdatedAt = Clock.UtcNow;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Today's and tomorrow's occurrences (§6.3), each once; a closed day's is <i>skipped</i>, on the day only.</summary>
    private async Task MakeAsync(PnmtdDbContext db, IEnumerable<ChecklistAssignmentEntity> active, Context context, DateOnly today, DateTime now, CancellationToken ct)
    {
        var list = active.ToList();
        var ids = list.Select(a => a.Id).ToList();
        var tomorrow = today.AddDays(1);
        var existing = (await db.ChecklistRuns.AsNoTracking()
                .Where(r => r.AssignmentId != null && ids.Contains(r.AssignmentId.Value) && r.OccurrenceDate >= today && r.OccurrenceDate <= tomorrow)
                .Select(r => new { r.AssignmentId, r.OccurrenceKey }).ToListAsync(ct))
            .Select(r => (r.AssignmentId!.Value, r.OccurrenceKey)).ToHashSet();
        foreach (var a in list)
        {
            var checklist = context.Checklists[a.ChecklistId];
            foreach (var day in new[] { today, tomorrow })
            {
                var occurrence = Occurrence(a, day, context.Plan);
                if (occurrence is null || existing.Contains((a.Id, occurrence.Key)))
                {
                    continue;
                }
                var notBefore = NotBefore(a);
                var run = new ChecklistRunEntity
                {
                    Id = Guid.NewGuid(), ChecklistId = a.ChecklistId, RevisionId = checklist.CurrentRevisionId!.Value, AssignmentId = a.Id, OccurrenceDate = day,
                    OccurrenceKey = occurrence.Key, OpensAt = occurrence.OpensAt, DueAt = occurrence.DueAt, WindowEndsAt = occurrence.WindowEndsAt,
                    State = ChecklistRunState.Waiting, CreatedAt = now, UpdatedAt = now,
                };
                if (occurrence.Closed)
                {
                    // A closed day (§6.2): skipped, on the day itself, and not on the day the assignment was made or changed.
                    if (day != today || DateOnly.FromDateTime(Clock.ToLocal(notBefore)) >= day)
                    {
                        continue;
                    }
                    run.State = ChecklistRunState.Skipped;
                    run.DueAt = null;
                    run.WindowEndsAt = null;
                    run.Reason = occurrence.ClosedReason;
                }
                else if (occurrence.DueAt <= notBefore)
                {
                    continue;
                }
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                db.ChecklistRuns.Add(run);
                if (run.State == ChecklistRunState.Skipped)
                {
                    await ObserveAsync(db, run, ct);
                }
                try
                {
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    existing.Add((a.Id, occurrence.Key));
                }
                catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    // Another instance was quicker (§6.3: one run per occurrence).
                    await transaction.RollbackAsync(ct);
                    Revert(db);
                }
            }
        }
    }

    /// <summary>A run's next step, if any is due: opening, the reminders and escalations, missing.</summary>
    private async Task StepAsync(PnmtdDbContext db, ChecklistRunEntity run, ChecklistAssignmentEntity a, Context context, DateTime now, CancellationToken ct)
    {
        if (run.State == ChecklistRunState.Waiting)
        {
            if (run.OpensAt is not { } opens || opens > now)
            {
                return;
            }
            var chain = await ChainAsync(db, a, run, context, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            run.State = ChecklistRunState.Open;
            run.RevisionId = context.Checklists[a.ChecklistId].CurrentRevisionId ?? run.RevisionId;
            run.UpdatedAt = now;
            ChecklistAssignees.Assign(run, chain, a.Assignee);
            // One whose window ended meanwhile (PNMTD was down) is missed just below: the observers see that state only, so its sensor
            // gets one event, not an overdue and a missed one of the same second.
            if (run.WindowEndsAt is not { } ends || ends > now)
            {
                await ObserveAsync(db, run, ct);
                await NotifyAsync(db, UserNotificationKinds.ChecklistOpens, chain.FirstOrDefault(), run, $"{UserNotificationKinds.ChecklistOpens}:{run.Id}", null, ct);
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        // A run reopened to put a tick right (§5.2) was completed once: it is neither missed nor reminded of again.
        if (run.State is not (ChecklistRunState.Open or ChecklistRunState.InProgress) || run.ReopenedAt is not null)
        {
            return;
        }
        if (run.WindowEndsAt is { } windowEnds && windowEnds <= now)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            run.State = ChecklistRunState.Missed;
            run.UpdatedAt = now;
            // The deadline's e-mail if it never went (a deadline at the window's end), in working hours and not long after (§7.1).
            if (run.RemindersSent < 2 && now - windowEnds < LateNotice && Effective(windowEnds, a, context.Plan.Calendar) == windowEnds)
            {
                var chain = await ChainAsync(db, a, run, context, ct);
                await NotifyAsync(db, UserNotificationKinds.ChecklistOverdue, AssigneeStep(run, chain), run, $"{UserNotificationKinds.ChecklistOverdue}:{run.Id}",
                    "Its window ended before it was completed; it can still be completed.", ct);
                run.RemindersSent = 2;
            }
            await ObserveAsync(db, run, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return;
        }
        await RemindAsync(db, run, a, context, now, ct);
    }

    /// <summary>
    /// The reminders (§7.1), one step a round: the reminder before the deadline, the deadline itself (both to the assignee, resolved again
    /// while nobody started the run), then each escalation after the assignment's minutes to the next one in the chain.
    /// </summary>
    private async Task RemindAsync(PnmtdDbContext db, ChecklistRunEntity run, ChecklistAssignmentEntity a, Context context, DateTime now, CancellationToken ct)
    {
        if (run.DueAt is not { } due)
        {
            return;
        }
        var calendar = context.Plan.Calendar;
        string? kind = null;
        string? batch = null;
        string? detail = null;
        var escalation = 0;
        if (run.RemindersSent < 1)
        {
            if (now >= due || a.RemindBeforeMinutes is not { } before)
            {
                run.RemindersSent = 1;
            }
            else if (now >= Effective(due.AddMinutes(-before), a, calendar))
            {
                kind = UserNotificationKinds.ChecklistDueSoon;
                batch = $"{kind}:{run.Id}";
            }
        }
        if (kind is null && run.RemindersSent == 1 && now >= Effective(due, a, calendar))
        {
            kind = UserNotificationKinds.ChecklistOverdue;
            batch = $"{kind}:{run.Id}";
        }
        else if (kind is null && run.RemindersSent >= 2 && a.EscalateAfterMinutes is { } escalate)
        {
            escalation = run.RemindersSent - 1;
            if (now >= Effective(due.AddMinutes((double)escalate * escalation), a, calendar))
            {
                kind = UserNotificationKinds.ChecklistOverdue;
                batch = $"{kind}:escalated:{escalation}:{run.Id}";
            }
        }
        if (kind is null)
        {
            if (db.ChangeTracker.HasChanges())
            {
                await db.SaveChangesAsync(ct);
            }
            return;
        }
        var chain = await ChainAsync(db, a, run, context, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        ChecklistStep? to;
        if (escalation == 0)
        {
            // The assignee of now (§6.1): a change of the plan during the morning counts, until someone started it.
            if (run.StartedAt is null)
            {
                ChecklistAssignees.Assign(run, chain, a.Assignee);
            }
            to = AssigneeStep(run, chain);
            run.RemindersSent++;
        }
        else
        {
            var at = chain.ToList().FindIndex(s => Is(run, s));
            var index = (at < 0 ? 0 : at) + escalation;
            if (index >= chain.Count)
            {
                // Nobody further (§6.1): the sensor tells the team.
                await transaction.RollbackAsync(ct);
                return;
            }
            to = chain[index];
            var deadline = Clock.ToLocal(due).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            detail = $"You are next in line ({to.As}): the deadline of {run.AssigneeName ?? "its assignee"} was {deadline}.";
            run.RemindersSent++;
        }
        run.UpdatedAt = now;
        await NotifyAsync(db, kind, to, run, batch!, detail, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// A reminder's time in working hours (§7.1): itself when it is in them (or at their end), else the next working period's start; any
    /// time for an assignment that runs on closed days too.
    /// </summary>
    public static DateTime Effective(DateTime at, ChecklistAssignmentEntity a, WorkingCalendar calendar) =>
        a.AlsoOnClosedDays || calendar.IsWorking(at) || calendar.IsWorking(at.AddSeconds(-1)) ? at : calendar.NextWorkingStart(at);

    private static bool Is(ChecklistRunEntity run, ChecklistStep step) =>
        run.AssigneeGroupId is { } g ? step.GroupId == g : run.AssigneeUserId is { } u && step.Users.Contains(u);

    /// <summary>The run's assignee as a step of its chain, or the people it names (someone who started it, a person no longer in the chain).</summary>
    private static ChecklistStep? AssigneeStep(ChecklistRunEntity run, IReadOnlyList<ChecklistStep> chain) =>
        chain.FirstOrDefault(s => Is(run, s))
        ?? (run.AssigneeUserId is { } u ? new ChecklistStep([u], run.AssigneeAs ?? "person", null, run.AssigneeName) : null);

    private async Task<IReadOnlyList<ChecklistStep>> ChainAsync(PnmtdDbContext db, ChecklistAssignmentEntity a, ChecklistRunEntity run, Context context,
        CancellationToken ct)
    {
        var day = run.OccurrenceDate ?? Clock.Today;
        var today = Clock.Today;
        var snapshot = day >= today.AddDays(-1) && day <= today.AddDays(1) ? context.Plan : await plan.DayAsync(day, ct, context.People.Members);
        return context.People.Chain(a, day, snapshot);
    }

    private async Task ObserveAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
    {
        foreach (var observer in observers)
        {
            await observer.RunChangedAsync(db, run, ct);
        }
    }

    private async Task NotifyAsync(PnmtdDbContext db, string kind, ChecklistStep? to, ChecklistRunEntity run, string batch, string? detail, CancellationToken ct)
    {
        if (to is null || to.Users.Count == 0)
        {
            return;
        }
        try
        {
            await notices.EnqueueAsync(db, new UserNotice(kind, to.Users, run.Id, batch, run.Id, null, "PNMT", detail, Immediate: true), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The {Kind} e-mail about run {Run} couldn't be queued", kind, run.Id);
        }
    }

    /// <summary>The scheduler's own observer calls, for a run it skipped by hand (§5.3): the sensor and whatever else is registered.</summary>
    public Task ObserveSkippedAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct) => ObserveAsync(db, run, ct);
}

/// <summary>
/// The scheduler's timer (§6.3): every minute behind a run guard, the first 20 seconds after the start; and once a night, at the first
/// round of each local day (and after a start), keeping runs (§10.3).
/// </summary>
public sealed class ChecklistSchedulerTask(ChecklistScheduler scheduler, ChecklistKeeping keeping, ILogger<ChecklistSchedulerTask> logger)
    : IHostedService, IDisposable
{
    private readonly RunGuard runGuard = new();
    private readonly CancellationTokenSource stopping = new();
    private Timer? timer;
    private DateOnly? kept;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        timer?.Change(Timeout.Infinite, 0);
        await stopping.CancelAsync();
    }

    public void Dispose()
    {
        timer?.Dispose();
        stopping.Dispose();
    }

    private async Task TickAsync()
    {
        if (!runGuard.TryEnter())
        {
            return;
        }
        try
        {
            await scheduler.RoundAsync(stopping.Token);
            if (kept != Clock.Today)
            {
                kept = Clock.Today;
                await keeping.RunAsync(stopping.Token);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The checklists' round failed");
        }
        finally
        {
            runGuard.Exit();
        }
    }
}
