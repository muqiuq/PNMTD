using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Knowledge;

namespace PNMTD.Api.V1;

[Route("api/v1/kb")]
[RequireRight(Area.KnowledgeBase, Level.View)]
public sealed class KbNavigationController(KbNavigationService navigation) : V1ControllerBase
{
    [HttpGet("navigation")]
    public Task<KbNavigation> Navigation(CancellationToken ct) => navigation.ReadAsync(ct);

    [HttpPut("settings")]
    [RequireRight(Area.KnowledgeBase, Level.Manage)]
    [Audit(AuditEvents.KbNavigationChanged)]
    public async Task<IActionResult> Settings(KbNavigationSettings settings, CancellationToken ct)
    {
        await navigation.SettingsAsync(settings, ct);
        return NoContent();
    }

    [HttpPost("books")]
    [RequireRight(Area.KnowledgeBase, Level.Manage)]
    [Audit(AuditEvents.KbNavigationChanged)]
    public Task<Guid> CreateBook(KbBookRequest request, CancellationToken ct) => navigation.SaveBookAsync(null, request, ct);

    [HttpPut("books/{id:guid}")]
    [RequireRight(Area.KnowledgeBase, Level.Manage)]
    [Audit(AuditEvents.KbNavigationChanged)]
    public Task<Guid> UpdateBook(Guid id, KbBookRequest request, CancellationToken ct) => navigation.SaveBookAsync(id, request, ct);

    [HttpPost("folders")]
    [RequireRight(Area.KnowledgeBase, Level.Manage)]
    [Audit(AuditEvents.KbNavigationChanged)]
    public Task<Guid> CreateFolder(KbFolderRequest request, CancellationToken ct) => navigation.SaveFolderAsync(null, request, ct);

    [HttpPut("folders/{id:guid}")]
    [RequireRight(Area.KnowledgeBase, Level.Manage)]
    [Audit(AuditEvents.KbNavigationChanged)]
    public Task<Guid> UpdateFolder(Guid id, KbFolderRequest request, CancellationToken ct) => navigation.SaveFolderAsync(id, request, ct);

    [HttpPut("pages/{id:guid}/folder")]
    [RequireRight(Area.KnowledgeBase, Level.Edit)]
    [Audit(AuditEvents.KbPageMoved)]
    public async Task<IActionResult> Move(Guid id, KbPageMove request, CancellationToken ct)
    {
        await navigation.MoveAsync(id, request, ct);
        return NoContent();
    }
}
