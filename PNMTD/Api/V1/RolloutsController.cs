using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Models.Db;
using PNMTD.Rollouts;

namespace PNMTD.Api.V1;

/// <summary>
/// Rollouts (docs/fix-run1-plan.md §8.4, §11): many servers updated in waves, their agents or their Linux packages. Every endpoint needs Servers:
/// Run, as installing OS updates on one server; agent updates and their presets also Servers: Manage, which the service checks per kind (403
/// <c>missing_right</c>). Starting, pausing, resuming, stopping and changing presets are audited with the kind. Not for Cookie or MCP.
/// </summary>
[Route("api/v1/rollouts")]
[Authorize]
public sealed class RolloutsController(RolloutService rollouts) : V1ControllerBase
{
    [HttpGet]
    [RequireRight(Area.Servers, Level.Run)]
    public async Task<ActionResult<Paged<RolloutItem>>> List([FromQuery] RolloutQuery query, CancellationToken ct) => await rollouts.ListAsync(query, ct);

    /// <summary>The rollouts that haven't ended: Admin → Servers' strip, the dashboard's <i>OS updates</i> card (§8.4.3).</summary>
    [HttpGet("running")]
    [RequireRight(Area.Monitoring, Level.View)]
    public async Task<ActionResult<IReadOnlyList<RolloutItem>>> Running(CancellationToken ct) => Ok(await rollouts.RunningAsync(ct));

    /// <summary>What a rollout would do (§8.4.3): the waves, the skipped servers and why, the estimate, for OS updates the packages and removals.</summary>
    [HttpPost("preview")]
    [RequireRight(Area.Servers, Level.Run)]
    [NotAudited("a preview changes nothing")]
    public async Task<ActionResult<RolloutPreview>> Preview(RolloutRequest request, CancellationToken ct)
    {
        Check(request);
        return await rollouts.PreviewAsync(request, Actor(), ct);
    }

    /// <summary>
    /// Starts a rollout, now or at <c>startAt</c>; without options, the preset's or the kind's <i>Default</i> (a single server's <i>Update to
    /// x.y.z</i>, §8.3). 409 <c>no_servers</c> when it would take none.
    /// </summary>
    [HttpPost]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutStarted)]
    public async Task<ActionResult<RolloutDetail>> Create(RolloutRequest request, CancellationToken ct)
    {
        Check(request);
        return await rollouts.CreateAsync(request, Actor(), ct);
    }

    [HttpGet("{id:guid}")]
    [RequireRight(Area.Servers, Level.Run)]
    public async Task<ActionResult<RolloutDetail>> Get(Guid id, CancellationToken ct) => await rollouts.DetailAsync(id, Actor(), ct);

    /// <summary><i>Pause</i>: the running servers finish, none starts.</summary>
    [HttpPost("{id:guid}/pause")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutPaused)]
    public async Task<ActionResult<RolloutDetail>> Pause(Guid id, CancellationToken ct) => await rollouts.PauseAsync(id, Actor(), ct);

    [HttpPost("{id:guid}/resume")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutResumed)]
    public async Task<ActionResult<RolloutDetail>> Resume(Guid id, CancellationToken ct) => await rollouts.ResumeAsync(id, Actor(), ct);

    /// <summary><i>Stop</i>: as Pause, and it ends; on a rollout that stopped by itself, it marks it handled (its 435 ends).</summary>
    [HttpPost("{id:guid}/stop")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutStopped)]
    public async Task<ActionResult<RolloutDetail>> Stop(Guid id, CancellationToken ct) => await rollouts.StopAsync(id, Actor(), ct);

    /// <summary><i>Retry failed</i>: the failed servers once more, and the rollout runs again.</summary>
    [HttpPost("{id:guid}/retry")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutResumed)]
    public async Task<ActionResult<RolloutDetail>> Retry(Guid id, CancellationToken ct) => await rollouts.RetryAsync(id, Actor(), ct);

    [HttpGet("presets")]
    [RequireRight(Area.Servers, Level.Run)]
    public async Task<ActionResult<IReadOnlyList<RolloutPresetItem>>> Presets([FromQuery] RolloutKind? kind, CancellationToken ct) =>
        Ok(await rollouts.PresetsAsync(kind, ct));

    [HttpPost("presets")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutPresetChanged)]
    public async Task<ActionResult<RolloutPresetItem>> CreatePreset(RolloutPresetRequest request, CancellationToken ct) =>
        await rollouts.CreatePresetAsync(request, Actor(), ct);

    [HttpPut("presets/{id:guid}")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutPresetChanged)]
    public async Task<ActionResult<RolloutPresetItem>> UpdatePreset(Guid id, RolloutPresetRequest request, CancellationToken ct) =>
        await rollouts.UpdatePresetAsync(id, request, Actor(), ct);

    [HttpDelete("presets/{id:guid}")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.RolloutPresetChanged)]
    public async Task<IActionResult> DeletePreset(Guid id, CancellationToken ct)
    {
        await rollouts.DeletePresetAsync(id, Actor(), ct);
        return NoContent();
    }

    /// <summary>Which servers is required: the selection or a filter.</summary>
    private static void Check(RolloutRequest request) =>
        new ApiValidator().Check(request.Servers is not null, "servers", "Which servers: their ids, or a filter.").ThrowIfInvalid();

    /// <summary>"Anna Muster (amuster)", as the agents' logs and the rollout's name it.</summary>
    private RolloutActor Actor()
    {
        var actor = Auth.Actor.Of(HttpContext);
        return new RolloutActor(actor.Id, actor.Label ?? "?", AuditWho.From(HttpContext), User.Has(Area.Servers, Level.Manage));
    }
}
