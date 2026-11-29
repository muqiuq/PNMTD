using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PNMTD.Ai;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Repositories;

namespace PNMTD.Knowledge;

/// <summary>
/// Linked pages (docs/git-repositories-plan.md §7): a page from a Markdown file, an existing page linked to one, unlinking, and a linked
/// page's images. Their title (the file's first heading) and content are the file's: KbPageService refuses changes to either (§7.4), and
/// the fetch brings them up to the repository's head (RepositoryFetch, §7.5).
/// </summary>
public sealed class KbSources(PnmtdDbContext db, KbRevisions revisions, KbPageService pages, GitServiceClient git, RepositoryStatus status,
    IOptionsMonitor<KnowledgeBaseOptions> kb, KbAiScans scans)
{
    public const string AlreadyLinked = "already_linked";
    public const string NotLinked = "not_linked";
    public const string FileRefused = "file_refused";

    public async Task<KbPageDetail> CreatePageAsync(KbFromRepositoryRequest request, CancellationToken ct)
    {
        var repository = await FetchedAsync(request.RepositoryId, ct);
        var path = MarkdownPath(request.Path);
        await NotLinkedAsync(repository.Id, path, null, ct);
        var file = await ReadAsync(repository, path, ct);
        var title = MarkdownText.Title(file.Text, path);
        var findings = SecretScanner.Scan(file.Text);
        var actor = revisions.Actor;
        var request2 = new KbPageRequest
        {
            Title = title,
            Summary = request.Summary,
            Content = file.Text,
            Tags = request.Tags?.ToList() ?? [],
            Status = request.Status,
            Links = [],
            // Lines that look like credentials can't be changed here: the page is marked sensitive instead (§7.7).
            MarkSensitive = findings.Count > 0,
        };
        KbSaveResult saved;
        try
        {
            saved = await pages.CreateAsync(request2, page => Link(page, repository, path, file, actor),
                [new KbChange(KbChangeKinds.Source, Cut($"Linked to {repository.Name} · {path}")), .. Sensitive(findings)], ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw await AlreadyLinkedAsync(repository.Id, path, ct);
        }
        AuditLog.Target(AuditTarget.Of(AuditTargets.KbPage, saved.Page.Id, $"KB-{saved.Page.Number}"));
        AuditLog.Summary(Cut($"KB-{saved.Page.Number} “{saved.Page.Title}” from {repository.Name}: {path} @ {RepositoryPaths.Short(file.Commit)}", 1000));
        return saved.Page;
    }

    public async Task<KbPageDetail> LinkAsync(Guid pageId, KbSourceLinkRequest request, CancellationToken ct)
    {
        if (request.Revision is null)
        {
            throw ApiException.Invalid("revision", "The revision the page was read at.");
        }
        var repository = await FetchedAsync(request.RepositoryId, ct);
        var path = MarkdownPath(request.Path);
        await NotLinkedAsync(repository.Id, path, pageId, ct);
        var file = await ReadAsync(repository, path, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var page = await revisions.LockAsync(pageId, ct);
        if (page.ArchivedAt is not null)
        {
            throw ApiException.Conflict(KbErrors.Archived, $"KB-{page.Number} is archived and read-only; restore it first.");
        }
        if (!await KbRevisions.SameTextSinceAsync(db, page.Id, page.Revision, request.Revision, ct))
        {
            throw KbPageService.Conflict(page);
        }
        var before = KbSnapshot.Of(page);
        var findings = FreshFindings(page.Content, file.Text);
        page.Title = MarkdownText.Title(file.Text, path);
        page.Content = file.Text;
        Link(page, repository, path, file, revisions.Actor);
        var marked = findings.Count > 0 && !page.Sensitive;
        if (marked)
        {
            page.Sensitive = true;
        }
        await revisions.CommitAsync(page, before, null, [new KbChange(KbChangeKinds.Source, Cut($"Linked to {repository.Name} · {path}")), .. Sensitive(marked ? findings : [])], ct);
        if (marked)
        {
            AuditLog.Record(db, AuditEvents.KbPageSensitivityChanged, $"KB-{page.Number} marked sensitive: its file {path} has lines that look like credentials",
                AuditWho.System, AuditTarget.Of(AuditTargets.KbPage, page.Id, $"KB-{page.Number}"));
        }
        AuditLog.Target(AuditTarget.Of(AuditTargets.KbPage, page.Id, $"KB-{page.Number}"));
        AuditLog.Summary(Cut($"KB-{page.Number} “{page.Title}” linked to {repository.Name}: {path} @ {RepositoryPaths.Short(file.Commit)}; its title and text were replaced", 1000));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw await AlreadyLinkedAsync(repository.Id, path, ct);
        }
        await tx.CommitAsync(ct);
        if (marked)
        {
            scans.Cancel(page.Id);
        }
        return await pages.DetailAsync(page.Id, ct);
    }

    /// <summary>Unlinks (§7.2): the page keeps its title and text and becomes editable here; works with the git service off, archived pages too.</summary>
    public async Task<KbPageDetail> UnlinkAsync(Guid pageId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var page = await revisions.LockAsync(pageId, ct);
        if (page.SourceRepositoryId is not { } repositoryId)
        {
            throw ApiException.Conflict(NotLinked, $"KB-{page.Number} isn't linked to a repository's file.");
        }
        var name = await db.Repositories.Where(r => r.Id == repositoryId).Select(r => r.Name).SingleOrDefaultAsync(ct) ?? "its repository";
        var path = page.SourcePath;
        await UnlinkAsync(page, $"Unlinked from {name} · {path}", ct);
        AuditLog.Target(AuditTarget.Of(AuditTargets.KbPage, page.Id, $"KB-{page.Number}"));
        AuditLog.Summary(Cut($"KB-{page.Number} “{page.Title}” unlinked from {name}: {path}; it keeps its title and text", 1000));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await pages.DetailAsync(page.Id, ct);
    }

    /// <summary>Removing a repository (§5.10): each of its pages unlinked with a revision, in the caller's transaction; how many.</summary>
    public async Task<int> UnlinkAllAsync(RepositoryEntity repository, CancellationToken ct)
    {
        var ids = await db.KbPages.Where(p => p.SourceRepositoryId == repository.Id).OrderBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            var page = await revisions.LockAsync(id, ct);
            await UnlinkAsync(page, Cut($"Unlinked: the repository {repository.Name} was removed"), ct);
        }
        await db.SaveChangesAsync(ct);
        return ids.Count;
    }

    /// <summary>A linked page's image at a commit (§8): only images, only from the page's own repository; anything else 404.</summary>
    public async Task<RawFile> ImageAsync(Guid pageId, string commit, string path, CancellationToken ct)
    {
        var repositoryId = await db.KbPages.AsNoTracking().Where(p => p.Id == pageId).Select(p => p.SourceRepositoryId).SingleOrDefaultAsync(ct)
            ?? throw ApiException.NotFound("Image");
        var at = RepositoryPaths.Commit(commit);
        var file = RepositoryPaths.Normalize(path, allowRoot: false);
        return await RepositoryBrowser.RawOfAsync(git, status, repositoryId, at, file, imagesOnly: true, ct);
    }

    // --- helpers -------------------------------------------------------------------------------------------------------

    private sealed record SourceFile(string Commit, string Blob, string Text);

    private async Task UnlinkAsync(KbPageEntity page, string change, CancellationToken ct)
    {
        var before = KbSnapshot.Of(page);
        page.SourceRepositoryId = null;
        page.SourcePath = null;
        page.SourceCommit = null;
        page.SourceBlob = null;
        page.SourceState = null;
        page.SourceMessage = null;
        page.SourceLinkedAt = null;
        page.SourceLinkedBy = null;
        page.SourceLinkedByName = null;
        await revisions.CommitAsync(page, before, null, [new KbChange(KbChangeKinds.Source, Cut(change))], ct);
    }

    private static void Link(KbPageEntity page, RepositoryEntity repository, string path, SourceFile file, KbActor actor)
    {
        page.SourceRepositoryId = repository.Id;
        page.SourcePath = path;
        page.SourceCommit = file.Commit;
        page.SourceBlob = file.Blob;
        page.SourceState = KbSourceState.Ok;
        page.SourceMessage = null;
        page.SourceLinkedAt = Clock.UtcNow;
        page.SourceLinkedBy = actor.Id;
        page.SourceLinkedByName = actor.Name;
    }

    private async Task<RepositoryEntity> FetchedAsync(Guid id, CancellationToken ct)
    {
        var repository = await db.Repositories.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Repository");
        if (repository.HeadCommit is null)
        {
            throw ApiException.Conflict(RepositoryErrors.NotFetched, $"{repository.Name} hasn't been fetched yet.");
        }
        return repository;
    }

    private static string MarkdownPath(string? raw)
    {
        var path = RepositoryPaths.Normalize(raw, allowRoot: false);
        return RepositoryPaths.IsMarkdown(path) ? path : throw ApiException.Invalid("path", "A Markdown file: .md or .markdown.");
    }

    private async Task NotLinkedAsync(Guid repositoryId, string path, Guid? except, CancellationToken ct)
    {
        if (await db.KbPages.AnyAsync(p => p.SourceRepositoryId == repositoryId && p.SourcePath == path && p.Id != except, ct))
        {
            throw await AlreadyLinkedAsync(repositoryId, path, ct);
        }
    }

    private async Task<ApiException> AlreadyLinkedAsync(Guid repositoryId, string path, CancellationToken ct)
    {
        var other = await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId == repositoryId && p.SourcePath == path)
            .Select(p => new { p.Number, p.Title }).FirstOrDefaultAsync(ct);
        return new ApiException(StatusCodes.Status409Conflict, AlreadyLinked,
            other is null ? $"{path} is linked to another page." : $"{path} is linked to KB-{other.Number} “{other.Title}”.",
            extensions: new Dictionary<string, object?> { ["number"] = other?.Number });
    }

    /// <summary>The file at the repository's head, as a page takes it: at most KnowledgeBase:MaxPageBytes, UTF-8 (§7.6).</summary>
    private async Task<SourceFile> ReadAsync(RepositoryEntity repository, string path, CancellationToken ct)
    {
        var head = repository.HeadCommit!;
        var stat = (await RepositoryBrowser.CallAsync(status, () => git.StatAsync(repository.Id, new GitStatRequest(head, [path]), ct), "File")).Items
            .FirstOrDefault();
        if (stat is not { Kind: GitEntryKind.File, Blob: { } blob })
        {
            throw ApiException.NotFound("File");
        }
        var max = kb.CurrentValue.MaxPageBytes;
        if ((stat.Size ?? 0) > max)
        {
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, FileRefused,
                $"{path} is larger than {max / 1024:N0} KB (KnowledgeBase:MaxPageBytes): a page can't hold it.");
        }
        var bytes = await RepositoryBrowser.CallAsync(status, () => git.BlobAsync(repository.Id, head, path, max, ct), "File");
        var text = RepositoryPaths.Text(bytes)
            ?? throw new ApiException(StatusCodes.Status422UnprocessableEntity, FileRefused, $"{path} isn't UTF-8 text.");
        return new SourceFile(head, blob, text);
    }

    /// <summary>Lines of the new text that look like credentials and weren't such lines in the old one (§7.7), as a save checks them.</summary>
    public static IReadOnlyList<SecretFinding> FreshFindings(string before, string after)
    {
        var findings = SecretScanner.Scan(after);
        if (findings.Count == 0)
        {
            return [];
        }
        var lines = after.Replace("\r\n", "\n").Split('\n');
        var oldLines = before.Replace("\r\n", "\n").Split('\n');
        var known = SecretScanner.Scan(before).Select(f => oldLines[f.Line - 1].Trim()).ToHashSet(StringComparer.Ordinal);
        return findings.Where(f => !known.Contains(lines[f.Line - 1].Trim())).ToList();
    }

    /// <summary>The revision's line for a page marked sensitive by its file (§7.7): the lines and kinds, never the text.</summary>
    public static IEnumerable<KbChange> Sensitive(IReadOnlyList<SecretFinding> findings)
    {
        if (findings.Count == 0)
        {
            yield break;
        }
        var lines = string.Join(", ", findings.Select(f => f.Line).Distinct().Take(20));
        var kinds = string.Join(", ", findings.Select(f => f.Kind).Distinct());
        yield return new KbChange(KbChangeKinds.Source, Cut($"Marked sensitive: line{(findings.Count == 1 ? "" : "s")} {lines} look{(findings.Count == 1 ? "s" : "")} like credentials ({kinds})"));
    }

    private static string Cut(string text, int max = 300) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
