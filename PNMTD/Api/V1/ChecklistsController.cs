using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;
using PNMTD.Files;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1;

/// <summary>
/// Checklists and their runs (docs/checklists-plan.md §12). Checklists: View reads, Run starts and fills, Edit makes and changes
/// checklists and their links, Manage archives, deletes, reopens and deletes runs (§10.1). A run's assignee sees and fills that run
/// without any right, so the run's own endpoints are only signed in and ask <see cref="ChecklistAccess"/>. Every write is audited but
/// each tick, which the run records itself (§10.2).
/// </summary>
[Route("api/v1/checklists")]
[Authorize]
public sealed class ChecklistsController(ChecklistQueries queries, ChecklistService checklists, ChecklistRunService runs) : V1ControllerBase
{
    /// <summary>Every checklist by name (§8.1); <c>q</c> searches, <c>archived</c> true for the archived ones only, false (the default) for the others.</summary>
    [HttpGet]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<IReadOnlyList<ChecklistListItem>> List([FromQuery] string? q, [FromQuery] bool? archived, CancellationToken ct) =>
        await queries.ListAsync(q, archived ?? false, ct);

    [HttpGet("{id:guid}")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<ChecklistDetail> Get(Guid id, CancellationToken ct) => await queries.GetAsync(id, ct);

    /// <summary>Its revisions, newest first, each with what it changed (§4.2).</summary>
    [HttpGet("{id:guid}/revisions")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<Paged<ChecklistRevisionItem>> Revisions(Guid id, [FromQuery] PageQuery query, CancellationToken ct) =>
        await queries.RevisionsAsync(id, query, ct);

    /// <summary>A new checklist with its sections and items: 409 <c>duplicate_name</c>.</summary>
    [HttpPost]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistCreated)]
    public async Task<ActionResult<ChecklistDetail>> Create(ChecklistRequest request, CancellationToken ct)
    {
        var created = await checklists.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>The editor's save, a new revision (§4.2): 409 <c>edit_conflict</c>, 409 <c>duplicate_name</c>, 422 <c>looks_like_credential</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistChanged)]
    public async Task<ChecklistDetail> Update(Guid id, ChecklistRequest request, CancellationToken ct) => await checklists.UpdateAsync(id, request, ct);

    [HttpPost("{id:guid}/duplicate")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistCreated)]
    public async Task<ActionResult<ChecklistDetail>> Duplicate(Guid id, ChecklistDuplicateRequest request, CancellationToken ct)
    {
        var created = await checklists.DuplicateAsync(id, request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>A checklist from a page's task lists (§4.3), which needs reading the page: 422 <c>no_task_list</c>.</summary>
    [HttpPost("import")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [RequireRight(Area.KnowledgeBase, Level.View)]
    [Audit(AuditEvents.ChecklistImported)]
    public async Task<ActionResult<ChecklistDetail>> Import(ChecklistImportRequest request, CancellationToken ct)
    {
        var created = await checklists.ImportAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Archived or back (§4.3).</summary>
    [HttpPost("{id:guid}/archive")]
    [RequireRight(Area.Checklists, Level.Manage)]
    [Audit(AuditEvents.ChecklistArchived, AuditEvents.ChecklistUnarchived)]
    public async Task<ChecklistDetail> Archive(Guid id, ChecklistArchiveRequest request, CancellationToken ct) =>
        await checklists.ArchiveAsync(id, request.Archived, ct);

    /// <summary>Only without runs (§10.3): 409 <c>has_runs</c>.</summary>
    [HttpDelete("{id:guid}")]
    [RequireRight(Area.Checklists, Level.Manage)]
    [Audit(AuditEvents.ChecklistDeleted)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await checklists.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>Every link at once (§4.4): pages, hosts, locations and responsibilities.</summary>
    [HttpPut("{id:guid}/links")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistLinked, AuditEvents.ChecklistUnlinked)]
    public async Task<ChecklistDetail> Links(Guid id, ChecklistLinksRequest request, CancellationToken ct) => await checklists.SetLinksAsync(id, request, ct);

    /// <summary>
    /// The checklists of one page, host, location or responsibility (exactly one), for its panel (§4.4): with Checklists: View, or the
    /// object's own right (KnowledgeBase, Monitoring, Locations or Responsibilities: View). A page's include those naming it as an item's
    /// help page; a responsibility's, the assignments that go to it.
    /// </summary>
    [HttpGet("linked")]
    public async Task<ChecklistLinked> Linked([FromQuery] Guid? page, [FromQuery] Guid? host, [FromQuery] Guid? location, [FromQuery] Guid? responsibility,
        CancellationToken ct)
    {
        new ApiValidator().Check(new[] { page, host, location, responsibility }.Count(x => x is not null) == 1, "page",
            "One page, host, location or responsibility.").ThrowIfInvalid();
        var (kind, id, area) = page is { } p ? (ChecklistLinkKind.Page, p, Area.KnowledgeBase)
            : host is { } h ? (ChecklistLinkKind.Host, h, Area.Monitoring)
            : location is { } l ? (ChecklistLinkKind.Location, l, Area.Locations)
            : (ChecklistLinkKind.Responsibility, responsibility!.Value, Area.Responsibilities);
        if (!User.Has(Area.Checklists, Level.View) && !User.Has(area, Level.View))
        {
            throw ApiException.MissingRight(Area.Checklists, Level.View);
        }
        return new ChecklistLinked(await queries.LinkedAsync(kind, id, ct), User.Has(Area.Checklists, Level.Run),
            kind == ChecklistLinkKind.Page && User.Has(Area.Checklists, Level.Edit) && User.Has(Area.KnowledgeBase, Level.View),
            kind == ChecklistLinkKind.Responsibility ? await queries.AssignedToAsync(id, ct) : []);
    }

    /// <summary>Pages, hosts and locations by name, for the link picker and the items' help pages.</summary>
    [HttpGet("targets")]
    [RequireRight(Area.Checklists, Level.Edit)]
    public async Task<SearchResult> Targets([FromQuery] string? q, CancellationToken ct) => await checklists.TargetsAsync(q, ct);

    /// <summary>The responsibilities a checklist can link, by name.</summary>
    [HttpGet("responsibilities")]
    [RequireRight(Area.Checklists, Level.Edit)]
    public async Task<IReadOnlyList<ChecklistResponsibilityOption>> Responsibilities(CancellationToken ct) => await queries.ResponsibilitiesAsync(ct);

    /// <summary>The active users, for the owner and the runs' person filter: names only.</summary>
    [HttpGet("people")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<IReadOnlyList<ChecklistPerson>> People(CancellationToken ct) => await queries.PeopleAsync(ct);

    // --- runs (§5) -----------------------------------------------------------------------------------------------------------

    /// <summary>Every run, filtered and paged (§8.1).</summary>
    [HttpGet("runs")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<Paged<ChecklistRunRow>> Runs([FromQuery] ChecklistRunsQuery query, CancellationToken ct) => await queries.RunsAsync(query, ct);

    /// <summary>The same runs as CSV, at most 10,000, local times.</summary>
    [HttpGet("runs/export.csv")]
    [RequireRight(Area.Checklists, Level.View)]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    public async Task<IActionResult> RunsCsv([FromQuery] ChecklistRunsQuery query, CancellationToken ct) =>
        File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(await queries.RunsCsvAsync(query, ct))).ToArray(), "text/csv; charset=utf-8",
            $"checklist-runs-{Clock.Today:yyyy-MM-dd}.csv");

    /// <summary>A run when needed (§5.1), from a host's or a location's page if given: 409 <c>archived</c>, 409 <c>no_items</c>.</summary>
    [HttpPost("{id:guid}/runs")]
    [RequireRight(Area.Checklists, Level.Run)]
    [Audit(AuditEvents.ChecklistRunStarted)]
    public async Task<ActionResult<ChecklistRunDetail>> Start(Guid id, ChecklistRunStartRequest request, CancellationToken ct)
    {
        var run = await runs.StartAsync(id, request, ct);
        return CreatedAtAction(nameof(Run), new { runId = run.Id }, run);
    }

    /// <summary>A run in full: with Checklists: View, or for its assignee.</summary>
    [HttpGet("runs/{runId:guid}")]
    public async Task<ChecklistRunDetail> Run(Guid runId, CancellationToken ct) => await queries.RunAsync(runId, User, ct);

    /// <summary>One item, the whole of it (§5.2): with Checklists: Run, or by its assignee. 409 <c>run_closed</c>.</summary>
    [HttpPut("runs/{runId:guid}/items/{key}")]
    [NotAudited("the run records every tick with who and when")]
    public async Task<ChecklistRunDetail> Item(Guid runId, string key, ChecklistRunItemRequest request, CancellationToken ct) =>
        await runs.SetItemAsync(runId, key, request, ct);

    /// <summary>Completed with the handover note (§5.2): with Checklists: Run, or by its assignee. 409 <c>run_incomplete</c>, 409 <c>run_closed</c>.</summary>
    [HttpPost("runs/{runId:guid}/complete")]
    [Audit(AuditEvents.ChecklistRunCompleted)]
    public async Task<ChecklistRunDetail> Complete(Guid runId, ChecklistRunCompleteRequest request, CancellationToken ct) =>
        await runs.CompleteAsync(runId, request, ct);

    /// <summary>A run when needed given up, with a reason: 409 <c>not_on_demand</c>, 409 <c>run_closed</c>.</summary>
    [HttpPost("runs/{runId:guid}/cancel")]
    [RequireRight(Area.Checklists, Level.Run)]
    [Audit(AuditEvents.ChecklistRunCancelled)]
    public async Task<ChecklistRunDetail> Cancel(Guid runId, ChecklistRunReasonRequest request, CancellationToken ct) =>
        await runs.CancelAsync(runId, request, ct);

    /// <summary>A completed run reopened for a mistaken tick, with a reason (§5.2): 409 <c>not_completed</c>.</summary>
    [HttpPost("runs/{runId:guid}/reopen")]
    [RequireRight(Area.Checklists, Level.Manage)]
    [Audit(AuditEvents.ChecklistRunReopened)]
    public async Task<ChecklistRunDetail> Reopen(Guid runId, ChecklistRunReasonRequest request, CancellationToken ct) =>
        await runs.ReopenAsync(runId, request, ct);

    [HttpDelete("runs/{runId:guid}")]
    [RequireRight(Area.Checklists, Level.Manage)]
    [Audit(AuditEvents.ChecklistRunDeleted)]
    public async Task<IActionResult> DeleteRun(Guid runId, CancellationToken ct)
    {
        await runs.DeleteAsync(runId, ct);
        return NoContent();
    }

    /// <summary>
    /// <c>?name=…&amp;item=…</c> with the file as the body (§5.4): an item's photo (an image, stripped of its metadata) or a file on the
    /// run, with Checklists: Run or by its assignee. 413 <c>too_large</c>, 415 <c>not_an_image</c>, 422 <c>blocked_type</c>, 429
    /// <c>too_many_uploads</c>.
    /// </summary>
    [HttpPost("runs/{runId:guid}/files")]
    [FileUploadLimit]
    [Audit(AuditEvents.ChecklistRunFileAdded)]
    public async Task<ChecklistRunDetail> AddFile(Guid runId, [FromQuery] string? name, [FromQuery] string? item, [FromServices] FileStore store,
        [FromServices] UploadGuard uploads, [FromServices] IOptionsMonitor<KnowledgeBaseOptions> files, CancellationToken ct)
    {
        var perHour = files.CurrentValue.UploadsPerHour;
        if (User.UserId() is { } user && !uploads.TryEnter(user, perHour, out var retryAfter))
        {
            Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            throw new ApiException(StatusCodes.Status429TooManyRequests, FileErrors.TooManyUploads,
                $"At most {perHour} uploads per hour (KnowledgeBase:UploadsPerHour).");
        }
        var actor = new FileActor(User.UserId(), User.Identity?.Name,
            User.FindFirst(SessionClaims.DisplayName)?.Value is { Length: > 0 } display ? display : null, AuditContext.From(HttpContext));
        return await runs.AddFileAsync(runId, Request.Body, name, Request.ContentType, string.IsNullOrWhiteSpace(item) ? null : item, actor, store, ct);
    }

    /// <summary>A run's photo or file, only through the run (§5.4): with Checklists: View or for its assignee; an image inline, anything else a download.</summary>
    [HttpGet("runs/{runId:guid}/files/{fileId:guid}/{name}")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "application/octet-stream")]
    public async Task<IActionResult> RunFile(Guid runId, Guid fileId, string name, [FromServices] FileStore store, CancellationToken ct)
    {
        var file = await runs.FileAsync(runId, fileId, ct);
        var path = store.Locate(file.Path) ?? throw ApiException.NotFound("File");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers.XContentTypeOptions = "nosniff";
        if (file.Kind == FileKind.Image)
        {
            var inline = new ContentDispositionHeaderValue("inline");
            inline.SetHttpFileName(FileNames.NameOf(file));
            Response.Headers.ContentDisposition = inline.ToString();
            return File(stream, file.ContentType, enableRangeProcessing: true);
        }
        return File(stream, "application/octet-stream", FileNames.NameOf(file), enableRangeProcessing: true);
    }

    /// <summary>A photo or file taken off the run: with Checklists: Run or by its assignee.</summary>
    [HttpDelete("runs/{runId:guid}/files/{fileId:guid}")]
    [Audit(AuditEvents.ChecklistRunFileRemoved)]
    public async Task<ChecklistRunDetail> RemoveFile(Guid runId, Guid fileId, CancellationToken ct) => await runs.RemoveFileAsync(runId, fileId, ct);
}
