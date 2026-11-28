using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Lib.Agent;
using PNMTD.Services.Domain;

namespace PNMTD.Api.V1;

/// <summary>
/// A sensor's alarms (docs/fix-run1-plan.md §5.2, §5.6), servers' and routers' alike: the open ones and the last 50 that ended, and
/// acknowledging one or all. Acknowledging needs Monitoring: Acknowledge, which Edit includes (§4.2).
/// </summary>
[Route("api/v1/sensors/{id:guid}/alarms")]
[Authorize]
public sealed class SensorAlarmsController(SensorAlarmApiService alarms) : V1ControllerBase
{
    /// <summary>The open alarms, newest first, and the last 50 that ended, with who acknowledged them.</summary>
    [HttpGet]
    [RequireRight(Area.Monitoring, Level.View)]
    public async Task<ActionResult<SensorAlarmsView>> List(Guid id, CancellationToken ct) => await alarms.ListAsync(id, ct);

    /// <summary>
    /// Acknowledges an open alarm: it ends, in the person's name, and the condition is written at once. <c>confirmed</c> is required;
    /// 409 when the alarm ended already. Audited.
    /// </summary>
    [HttpPost("{alarmId:guid}/acknowledge")]
    [RequireRight(Area.Monitoring, Level.Acknowledge)]
    [Audit(AuditEvents.SensorAlarmAcknowledged)]
    public async Task<ActionResult<SensorAlarmsView>> Acknowledge(Guid id, Guid alarmId, SensorAlarmAcknowledgeRequest request, CancellationToken ct) =>
        await alarms.AcknowledgeAsync(id, alarmId, request, ct);

    /// <summary>Acknowledges every open alarm of the sensor; 409 when none is open. Audited.</summary>
    [HttpPost("acknowledge")]
    [RequireRight(Area.Monitoring, Level.Acknowledge)]
    [Audit(AuditEvents.SensorAlarmAcknowledged)]
    public async Task<ActionResult<SensorAlarmsView>> AcknowledgeAll(Guid id, SensorAlarmAcknowledgeRequest request, CancellationToken ct) =>
        await alarms.AcknowledgeAsync(id, null, request, ct);
}

/// <summary>
/// <i>Admin → Servers → Defaults</i> (docs/fix-run1-plan.md §5.7): what servers of each platform get when they join, and applying it
/// to existing servers after a preview. Servers: Manage.
/// </summary>
[Route("api/v1/agents/defaults")]
[RequireRight(Area.Servers, Level.Manage)]
public sealed class AgentDefaultsController(AgentDefaultsService defaults) : V1ControllerBase
{
    /// <summary>Both platforms' defaults.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AgentSettingDefaults>>> List(CancellationToken ct) => Ok(await defaults.ListAsync(ct));

    /// <summary>Saves a platform's defaults; servers that joined keep their own settings. Audited.</summary>
    [HttpPut("{platform}")]
    [Audit(AuditEvents.ServerDefaultsChanged)]
    public async Task<ActionResult<AgentSettingDefaults>> Save(AgentPlatform platform, AgentSettingDefaultsRequest request, CancellationToken ct) =>
        await defaults.SaveAsync(platform, request, ct);

    /// <summary>Which servers would change, and how, if the chosen panels of the defaults were applied to them. Changes nothing.</summary>
    [HttpPost("{platform}/preview")]
    [NotAudited("a preview changes nothing")]
    public async Task<ActionResult<AgentDefaultsPreview>> Preview(AgentPlatform platform, AgentDefaultsApplyRequest request, CancellationToken ct) =>
        await defaults.PreviewAsync(platform, request, ct);

    /// <summary>Applies the chosen panels of the defaults to the chosen servers, as the preview showed; <c>confirmed</c> is required. Audited.</summary>
    [HttpPost("{platform}/apply")]
    [Audit(AuditEvents.ServerDefaultsApplied)]
    public async Task<ActionResult<AgentDefaultsPreview>> Apply(AgentPlatform platform, AgentDefaultsApplyRequest request, CancellationToken ct) =>
        await defaults.ApplyAsync(platform, request, ct);
}
