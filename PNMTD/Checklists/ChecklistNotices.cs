using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Notifications;

namespace PNMTD.Checklists;

/// <summary>
/// The checklists' e-mails to people (docs/checklists-plan.md §7.1), written when sent from the runs as they are then: a run completed in
/// the meantime is left out, and an e-mail with nothing left isn't sent. Each line links to the run. The texts people wrote (comments)
/// are only in the owner's problem e-mail, who may read the run.
/// </summary>
public abstract class ChecklistNotice : IUserNotificationRenderer
{
    public abstract string Kind { get; }

    /// <summary>Whether the run is still worth the e-mail.</summary>
    protected abstract bool Current(ChecklistRunEntity run);

    protected abstract string Subject(string name, ChecklistRunEntity run, int count);

    protected abstract string Line(string name, ChecklistRunEntity run, UserNotificationEntity row);

    protected abstract string Because(IReadOnlyList<string> names, IReadOnlyList<UserNotificationEntity> rows);

    protected virtual Task<string> MoreAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct) => Task.FromResult("");

    public async Task<RenderedNotification?> RenderAsync(PnmtdDbContext db, UserNotificationBatch batch, string? baseUrl, CancellationToken ct)
    {
        var ids = batch.Rows.Select(r => r.SubjectId).OfType<Guid>().Distinct().ToList();
        var runs = await db.ChecklistRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        var checklistIds = runs.Select(r => r.ChecklistId).Distinct().ToList();
        var checklists = await db.Checklists.AsNoTracking().Where(c => checklistIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var assignmentIds = runs.Where(r => r.AssignmentId != null).Select(r => r.AssignmentId!.Value).Distinct().ToList();
        var assignments = await db.ChecklistAssignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var lines = new List<string>();
        var names = new List<string>();
        ChecklistRunEntity? first = null;
        string? firstName = null;
        foreach (var run in runs.OrderBy(r => r.DueAt ?? r.CreatedAt))
        {
            if (!Current(run))
            {
                continue;
            }
            var name = checklists.GetValueOrDefault(run.ChecklistId, "A checklist")
                + (run.AssignmentId is { } a && assignments.TryGetValue(a, out var an) ? $" ({an})" : "");
            var row = batch.Rows.First(r => r.SubjectId == run.Id);
            var link = baseUrl is null ? "" : $"\n  {baseUrl}/pnmt-admin/operations/checklists/runs/{run.Id}";
            lines.Add($"- {Line(name, run, row)}{await MoreAsync(db, run, ct)}{link}");
            names.Add(checklists.GetValueOrDefault(run.ChecklistId, "a checklist"));
            first ??= run;
            firstName ??= name;
        }
        if (first is null)
        {
            return null;
        }
        var subject = Subject(firstName!, first, lines.Count);
        return new RenderedNotification(Cut($"PNMT: {subject}", 200), string.Join("\n", lines), $"Checklists: {Kind} for {string.Join(", ", names.Distinct())}",
            Because(names.Distinct().ToList(), batch.Rows));
    }

    protected static string When(ChecklistRunEntity run)
    {
        var day = run.OccurrenceDate is { } d ? d.ToDateTime(TimeOnly.MinValue).ToString("dddd d MMM", CultureInfo.InvariantCulture) : "today";
        return run.DueAt is { } due ? $"{day}, due at {Clock.ToLocal(due).ToString("HH:mm", CultureInfo.InvariantCulture)}" : day;
    }

    protected static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "a checklist",
        1 => names[0],
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
    };

    protected static bool Unfinished(ChecklistRunEntity run) => run.State is ChecklistRunState.Open or ChecklistRunState.InProgress;

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary><c>checklist.opens</c>: a run of one's own opened (off by default).</summary>
public sealed class ChecklistOpensNotice : ChecklistNotice
{
    public override string Kind => UserNotificationKinds.ChecklistOpens;

    protected override bool Current(ChecklistRunEntity run) => Unfinished(run);

    protected override string Subject(string name, ChecklistRunEntity run, int count) =>
        count == 1 ? $"{name} is open, {When(run)}" : $"{count} checklists are open";

    protected override string Line(string name, ChecklistRunEntity run, UserNotificationEntity row) => $"{name}: open, {When(run)}";

    protected override string Because(IReadOnlyList<string> names, IReadOnlyList<UserNotificationEntity> rows) =>
        $"a run of {Names(names)} is yours, and you chose to be told when one opens";
}

/// <summary><c>checklist.due</c>: the reminder before the deadline (§7.1).</summary>
public sealed class ChecklistDueSoonNotice : ChecklistNotice
{
    public override string Kind => UserNotificationKinds.ChecklistDueSoon;

    protected override bool Current(ChecklistRunEntity run) => Unfinished(run);

    protected override string Subject(string name, ChecklistRunEntity run, int count) =>
        count == 1 ? $"{name} is due soon, {When(run)}" : $"{count} checklists are due soon";

    protected override string Line(string name, ChecklistRunEntity run, UserNotificationEntity row) =>
        $"{name}: {(run.State == ChecklistRunState.InProgress ? "started, not completed" : "not started")}, {When(run)}";

    protected override string Because(IReadOnlyList<string> names, IReadOnlyList<UserNotificationEntity> rows) => $"a run of {Names(names)} is yours";
}

/// <summary><c>checklist.overdue</c>: at the deadline to the assignee, then to the next in the chain, a step at a time (§7.1).</summary>
public sealed class ChecklistOverdueNotice : ChecklistNotice
{
    public override string Kind => UserNotificationKinds.ChecklistOverdue;

    protected override bool Current(ChecklistRunEntity run) => Unfinished(run) || run.State == ChecklistRunState.Missed;

    protected override string Subject(string name, ChecklistRunEntity run, int count) => count == 1
        ? run.State == ChecklistRunState.Missed ? $"{name} was missed" : $"{name} is overdue"
        : $"{count} checklists are overdue";

    protected override string Line(string name, ChecklistRunEntity run, UserNotificationEntity row) =>
        $"{name}: {(run.State == ChecklistRunState.Missed ? "missed" : "overdue")}, {When(run)}" + (row.Detail is { Length: > 0 } d ? $". {d}" : "");

    protected override string Because(IReadOnlyList<string> names, IReadOnlyList<UserNotificationEntity> rows) =>
        rows.Any(r => r.BatchKey.Contains(":escalated:", StringComparison.Ordinal))
            ? $"you are next in line for {Names(names)}" : $"a run of {Names(names)} is yours";
}

/// <summary><c>checklist.problem</c>: a run of a checklist one owns was done with problems (§7.1, §7.3), with the problems.</summary>
public sealed class ChecklistProblemNotice : ChecklistNotice
{
    public override string Kind => UserNotificationKinds.ChecklistProblem;

    protected override bool Current(ChecklistRunEntity run) => run.State == ChecklistRunState.DoneWithProblems;

    protected override string Subject(string name, ChecklistRunEntity run, int count) =>
        count == 1 ? $"{name} was done with problems" : $"{count} checklists were done with problems";

    protected override string Line(string name, ChecklistRunEntity run, UserNotificationEntity row) =>
        $"{name}: done with problems by {run.CompletedByName ?? "someone"}, {When(run)}";

    protected override async Task<string> MoreAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
    {
        var items = await db.ChecklistRunItems.AsNoTracking().Where(i => i.RunId == run.Id && i.Outcome == ChecklistItemOutcome.Problem).ToListAsync(ct);
        if (items.Count == 0)
        {
            return "";
        }
        var content = await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == run.RevisionId).Select(r => r.Content).FirstOrDefaultAsync(ct);
        var texts = ChecklistContent.Read(content);
        return string.Concat(items.Select(i => $"\n  · {texts.Item(i.ItemKey)?.Text ?? i.ItemKey}{(i.Comment is { Length: > 0 } c ? $": {c}" : "")}"));
    }

    protected override string Because(IReadOnlyList<string> names, IReadOnlyList<UserNotificationEntity> rows) => $"you own {Names(names)}";
}

/// <summary>
/// The owner's e-mail when a run is done with problems (docs/checklists-plan.md §7.1, §7.3): enqueued when a run's state becomes
/// <i>done with problems</i>, in the caller's transaction; never to whoever completed it.
/// </summary>
public sealed class ChecklistProblemObserver(UserNotifications notices, ILogger<ChecklistProblemObserver> logger) : IChecklistRunObserver
{
    public async Task RunChangedAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
    {
        if (run.State != ChecklistRunState.DoneWithProblems)
        {
            return;
        }
        var entry = db.Entry(run);
        if (entry.State != EntityState.Detached && entry.State != EntityState.Added
            && entry.Property(r => r.State).OriginalValue == ChecklistRunState.DoneWithProblems)
        {
            return;
        }
        var owner = await db.Checklists.AsNoTracking().Where(c => c.Id == run.ChecklistId).Select(c => c.OwnerId).FirstOrDefaultAsync(ct);
        if (owner is not { } ownerId)
        {
            return;
        }
        try
        {
            await notices.EnqueueAsync(db, new UserNotice(UserNotificationKinds.ChecklistProblem, [ownerId], run.Id, $"{UserNotificationKinds.ChecklistProblem}:{run.ChecklistId}",
                run.Id, run.CompletedBy, run.CompletedByName ?? "PNMT"), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "The problem e-mail about run {Run} couldn't be queued", run.Id);
        }
    }
}
