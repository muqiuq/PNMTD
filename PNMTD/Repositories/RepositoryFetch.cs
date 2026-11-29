using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Repositories;

/// <summary>
/// One fetch of a repository (docs/git-repositories-plan.md §5.7): the git service brings the copy to the branch's head, the repository
/// records how it went, and the linked pages follow (§7.5): <b>every linked page that isn't archived and whose commit isn't the head is
/// brought to it</b>, so a fetch that stopped halfway, or a page restored from the archive, is caught up by the next one. A git service that
/// doesn't answer isn't the repository's failure: the log says so, and 432 is the sensor's.
/// </summary>
public sealed class RepositoryFetch(PnmtdDbContext db, GitServiceClient git, RepositoryStatus status, RepositoryCommits commits,
    IOptionsMonitor<KnowledgeBaseOptions> kb, IConfiguration configuration, IHttpContextAccessor accessor, KbAiScans scans,
    ILogger<RepositoryFetch> logger)
{
    public async Task RunAsync(Guid id, RepositoryFetchTrigger trigger, string? byName, CancellationToken ct)
    {
        if (!RepositorySetup.Configured(configuration))
        {
            return;
        }
        var repository = await db.Repositories.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (repository is null || repository.Branch is null || repository.State == RepositoryState.NotTested)
        {
            return;
        }
        var started = Clock.UtcNow;
        var log = new RepositoryFetchEntity
        {
            Id = Guid.NewGuid(), RepositoryId = id, StartedAt = started, Trigger = trigger, ByName = Cut(byName, 200), FromCommit = repository.HeadCommit,
        };
        db.RepositoryFetches.Add(log);
        await db.SaveChangesAsync(ct);

        GitFetchResult? result = null;
        try
        {
            result = await git.FetchAsync(id, new GitFetchRequest(repository.Branch), ct);
            status.Answered();
        }
        catch (GitServiceUnavailableException ex)
        {
            status.Failed(Clock.UtcNow);
            log.Error = Cut(ex.Message, 1000);
        }
        catch (GitServiceException ex)
        {
            // An answer that isn't a fetch's (the copy's secrets gone): the repository's failure.
            result = new GitFetchResult(false, false, repository.HeadCommit, repository.HeadCommit, repository.SizeBytes ?? 0, ex.Code, ex.Message, null);
        }
        repository.LastFetchAt = Clock.UtcNow;
        if (result is { Ok: true })
        {
            repository.HeadCommit = result.After;
            repository.SizeBytes = result.SizeBytes;
            repository.LastSuccessAt = repository.LastFetchAt;
            repository.Failures = 0;
            repository.LastError = null;
            repository.State = RepositoryState.Ok;
            log.ToCommit = result.After;
        }
        else if (result is not null)
        {
            repository.Failures++;
            repository.LastError = Cut(result.Message ?? result.Failure ?? "The fetch failed.", 1000);
            repository.State = RepositoryState.Failing;
            if (result.SizeBytes > 0)
            {
                repository.SizeBytes = result.SizeBytes;
            }
            log.Error = repository.LastError;
            log.ToCommit = repository.HeadCommit;
        }
        await db.SaveChangesAsync(ct);

        // The pages follow the copy's head, whatever the remote said, as long as the git service answers.
        if (repository.HeadCommit is { } head && result is not null)
        {
            try
            {
                await UpdatePagesAsync(repository, head, log, ct);
            }
            catch (GitServiceUnavailableException ex)
            {
                status.Failed(Clock.UtcNow);
                log.Error ??= Cut($"The pages weren't updated: {ex.Message}", 1000);
            }
        }
        log.FinishedAt = Clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The linked pages behind <paramref name="head"/>, brought to it (§7.5–§7.7).</summary>
    public async Task UpdatePagesAsync(RepositoryEntity repository, string head, RepositoryFetchEntity log, CancellationToken ct)
    {
        var behind = await db.KbPages.AsNoTracking()
            .Where(p => p.SourceRepositoryId == repository.Id && p.ArchivedAt == null && (p.SourceCommit == null || p.SourceCommit != head))
            .OrderBy(p => p.SourcePath)
            .Select(p => new Behind(p.Id, p.SourcePath!, p.SourceBlob, p.SourceState))
            .ToListAsync(ct);
        foreach (var chunk in behind.Chunk(200))
        {
            var stat = await git.StatAsync(repository.Id, new GitStatRequest(head, chunk.Select(p => p.Path).ToList()), ct);
            var byPath = stat.Items.GroupBy(i => i.Path).ToDictionary(g => g.Key, g => g.First());
            foreach (var page in chunk)
            {
                try
                {
                    await UpdatePageAsync(repository, head, page, byPath.GetValueOrDefault(page.Path), log, ct);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or GitServiceUnavailableException))
                {
                    // One page that fails is left behind: the next fetch tries again. Its half-made changes go, the log's counts stay.
                    db.ChangeTracker.Clear();
                    db.Repositories.Attach(repository);
                    db.RepositoryFetches.Attach(log);
                    db.Entry(log).State = EntityState.Modified;
                    logger.LogWarning(ex, "Page {Page} of repository {Repository} wasn't updated", page.Id, repository.Name);
                }
            }
        }
    }

    private sealed record Behind(Guid Id, string Path, string? Blob, KbSourceState? State);

    private async Task UpdatePageAsync(RepositoryEntity repository, string head, Behind page, GitStatItem? item, RepositoryFetchEntity log,
        CancellationToken ct)
    {
        var max = kb.CurrentValue.MaxPageBytes;
        var blob = item is { Kind: GitEntryKind.File } ? item.Blob : null;
        string? text = null;
        string? refused = null;
        if (blob is not null && !(blob == page.Blob && page.State is KbSourceState.Ok or KbSourceState.Refused))
        {
            if ((item!.Size ?? 0) > max)
            {
                refused = $"{page.Path} is larger than {max / 1024:N0} KB (KnowledgeBase:MaxPageBytes): the page keeps its text.";
            }
            else
            {
                var bytes = await git.BlobAsync(repository.Id, head, page.Path, max, ct);
                text = RepositoryPaths.Text(bytes);
                refused = text is null ? $"{page.Path} isn't UTF-8 text: the page keeps its text." : null;
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var revisions = new KbRevisions(db, accessor) { As = new KbActor(null, Cut(repository.Name, 200)!), Via = "repository" };
        var entity = await revisions.LockAsync(page.Id, ct);
        if (entity.SourceRepositoryId != repository.Id || entity.SourcePath != page.Path || entity.ArchivedAt is not null)
        {
            // Unlinked, relinked or archived meanwhile.
            return;
        }
        var before = KbSnapshot.Of(entity);
        var wasState = entity.SourceState ?? KbSourceState.Ok;
        var changes = new List<KbChange>();
        string? note = null;
        var marked = false;
        IReadOnlyList<Ai.SecretFinding> findings = [];

        if (blob is null)
        {
            if (wasState != KbSourceState.Missing)
            {
                var message = $"{page.Path} is gone from {repository.Branch} since {RepositoryPaths.Short(head)}: link another file, or unlink the page.";
                entity.SourceState = KbSourceState.Missing;
                entity.SourceMessage = Cut(message, 300);
                entity.Status = KbPageStatus.NeedsReview;
                changes.Add(new KbChange(KbChangeKinds.Source, Cut($"{page.Path} is gone from {repository.Branch}", 300)!));
                note = Cut($"{RepositoryPaths.Short(head)}: {page.Path} is gone", 200);
                log.PagesMissing++;
            }
        }
        else if (refused is not null)
        {
            entity.SourceState = KbSourceState.Refused;
            entity.SourceMessage = Cut(refused, 300);
            entity.SourceBlob = blob;
            log.PagesRefused++;
        }
        else if (text is not null)
        {
            findings = KbSources.FreshFindings(entity.Content, text);
            entity.Title = MarkdownText.Title(text, page.Path);
            entity.Content = text;
            entity.SourceState = KbSourceState.Ok;
            entity.SourceMessage = null;
            entity.SourceBlob = blob;
            if (findings.Count > 0 && !entity.Sensitive)
            {
                entity.Sensitive = true;
                marked = true;
                changes.AddRange(KbSources.Sensitive(findings));
            }
            if (wasState != KbSourceState.Ok)
            {
                changes.Add(new KbChange(KbChangeKinds.Source, Cut($"{page.Path} is back", 300)!));
            }
        }
        else if (wasState != KbSourceState.Ok)
        {
            // The same blob as before it went missing: the file is back unchanged.
            entity.SourceState = KbSourceState.Ok;
            entity.SourceMessage = null;
            changes.Add(new KbChange(KbChangeKinds.Source, Cut($"{page.Path} is back", 300)!));
        }
        entity.SourceCommit = head;

        var after = KbSnapshot.Of(entity);
        var differs = KbRevisions.Compare(before, after, before.Content == after.Content ? null : new LineDiffResult(0, 0, [])).Any();
        if (differs || changes.Count > 0)
        {
            if (note is null)
            {
                var (last, _) = await commits.LastAsync(repository.Id, head, page.Path, ct);
                note = RepositoryCommits.Note(head, last);
            }
            await revisions.CommitAsync(entity, before, note, changes, ct);
            if (before.Title != after.Title || before.Content != after.Content)
            {
                log.PagesChanged++;
            }
        }
        if (marked)
        {
            AuditLog.Record(db, AuditEvents.KbPageSensitivityChanged,
                $"KB-{entity.Number} marked sensitive: {page.Path} in {repository.Name} has lines that look like credentials",
                AuditWho.System, AuditTarget.Of(AuditTargets.KbPage, entity.Id, $"KB-{entity.Number}"));
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (marked)
        {
            scans.Cancel(entity.Id);
        }
    }

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..(max - 1)] + "…";
}
