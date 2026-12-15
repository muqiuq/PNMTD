using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Roadboard;

namespace PNMTD.Api.V1;

/// <summary>
/// The roadboard's admin API (docs/roadboard-plan.md §14.1): its configuration with a preview, everyone's devices, and the status line.
/// Configuration and devices need <i>Roadboard: Manage</i>; the status line <i>Message</i>. One's own devices are under /account/roadboard.
/// </summary>
[Route("api/v1/roadboard")]
[RequireRight(Area.Roadboard, Level.Message)]
public sealed class RoadboardController(RoadboardConfigService configs, RoadboardDevices devices, RoadboardStatusService status, RoadboardData data)
    : V1ControllerBase
{
    [HttpGet("config")]
    [RequireRight(Area.Roadboard, Level.Manage)]
    public async Task<RoadConfigDetail> Config(CancellationToken ct) => await configs.DetailAsync(ct);

    /// <summary>The whole configuration from the revision it was loaded at: 409 <c>edit_conflict</c> from an older one.</summary>
    [HttpPut("config")]
    [RequireRight(Area.Roadboard, Level.Manage)]
    [Audit(AuditEvents.RoadboardConfigChanged)]
    public async Task<RoadConfigDetail> SaveConfig(RoadConfigRequest request, CancellationToken ct) => await configs.SaveAsync(request, ct);

    /// <summary>A draft's page 1, as the editor would see it on a phone (§12.1).</summary>
    [HttpPost("preview")]
    [RequireRight(Area.Roadboard, Level.Manage)]
    [NotAudited("a preview: computed, nothing saved")]
    public async Task<IReadOnlyList<RoadElementData>> Preview(RoadPreviewRequest request, CancellationToken ct)
    {
        var v = new ApiValidator();
        var config = RoadboardConfig.Validate(request.Config, v);
        v.ThrowIfInvalid();
        return await data.PreviewAsync(config with { Elements = config.Elements }, User.Rights(), User, ct);
    }

    [HttpGet("devices")]
    [RequireRight(Area.Roadboard, Level.Manage)]
    public async Task<IReadOnlyList<RoadDeviceAdminItem>> Devices(CancellationToken ct) => await devices.AllAsync(ct);

    /// <summary>At once: the device's next request is refused, and the app on it logs out and deletes its data (§5.5).</summary>
    [HttpDelete("devices/{id:guid}")]
    [RequireRight(Area.Roadboard, Level.Manage)]
    [Audit(AuditEvents.RoadboardDeviceRemoved)]
    public async Task<IActionResult> RemoveDevice(Guid id, CancellationToken ct)
    {
        await devices.RemoveAsync(id, null, RoadRemoval.ByAdmin, ct);
        return NoContent();
    }

    [HttpGet("status")]
    public async Task<RoadStatusDetail> Status(CancellationToken ct) => await status.DetailAsync(ct);

    [HttpPut("status")]
    [Audit(AuditEvents.RoadboardStatusSet)]
    public async Task<RoadStatusItem> SetStatus(RoadStatusRequest request, CancellationToken ct) => await status.SetAsync(request, ct);

    [HttpDelete("status")]
    [Audit(AuditEvents.RoadboardStatusCleared)]
    public async Task<IActionResult> ClearStatus(CancellationToken ct)
    {
        await status.ClearAsync(ct);
        return NoContent();
    }
}
