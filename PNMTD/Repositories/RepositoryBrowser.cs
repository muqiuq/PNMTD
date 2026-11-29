using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Repositories;

/// <summary>
/// A file's bytes for the browser (docs/git-repositories-plan.md §15.5): inline only when they are an image, else an attachment; SVG with
/// its sandboxing policy. <see cref="Owner"/> is disposed once the bytes are sent.
/// </summary>
public sealed record RawFile(Stream Content, long? Length, string ContentType, bool Inline, string FileName, string? ContentSecurityPolicy,
    bool Immutable, IDisposable? Owner);

/// <summary>
/// The browser (docs/git-repositories-plan.md §6): folders, files and their bytes at the repository's newest fetched commit. What comes from
/// the git service is a repository's content: Markdown and text go to the client as JSON for the sanitiser, bytes are typed here.
/// </summary>
public sealed class RepositoryBrowser(PnmtdDbContext db, GitServiceClient git, RepositoryStatus status, RepositoryCommits commits,
    IOptionsMonitor<RepositoryOptions> options)
{
    /// <summary>Images up to this are read to tell what they are; larger files are always attachments.</summary>
    public const long MaxSniffBytes = 20L * 1024 * 1024;

    /// <summary>The largest file the raw endpoint passes on.</summary>
    public const long MaxRawBytes = 1024L * 1024 * 1024;

    public async Task<RepositoryTree> TreeAsync(Guid id, string? path, CancellationToken ct)
    {
        var repository = await FetchedAsync(id, ct);
        var folder = RepositoryPaths.Normalize(path, allowRoot: true);
        var tree = await CallAsync(() => git.TreeAsync(id, repository.HeadCommit!, folder, ct), "Folder");
        var paths = tree.Entries.Where(e => e.Kind == GitEntryKind.File).Select(e => e.Path).ToList();
        var pages = await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId == id && paths.Contains(p.SourcePath!))
            .Select(p => new { p.SourcePath, p.Number, p.Title, Archived = p.ArchivedAt != null }).ToListAsync(ct);
        var entries = tree.Entries
            .OrderBy(e => e.Kind == GitEntryKind.Folder ? 0 : 1).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new RepositoryEntry(e.Name, e.Path, Kind(e.Kind), e.Size, e.Kind == GitEntryKind.File && RepositoryPaths.IsMarkdown(e.Path),
                pages.FirstOrDefault(p => p.SourcePath == e.Path) is { } p ? new KbPageRef(p.Number, p.Title, p.Archived) : null))
            .ToList();
        RepositoryFile? readme = null;
        foreach (var name in RepositoryPaths.ReadmeNames)
        {
            if (tree.Entries.FirstOrDefault(e => e.Kind == GitEntryKind.File && e.Name == name) is { } entry)
            {
                try
                {
                    readme = await FileAsync(id, entry.Path, ct);
                }
                catch (ApiException)
                {
                    // A README that can't be shown leaves the listing alone.
                }
                break;
            }
        }
        return new RepositoryTree(id, repository.Name, folder, repository.HeadCommit!, repository.Branch, repository.LastSuccessAt, entries, readme);
    }

    public async Task<RepositoryFile> FileAsync(Guid id, string? path, CancellationToken ct)
    {
        var repository = await FetchedAsync(id, ct);
        var file = RepositoryPaths.Normalize(path, allowRoot: false);
        var head = repository.HeadCommit!;
        var stat = (await CallAsync(() => git.StatAsync(id, new GitStatRequest(head, [file]), ct), "File")).Items.FirstOrDefault();
        if (stat?.Kind is not { } kind)
        {
            throw ApiException.NotFound("File");
        }
        var name = RepositoryPaths.Name(file);
        var size = stat.Size ?? 0;
        var (last, _) = await commits.LastAsync(id, head, file, ct);
        RepositoryFile Answer(RepositoryFileKind fileKind, string? text = null, string? target = null) =>
            new(id, file, name, fileKind, size, head, text, target, null, last, null, null, [], []);
        switch (kind)
        {
            case GitEntryKind.Folder:
                throw ApiException.NotFound("File");
            case GitEntryKind.Submodule:
                return Answer(RepositoryFileKind.Submodule, target: stat.Blob);
            case GitEntryKind.Symlink:
            {
                var bytes = await CallAsync(() => git.BlobAsync(id, head, file, 4096, ct), "File");
                return Answer(RepositoryFileKind.Symlink, target: RepositoryPaths.Text(bytes));
            }
        }
        var max = Math.Max(1024, options.CurrentValue.MaxBrowseFileBytes);
        if (size > max)
        {
            return Answer(RepositoryFileKind.Binary);
        }
        var content = await CallAsync(() => git.BlobAsync(id, head, file, max, ct), "File");
        if (RepositoryPaths.IsLfsPointer(content))
        {
            return Answer(RepositoryFileKind.LfsPointer);
        }
        if (RepositoryPaths.Image(content, file) is not null)
        {
            return Answer(RepositoryFileKind.Image);
        }
        if (RepositoryPaths.Text(content) is not { } text)
        {
            return Answer(RepositoryFileKind.Binary);
        }
        if (!RepositoryPaths.IsMarkdown(file))
        {
            return Answer(RepositoryFileKind.Text, text);
        }
        var linked = await db.KbPages.AsNoTracking().Where(p => p.SourceRepositoryId == id).OrderBy(p => p.SourcePath)
            .Select(p => new { p.SourcePath, p.Number, p.Title, Archived = p.ArchivedAt != null }).ToListAsync(ct);
        var front = MarkdownText.FrontMatter(text);
        var page = linked.FirstOrDefault(p => p.SourcePath == file) is { } p ? new KbPageRef(p.Number, p.Title, p.Archived) : null;
        return new RepositoryFile(id, file, name, RepositoryFileKind.Markdown, size, head, text, null, page, last, MarkdownText.Title(text, file),
            front.Description, front.Tags, linked.Select(l => new RepositoryLinkedFile(l.SourcePath!, l.Number)).ToList());
    }

    public async Task<RawFile> RawAsync(Guid id, string commit, string path, CancellationToken ct)
    {
        if (!await db.Repositories.AnyAsync(r => r.Id == id, ct))
        {
            throw ApiException.NotFound("Repository");
        }
        var at = RepositoryPaths.Commit(commit);
        var file = RepositoryPaths.Normalize(path, allowRoot: false);
        return await RawOfAsync(git, status, id, at, file, imagesOnly: false, ct);
    }

    /// <summary>
    /// A blob as a <see cref="RawFile"/>: small files are read to tell an image (inline) from anything else (an attachment, or 404 when
    /// <paramref name="imagesOnly"/>, as for a linked page's images).
    /// </summary>
    internal static async Task<RawFile> RawOfAsync(GitServiceClient git, RepositoryStatus status, Guid id, string commit, string path, bool imagesOnly,
        CancellationToken ct)
    {
        var name = RepositoryPaths.Name(path);
        var stat = (await CallAsync(status, () => git.StatAsync(id, new GitStatRequest(commit, [path]), ct), "File")).Items.FirstOrDefault();
        if (stat is not { Kind: GitEntryKind.File, Blob: not null })
        {
            throw ApiException.NotFound(imagesOnly ? "Image" : "File");
        }
        if ((stat.Size ?? 0) <= MaxSniffBytes)
        {
            var bytes = await CallAsync(status, () => git.BlobAsync(id, commit, path, MaxSniffBytes, ct), "File");
            if (RepositoryPaths.Image(bytes, path) is { } image)
            {
                return new RawFile(new MemoryStream(bytes), bytes.Length, image.ContentType, true, name, image.Csp, true, null);
            }
            if (imagesOnly)
            {
                throw ApiException.NotFound("Image");
            }
            return new RawFile(new MemoryStream(bytes), bytes.Length, "application/octet-stream", false, name, null, true, null);
        }
        if (imagesOnly)
        {
            throw ApiException.NotFound("Image");
        }
        var response = await CallAsync(status, () => git.OpenBlobAsync(id, commit, path, MaxRawBytes, ct), "File");
        return new RawFile(await response.Content.ReadAsStreamAsync(ct), response.Content.Headers.ContentLength, "application/octet-stream", false, name,
            null, true, response);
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

    private Task<T> CallAsync<T>(Func<Task<T>> call, string what) => CallAsync(status, call, what);

    /// <summary>The git service's answer; down is 503, a path or commit it doesn't have 404, its copy missing 409.</summary>
    internal static async Task<T> CallAsync<T>(RepositoryStatus status, Func<Task<T>> call, string what)
    {
        try
        {
            var result = await call();
            status.Answered();
            return result;
        }
        catch (GitServiceUnavailableException ex)
        {
            status.Failed(Clock.UtcNow);
            throw ex.ToApi();
        }
        catch (GitServiceException ex) when (ex.Status == 404 && ex.Code != GitFailures.UnknownRepository)
        {
            throw ApiException.NotFound(what);
        }
        catch (GitServiceException ex) when (ex.Status == 413)
        {
            throw new ApiException(StatusCodes.Status413PayloadTooLarge, GitFailures.BlobTooLarge, ex.Message);
        }
        catch (GitServiceException ex) when (ex.Status == 400)
        {
            throw ApiException.BadRequest(ex.Message);
        }
        catch (GitServiceException ex)
        {
            throw ApiException.Conflict(RepositoryErrors.Unreadable, $"The git service can't read the repository: {ex.Message}");
        }
    }

    private static RepositoryEntryKind Kind(GitEntryKind kind) => kind switch
    {
        GitEntryKind.Folder => RepositoryEntryKind.Folder,
        GitEntryKind.Symlink => RepositoryEntryKind.Symlink,
        GitEntryKind.Submodule => RepositoryEntryKind.Submodule,
        _ => RepositoryEntryKind.File,
    };
}
