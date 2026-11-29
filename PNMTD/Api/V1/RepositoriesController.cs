using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth.Rights;
using PNMTD.Knowledge;
using PNMTD.Repositories;

namespace PNMTD.Api.V1;

/// <summary>
/// Admin → Git repositories (docs/git-repositories-plan.md §13): the list with the storage, a repository, adding, testing, trusting a host
/// key, changing, credentials, removing, Fetch now, the fetch log, the linked pages, and the browser. <i>Repositories: View</i> reads,
/// browses and fetches; <i>Manage</i> changes. 404 <c>repositories_disabled</c> while the git service isn't configured.
/// </summary>
[Route("api/v1/repositories")]
[RequireRight(Area.Repositories, Level.View)]
[RequiresRepositories]
public sealed class RepositoriesController(RepositoryService repositories, RepositoryBrowser browser) : V1ControllerBase
{
    /// <summary>Every repository with its state and size, and the git service's volume (§5.8); the list answers while the git service doesn't.</summary>
    [HttpGet]
    public async Task<RepositoryList> List(CancellationToken ct) => await repositories.ListAsync(ct);

    /// <summary>
    /// A new repository (§5.1), <i>Not tested yet</i>: the git service keeps its URL and credentials and, for SSH, makes its key pair.
    /// 400 for the URL, 422 <c>host_not_allowed</c>, 409 <c>duplicate_name</c> or <c>too_many_repositories</c>, 503
    /// <c>git_service_unavailable</c>.
    /// </summary>
    [HttpPost]
    [RequireRight(Area.Repositories, Level.Manage)]
    [Audit(AuditEvents.RepositoryAdded)]
    [ProducesResponseType<RepositoryDetail>(StatusCodes.Status201Created)]
    public async Task<ActionResult<RepositoryDetail>> Create(RepositoryCreateRequest request, CancellationToken ct)
    {
        var created = await repositories.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpGet("{id:guid}")]
    public async Task<RepositoryDetail> Get(Guid id, CancellationToken ct) => await repositories.GetAsync(id, ct);

    /// <summary>Name, branch (a new one fetches at once), interval, Fetch automatically, certificate verification (§5.10).</summary>
    [HttpPut("{id:guid}")]
    [RequireRight(Area.Repositories, Level.Manage)]
    [Audit(AuditEvents.RepositoryChanged)]
    public async Task<RepositoryDetail> Update(Guid id, RepositoryUpdateRequest request, CancellationToken ct) =>
        await repositories.UpdateAsync(id, request, ct);

    /// <summary>Unlinks its pages (each keeps its title and text), then the git service deletes the copy and the secrets (§5.10).</summary>
    [HttpDelete("{id:guid}")]
    [RequireRight(Area.Repositories, Level.Manage)]
    [Audit(AuditEvents.RepositoryRemoved)]
    public async Task<IActionResult> Remove(Guid id, CancellationToken ct)
    {
        await repositories.RemoveAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// <i>Test</i> (§5.1): ls-remote with the repository's credentials. The first that passes sets the default branch unless one is set,
    /// and makes the repository <i>Ready</i>.
    /// </summary>
    [HttpPost("{id:guid}/test")]
    [RequireRight(Area.Repositories, Level.Manage)]
    [NotAudited("a check against the remote: it reads, and before the first fetch takes its default branch")]
    public async Task<RepositoryTestResult> Test(Guid id, CancellationToken ct) => await repositories.TestAsync(id, ct);

    /// <summary><i>Trust</i> (§5.4): pins the host key the last test was offered. 409 <c>host_key_not_offered</c> for another key.</summary>
    [HttpPost("{id:guid}/host-key")]
    [RequireRight(Area.Repositories, Level.Manage)]
    [Audit(AuditEvents.RepositoryHostKeyTrusted)]
    public async Task<RepositoryDetail> TrustHostKey(Guid id, RepositoryHostKeyRequest request, CancellationToken ct) =>
        await repositories.TrustHostKeyAsync(id, request, ct);

    /// <summary><i>Replace key</i> for SSH, or a new user name and password for basic auth (§5.2, §5.3); 409 <c>no_credentials</c> for public HTTPS.</summary>
    [HttpPut("{id:guid}/credentials")]
    [RequireRight(Area.Repositories, Level.Manage)]
    [Audit(AuditEvents.RepositoryCredentialsReplaced)]
    public async Task<RepositoryDetail> ReplaceCredentials(Guid id, RepositoryCredentialsRequest request, CancellationToken ct) =>
        await repositories.ReplaceCredentialsAsync(id, request, ct);

    /// <summary><i>Fetch now</i> (§5.6): 202, joining a fetch that runs; 409 <c>not_tested</c> before a test passed.</summary>
    [HttpPost("{id:guid}/fetch")]
    [NotAudited("does early what the interval does; in the fetch log with who asked")]
    [ProducesResponseType<RepositoryListItem>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> Fetch(Guid id, CancellationToken ct) => Accepted(await repositories.FetchNowAsync(id, ct));

    /// <summary>The fetch log, newest first, the last Repositories__FetchLogDays.</summary>
    [HttpGet("{id:guid}/fetches")]
    public async Task<IReadOnlyList<RepositoryFetchItem>> Fetches(Guid id, CancellationToken ct) => await repositories.FetchesAsync(id, ct);

    /// <summary>The pages linked to its files, archived ones too, by path.</summary>
    [HttpGet("{id:guid}/pages")]
    public async Task<IReadOnlyList<RepositoryLinkedPage>> Pages(Guid id, CancellationToken ct) => await repositories.LinkedPagesAsync(id, ct);

    /// <summary>A folder at the newest fetched commit, with its README (§6); 409 <c>not_fetched</c> before the first fetch.</summary>
    [HttpGet("{id:guid}/tree")]
    public async Task<RepositoryTree> Tree(Guid id, [FromQuery] string? path, CancellationToken ct) => await browser.TreeAsync(id, path, ct);

    /// <summary>One file at the newest fetched commit (§6).</summary>
    [HttpGet("{id:guid}/file")]
    public async Task<RepositoryFile> File(Guid id, [FromQuery] string? path, CancellationToken ct) => await browser.FileAsync(id, path, ct);

    /// <summary>A file's bytes at a commit (§15.5): inline only an image, anything else an attachment; cached, since a commit's file never changes.</summary>
    [HttpGet("{id:guid}/raw/{commit}/{**path}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Raw(Guid id, string commit, string path, CancellationToken ct) =>
        new RawFileResult(await browser.RawAsync(id, commit, path, ct));
}

/// <summary>
/// Linked pages (docs/git-repositories-plan.md §7, §13): a page from a file, an existing page linked to one, unlinking, and a linked page's
/// images. Linking needs <i>Knowledge base: Edit</i> and <i>Repositories: View</i>; unlinking only the first, and works with the git service
/// off, so pages can always be freed.
/// </summary>
[Route("api/v1/kb/pages")]
public sealed class KbSourcesController(KbSources sources) : V1ControllerBase
{
    /// <summary>A page from a Markdown file (§7.2): its title is the file's. 409 <c>already_linked</c> naming the page.</summary>
    [HttpPost("from-repository")]
    [RequireRight(Area.KnowledgeBase, Level.Edit)]
    [RequireRight(Area.Repositories, Level.View)]
    [RequiresRepositories]
    [Audit(AuditEvents.KbPageSourceLinked)]
    [ProducesResponseType<KbPageDetail>(StatusCodes.Status201Created)]
    public async Task<ActionResult<KbPageDetail>> Create(KbFromRepositoryRequest request, CancellationToken ct)
    {
        var page = await sources.CreatePageAsync(request, ct);
        return Created($"/api/v1/kb/pages/{page.Number}", page);
    }

    /// <summary>Links an existing page to a file (§7.2): its title and content become the file's, as a revision; 409 <c>edit_conflict</c>.</summary>
    [HttpPut("{id:guid}/source")]
    [RequireRight(Area.KnowledgeBase, Level.Edit)]
    [RequireRight(Area.Repositories, Level.View)]
    [RequiresRepositories]
    [Audit(AuditEvents.KbPageSourceLinked)]
    public async Task<KbPageDetail> Link(Guid id, KbSourceLinkRequest request, CancellationToken ct) => await sources.LinkAsync(id, request, ct);

    /// <summary>Unlinks (§7.2): the page keeps its title and text and becomes editable here, as a revision.</summary>
    [HttpDelete("{id:guid}/source")]
    [RequireRight(Area.KnowledgeBase, Level.Edit)]
    [Audit(AuditEvents.KbPageSourceUnlinked)]
    public async Task<KbPageDetail> Unlink(Guid id, CancellationToken ct) => await sources.UnlinkAsync(id, ct);

    /// <summary>A linked page's image at a commit (§8): only images, only from the page's repository; 404 for anything else.</summary>
    [HttpGet("{id:guid}/source/{commit}/{**path}")]
    [RequireRight(Area.KnowledgeBase, Level.View)]
    [RequiresRepositories]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Image(Guid id, string commit, string path, CancellationToken ct) =>
        new RawFileResult(await sources.ImageAsync(id, commit, path, ct));
}

/// <summary>Writes a <see cref="RawFile"/> (§15.5): its type, inline or attachment, <c>nosniff</c>, SVG's policy, the cache.</summary>
public sealed class RawFileResult(RawFile file) : IActionResult
{
    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        try
        {
            response.ContentType = file.ContentType;
            if (file.Length is { } length)
            {
                response.ContentLength = length;
            }
            var name = file.FileName.Replace("\"", "", StringComparison.Ordinal);
            response.Headers.ContentDisposition = (file.Inline ? "inline" : "attachment") +
                $"; filename=\"{new string(name.Select(c => c is >= ' ' and < (char)127 ? c : '_').ToArray())}\"; filename*=UTF-8''{Uri.EscapeDataString(name)}";
            response.Headers.XContentTypeOptions = "nosniff";
            if (file.ContentSecurityPolicy is { } csp)
            {
                response.Headers.ContentSecurityPolicy = csp;
            }
            response.Headers.CacheControl = file.Immutable ? "private, max-age=31536000, immutable" : "private, no-cache";
            await file.Content.CopyToAsync(response.Body, context.HttpContext.RequestAborted);
        }
        finally
        {
            await file.Content.DisposeAsync();
            file.Owner?.Dispose();
        }
    }
}
