using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Files;
using PNMTD.Lib.Helper;
using PNMTD.Locations;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Checklists;

/// <summary>
/// Whom a run PNMT starts by itself is for (<see cref="ChecklistRunService.OpenForAsync"/>): a person or a group, with a name and as what
/// (all null: nobody), when it is due, the host it is about, and who started it, for the audit log ("Logic «UPS on battery»").
/// </summary>
public sealed record ChecklistRunFor(Guid? UserId, Guid? GroupId, string? Name, string? As, DateTime? DueAt, Guid? HostId, string By, AuditWho Who);

/// <summary>
/// Runs (docs/checklists-plan.md §5): started when needed, filled item by item (each change saved at once, with who and when, by
/// several people at a time), completed with the handover note, cancelled, reopened and deleted; their photos and files. Who may do
/// what is <see cref="ChecklistAccess"/>'s. Each change of a run's state tells every <see cref="IChecklistRunObserver"/> in one database
/// transaction with its save, the run tracked as it is now (its original values as they were), so the sensor writer's lock holds until the
/// commit (§7.2); a run being deleted is <c>EntityState.Deleted</c> then.
/// </summary>
public sealed class ChecklistRunService(PnmtdDbContext db, ChecklistQueries queries, IEnumerable<IChecklistRunObserver> observers,
    IHttpContextAccessor accessor)
{
    private ClaimsPrincipal? User => accessor.HttpContext?.User;

    /// <summary>
    /// A run when needed (§5.1), on the checklist's current revision, from a host's or a location's page if given: open, and the
    /// starter's. 409 <c>archived</c>, 409 <c>no_items</c>.
    /// </summary>
    public async Task<ChecklistRunDetail> StartAsync(Guid checklistId, ChecklistRunStartRequest request, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        if (c.ArchivedAt is not null)
        {
            throw ApiException.Conflict(ChecklistErrors.Archived, $"{c.Name} is archived: restore it to start it.");
        }
        var content = await queries.CurrentContentAsync(c, ct);
        if (c.CurrentRevisionId is not { } revision || content.Items.Count == 0)
        {
            throw ApiException.Conflict(ChecklistErrors.NoItems, $"{c.Name} has no items yet.");
        }
        var v = new ApiValidator().Check(request.HostId is null || request.LocationId is null, "locationId", "A host or a location, not both.");
        if (request.HostId is { } host)
        {
            v.Check(await db.Hosts.AnyAsync(h => h.Id == host, ct), "hostId", "No such host.");
        }
        if (request.LocationId is { } location)
        {
            v.Check(await db.Locations.AnyAsync(l => l.Id == location, ct), "locationId", "No such location.");
        }
        v.ThrowIfInvalid();
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        var run = new ChecklistRunEntity
        {
            Id = Guid.NewGuid(), ChecklistId = c.Id, RevisionId = revision, State = ChecklistRunState.Open, OpensAt = now, AssigneeUserId = by.Id,
            AssigneeName = by.Name, StartedAt = now, StartedBy = by.Id, StartedByName = by.Name, HostId = request.HostId, LocationId = request.LocationId,
            CreatedAt = now, UpdatedAt = now,
        };
        db.ChecklistRuns.Add(run);
        AuditLog.Target(Target(c.Name, run));
        AuditLog.Summary($"{ChecklistRuns.Title(c.Name, run)} started (revision {c.RevisionNumber})");
        await SaveObservedAsync(run, ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>
    /// A run started by PNMT itself, outside a request (a logic's action, docs/logic-plan.md §4.3): open and not started yet, for the
    /// person or group the caller resolved (nobody when it found none), due when it says, on the checklist's current revision, for a host if
    /// given. In the audit log as <see cref="AuditEvents.ChecklistRunStarted"/> in <see cref="ChecklistRunFor.Who"/>'s name. 404 for a
    /// checklist that doesn't exist; 409 <c>archived</c>, 409 <c>no_items</c> as <see cref="StartAsync"/>.
    /// </summary>
    public async Task<ChecklistRunEntity> OpenForAsync(Guid checklistId, ChecklistRunFor @for, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        if (c.ArchivedAt is not null)
        {
            throw ApiException.Conflict(ChecklistErrors.Archived, $"{c.Name} is archived.");
        }
        var content = await queries.CurrentContentAsync(c, ct);
        if (c.CurrentRevisionId is not { } revision || content.Items.Count == 0)
        {
            throw ApiException.Conflict(ChecklistErrors.NoItems, $"{c.Name} has no items yet.");
        }
        var now = Clock.UtcNow;
        var run = new ChecklistRunEntity
        {
            Id = Guid.NewGuid(), ChecklistId = c.Id, RevisionId = revision, State = ChecklistRunState.Open, OpensAt = now, DueAt = @for.DueAt,
            AssigneeUserId = @for.UserId, AssigneeGroupId = @for.GroupId, AssigneeName = @for.Name is { } n ? Cut(n, 200) : null,
            AssigneeAs = @for.As is { } a ? Cut(a, 40) : null, HostId = @for.HostId, CreatedAt = now, UpdatedAt = now,
        };
        db.ChecklistRuns.Add(run);
        AuditLog.Record(db, AuditEvents.ChecklistRunStarted,
            $"{ChecklistRuns.Title(c.Name, run)} started by {@for.By} (revision {c.RevisionNumber}), for {@for.Name ?? "nobody"}"
            + (@for.DueAt is { } due ? $", due {Clock.ToLocal(due):HH:mm}" : ""), @for.Who, Target(c.Name, run));
        await SaveObservedAsync(run, ct);
        return run;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>
    /// One item filled in, changed or cleared (§5.2), by the run's assignee or someone with Run: saved at once with who and when. The
    /// first tick puts the run in progress and, without an assignee, makes it the ticker's. 409 <c>run_closed</c> once it is completed,
    /// cancelled or skipped; 404 for a key the run's revision doesn't have.
    /// </summary>
    public async Task<ChecklistRunDetail> SetItemAsync(Guid runId, string key, ChecklistRunItemRequest request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (run, content) = await FillableAsync(runId, ct);
            var item = content.Item(key) ?? throw ApiException.NotFound("Item");
            var (outcome, value, comment) = Validate(item, request);
            var by = LocationActor.Of(accessor);
            var now = Clock.UtcNow;
            var entry = await db.ChecklistRunItems.SingleOrDefaultAsync(i => i.RunId == runId && i.ItemKey == key, ct);
            if (entry is null)
            {
                entry = new ChecklistRunItemEntity { Id = Guid.NewGuid(), RunId = runId, ItemKey = key };
                db.ChecklistRunItems.Add(entry);
            }
            entry.Outcome = outcome;
            entry.Value = value;
            entry.Comment = comment;
            entry.ByUserId = by.Id;
            entry.ByName = by.Name;
            entry.At = now;
            var started = Touch(run, outcome is not null, by, now);
            try
            {
                await (started ? SaveObservedAsync(run, ct) : db.SaveChangesAsync(ct));
                return await queries.RunDetailAsync(run, User, ct);
            }
            catch (DbUpdateException e) when (attempt == 1 && e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Someone else filled in the same item first: theirs is there now, and this change goes over it.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>
    /// Completing (§5.2): the required items done, not applicable or a problem, each problem with its note, each required photo there;
    /// else 409 <c>run_incomplete</c>. With a problem the run is done with problems; after its deadline, or once missed, late.
    /// </summary>
    public async Task<ChecklistRunDetail> CompleteAsync(Guid runId, ChecklistRunCompleteRequest request, CancellationToken ct)
    {
        var (run, content) = await FillableAsync(runId, ct);
        var handover = Multi(request.HandoverNote);
        var note = Multi(request.Note);
        new ApiValidator()
            .Check(handover is null || handover.Length <= 2000, "handoverNote", "At most 2,000 characters.")
            .Check(note is null || note.Length <= 2000, "note", "At most 2,000 characters.")
            .ThrowIfInvalid();
        var entries = (await db.ChecklistRunItems.AsNoTracking().Where(i => i.RunId == runId).ToListAsync(ct)).ToDictionary(i => i.ItemKey, StringComparer.Ordinal);
        var progress = ChecklistRuns.Progress(content, entries);
        var blocking = new List<string>();
        if (progress.RequiredOpen > 0)
        {
            blocking.Add($"{Count(progress.RequiredOpen, "required item")} still open");
        }
        if (progress.ProblemsWithoutNote > 0)
        {
            blocking.Add($"{Count(progress.ProblemsWithoutNote, "problem")} without a note");
        }
        if (progress.PhotosMissing > 0)
        {
            blocking.Add($"{Count(progress.PhotosMissing, "required photo")} missing");
        }
        if (blocking.Count > 0)
        {
            throw ApiException.Conflict(ChecklistErrors.RunIncomplete, $"Not complete yet: {string.Join(", ", blocking)}.");
        }
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        // Late (§5.2): after its deadline, or once missed (completed late). A reopened run keeps its first completion's (a mistaken tick, §5.2).
        if (run.ReopenedAt is null)
        {
            run.Late = ChecklistRuns.IsLate(run, now);
        }
        run.State = progress.Problems > 0 ? ChecklistRunState.DoneWithProblems : ChecklistRunState.Done;
        run.CompletedAt = now;
        run.CompletedBy = by.Id;
        run.CompletedByName = by.Name;
        run.HandoverNote = handover;
        run.Note = note;
        if (run.StartedAt is null)
        {
            run.StartedAt = now;
            run.StartedBy = by.Id;
            run.StartedByName = by.Name;
        }
        if (run.AssigneeUserId is null)
        {
            run.AssigneeUserId = by.Id;
            run.AssigneeName = by.Name;
        }
        run.UpdatedAt = now;
        var name = await NameAsync(run, ct);
        AuditLog.Target(Target(name, run));
        AuditLog.Summary($"{ChecklistRuns.Title(name, run)}: {ChecklistRuns.Words(run.State)}"
            + (progress.Problems > 0 ? $" ({Count(progress.Problems, "problem")})" : "") + (run.Late ? ", late" : "")
            + (handover is null ? "" : ", with a handover note"));
        await SaveObservedAsync(run, ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>A run when needed given up, with a reason (§5.3): 409 <c>not_on_demand</c> for an assignment's run, which is skipped instead.</summary>
    public async Task<ChecklistRunDetail> CancelAsync(Guid runId, ChecklistRunReasonRequest request, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        var reason = Reason(request);
        if (run.AssignmentId is not null)
        {
            throw ApiException.Conflict(ChecklistErrors.NotOnDemand, "An assignment's run is skipped, not cancelled.");
        }
        if (!ChecklistRuns.IsFillable(run.State))
        {
            throw ApiException.Conflict(ChecklistErrors.RunClosed, $"The run is {ChecklistRuns.Words(run.State)}.");
        }
        run.State = ChecklistRunState.Cancelled;
        run.Reason = reason;
        run.UpdatedAt = Clock.UtcNow;
        var name = await NameAsync(run, ct);
        AuditLog.Target(Target(name, run));
        AuditLog.Summary($"{ChecklistRuns.Title(name, run)} cancelled: {reason}");
        await SaveObservedAsync(run, ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>
    /// A completed run reopened for a mistaken tick (§5.2), with a reason: in progress again, its completion cleared until it is
    /// completed again; whether it was late stays its first completion's, and the scheduler leaves it alone. 409 <c>not_completed</c>.
    /// </summary>
    public async Task<ChecklistRunDetail> ReopenAsync(Guid runId, ChecklistRunReasonRequest request, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        var reason = Reason(request);
        if (!ChecklistRuns.IsCompleted(run.State))
        {
            throw ApiException.Conflict(ChecklistErrors.NotCompleted, $"The run is {ChecklistRuns.Words(run.State)}, not completed.");
        }
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        var was = run.State;
        var completed = run.CompletedAt;
        run.State = ChecklistRunState.InProgress;
        run.CompletedAt = null;
        run.CompletedBy = null;
        run.CompletedByName = null;
        run.ReopenedAt = now;
        run.ReopenedByName = by.Name;
        run.ReopenReason = reason;
        run.UpdatedAt = now;
        var name = await NameAsync(run, ct);
        AuditLog.Target(Target(name, run));
        AuditLog.Summary($"{ChecklistRuns.Title(name, run)} reopened ({ChecklistRuns.Words(was)}"
            + (completed is { } at ? $" at {Clock.ToLocal(at):yyyy-MM-dd HH:mm}" : "") + $"): {reason}");
        await SaveObservedAsync(run, ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>Deleted with its items and files (§10.1, Manage); a file nothing else uses then goes the cleanup's way.</summary>
    public async Task DeleteAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        var files = await db.FileUses.Where(u => u.ChecklistRunId == runId).Select(u => u.FileId).ToListAsync(ct);
        var name = await NameAsync(run, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.ChecklistRuns.Remove(run);
        AuditLog.Target(Target(name, run));
        AuditLog.Summary($"{ChecklistRuns.Title(name, run)} deleted ({ChecklistRuns.Words(run.State)}, {Count(files.Count, "file")})");
        await SaveObservedAsync(run, ct);
        await FileUses.ReleaseAsync(db, files, ct);
        await transaction.CommitAsync(ct);
    }

    // --- photos and files (§5.4) ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A photo for an item (<paramref name="itemKey"/>, replacing the one it had) or a file on the run, stored in the files folder as any
    /// upload (an item's photo must be an image, stripped of its metadata) and served only through the run.
    /// </summary>
    public async Task<ChecklistRunDetail> AddFileAsync(Guid runId, Stream body, string? name, string? contentType, string? itemKey, FileActor actor,
        FileStore store, CancellationToken ct)
    {
        var (run, content) = await FillableAsync(runId, ct);
        ChecklistItem? item = null;
        if (itemKey is not null)
        {
            item = content.Item(itemKey) ?? throw ApiException.NotFound("Item");
            new ApiValidator().Check(item.Photo != ChecklistPhoto.None, "item", "This item takes no photo.").ThrowIfInvalid();
        }
        var kind = item is not null || contentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ? FileKind.Image : FileKind.Attachment;
        var file = await store.StoreAsync(body, kind, name, contentType, actor, ct);
        await FileUses.RecordAsync(db, [file.Id], FileOwner.ChecklistRun(runId), ct);
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        if (item is not null)
        {
            var entry = await db.ChecklistRunItems.SingleOrDefaultAsync(i => i.RunId == runId && i.ItemKey == item.Key, ct);
            if (entry is null)
            {
                entry = new ChecklistRunItemEntity { Id = Guid.NewGuid(), RunId = runId, ItemKey = item.Key };
                db.ChecklistRunItems.Add(entry);
            }
            if (entry.PhotoFileId is { } previous && previous != file.Id
                && !await db.ChecklistRunItems.AnyAsync(i => i.RunId == runId && i.PhotoFileId == previous && i.Id != entry.Id, ct))
            {
                await db.FileUses.Where(u => u.ChecklistRunId == runId && u.FileId == previous).ExecuteDeleteAsync(ct);
            }
            entry.PhotoFileId = file.Id;
            entry.ByUserId = by.Id;
            entry.ByName = by.Name;
            entry.At = now;
        }
        Touch(run, false, by, now);
        var checklist = await NameAsync(run, ct);
        AuditLog.Target(new AuditTarget(AuditTargets.ChecklistRun, run.Id.ToString(), ChecklistRuns.Title(checklist, run), [run.Id, run.ChecklistId, file.Id]));
        AuditLog.Summary($"{ChecklistRuns.Title(checklist, run)}: {(item is null ? file.Name : $"photo for {item.Text}")} added ({file.Size} bytes)");
        await db.SaveChangesAsync(ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>A photo or file taken off the run, and off the item it was the photo of.</summary>
    public async Task<ChecklistRunDetail> RemoveFileAsync(Guid runId, Guid fileId, CancellationToken ct)
    {
        var (run, _) = await FillableAsync(runId, ct);
        var use = await db.FileUses.SingleOrDefaultAsync(u => u.ChecklistRunId == runId && u.FileId == fileId, ct) ?? throw ApiException.NotFound("File");
        var file = await db.Files.AsNoTracking().Where(f => f.Id == fileId).Select(f => f.Name).SingleOrDefaultAsync(ct);
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        foreach (var entry in await db.ChecklistRunItems.Where(i => i.RunId == runId && i.PhotoFileId == fileId).ToListAsync(ct))
        {
            entry.PhotoFileId = null;
            entry.ByUserId = by.Id;
            entry.ByName = by.Name;
            entry.At = now;
        }
        db.FileUses.Remove(use);
        run.UpdatedAt = now;
        var checklist = await NameAsync(run, ct);
        AuditLog.Target(new AuditTarget(AuditTargets.ChecklistRun, run.Id.ToString(), ChecklistRuns.Title(checklist, run), [run.Id, run.ChecklistId, fileId]));
        AuditLog.Summary($"{ChecklistRuns.Title(checklist, run)}: {file ?? "a file"} removed");
        await db.SaveChangesAsync(ct);
        return await queries.RunDetailAsync(run, User, ct);
    }

    /// <summary>A run's file, for whoever may see the run (§5.4): 404 unless the run uses it.</summary>
    public async Task<FileEntity> FileAsync(Guid runId, Guid fileId, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        await ChecklistAccess.RequireSeeAsync(db, User, run, ct);
        if (!await db.FileUses.AnyAsync(u => u.ChecklistRunId == runId && u.FileId == fileId, ct))
        {
            throw ApiException.NotFound("File");
        }
        return await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId, ct) ?? throw ApiException.NotFound("File");
    }

    // --- Rules -------------------------------------------------------------------------------------------------------------

    /// <summary>The run, tracked, and its revision's content, for someone who may fill it while it can be filled.</summary>
    private async Task<(ChecklistRunEntity Run, ChecklistContent Content)> FillableAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        await ChecklistAccess.RequireFillAsync(db, User, run, ct);
        if (!ChecklistRuns.IsFillable(run.State))
        {
            throw ApiException.Conflict(ChecklistErrors.RunClosed,
                run.State == ChecklistRunState.Waiting ? "The run hasn't opened yet." : $"The run is {ChecklistRuns.Words(run.State)}.");
        }
        var content = ChecklistContent.Read(await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == run.RevisionId).Select(r => r.Content).SingleAsync(ct));
        return (run, content);
    }

    /// <summary>
    /// An item's request as stored (§5.2): a Value item's number checked, a value or answer making it done, a value out of range a
    /// problem; not applicable only where allowed and with its reason; a problem with its note, but for a value out of range.
    /// </summary>
    internal static (ChecklistItemOutcome? Outcome, string? Value, string? Comment) Validate(ChecklistItem item, ChecklistRunItemRequest request)
    {
        var comment = Text.Trimmed(request.Comment);
        var value = item.Kind == ChecklistItemKind.Check ? null : Text.Trimmed(request.Value);
        var outcome = request.Outcome;
        var v = new ApiValidator()
            .Check(comment is null || comment.Length <= 200, "comment", "At most 200 characters.")
            .Check(comment is null || (!comment.Contains('\n') && !comment.Contains('\r')), "comment", "One line.")
            .Check(item.Kind != ChecklistItemKind.Value || value is null || ChecklistRuns.Number(value) is not null, "value", "A number, as 21.5.")
            .Check(value is null || value.Length <= 500, "value", "At most 500 characters.");
        switch (outcome)
        {
            case ChecklistItemOutcome.NotApplicable:
                v.Check(item.NotApplicableAllowed, "outcome", "This item can't be marked not applicable.")
                    .Check(comment is not null, "comment", "Why it doesn't apply: the reason is the comment.");
                value = null;
                break;
            case ChecklistItemOutcome.Problem:
                v.Check(comment is not null || ChecklistRuns.OutOfRange(item, value), "comment", "What the problem is.");
                break;
            default:
                if (item.Kind != ChecklistItemKind.Check)
                {
                    v.Check(outcome is null || value is not null, "value", item.Kind == ChecklistItemKind.Value ? "A value." : "An answer.");
                    outcome = value is null ? null : ChecklistItemOutcome.Done;
                }
                if (outcome == ChecklistItemOutcome.Done && ChecklistRuns.OutOfRange(item, value))
                {
                    outcome = ChecklistItemOutcome.Problem;
                }
                break;
        }
        v.ThrowIfInvalid();
        return (outcome, value, comment);
    }

    /// <summary>
    /// The first change starts the run: when, by whom, and whose it is; the first tick puts it in progress (§5.3), which is a change of its
    /// state (true).
    /// </summary>
    private static bool Touch(ChecklistRunEntity run, bool ticked, LocationActor by, DateTime now)
    {
        if (run.StartedAt is null)
        {
            run.StartedAt = now;
            run.StartedBy = by.Id;
            run.StartedByName = by.Name;
        }
        if (run.AssigneeUserId is null && by.Id is not null)
        {
            run.AssigneeUserId = by.Id;
            run.AssigneeName = by.Name;
        }
        run.UpdatedAt = now;
        if (ticked && run.State == ChecklistRunState.Open)
        {
            run.State = ChecklistRunState.InProgress;
            return true;
        }
        return false;
    }

    /// <summary>
    /// A change of the run's state saved with what the observers make of it (§7.2), in one transaction (the caller's, if it has one), so the
    /// sensor writer's lock on the assignment's sensor holds until the commit and nothing of it is saved without the other.
    /// </summary>
    private async Task SaveObservedAsync(ChecklistRunEntity run, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        foreach (var observer in observers)
        {
            await observer.RunChangedAsync(db, run, ct);
        }
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    private static string Reason(ChecklistRunReasonRequest request)
    {
        var reason = Text.Trimmed(request.Reason);
        new ApiValidator().Check(reason is { Length: >= 1 and <= 500 }, "reason", "Why: 1 to 500 characters.").ThrowIfInvalid();
        return reason!;
    }

    private async Task<string> NameAsync(ChecklistRunEntity run, CancellationToken ct) =>
        await db.Checklists.AsNoTracking().Where(c => c.Id == run.ChecklistId).Select(c => c.Name).SingleAsync(ct);

    private static AuditTarget Target(string checklist, ChecklistRunEntity run) =>
        AuditTarget.Of(AuditTargets.ChecklistRun, run.Id, ChecklistRuns.Title(checklist, run), run.ChecklistId);

    private static string? Multi(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Replace("\0", "").Replace("\r\n", "\n").Trim();

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
