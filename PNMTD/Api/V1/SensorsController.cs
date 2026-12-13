using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Services.Domain;

namespace PNMTD.Api.V1;

[Route("api/v1/sensors")]
[RequireRight(Area.Monitoring, Level.View)]
public sealed class SensorsController(SensorService sensors, EventService events, Cookie.CookieObjectNoteService notes) : V1ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<Paged<SensorListItem>>> List([FromQuery] SensorQuery query, CancellationToken ct) =>
        await sensors.ListAsync(query, ct);

    /// <summary>For a Viewer without <c>integration</c> (tokens and URLs).</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<SensorDetail>> Get(Guid id, CancellationToken ct) => await sensors.GetAsync(id, CanSeeSecrets, ct);

    [HttpPost]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorCreated)]
    public async Task<ActionResult<SensorDetail>> Create(SensorRequest request, CancellationToken ct)
    {
        var sensor = await sensors.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = sensor.Id }, sensor);
    }

    [HttpPut("{id:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorUpdated)]
    public async Task<ActionResult<SensorDetail>> Update(Guid id, SensorRequest request, CancellationToken ct) =>
        await sensors.UpdateAsync(id, request, CanSeeSecrets, ct);

    [HttpDelete("{id:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorDeleted)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await sensors.DeleteAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Moves the sensor to another host (docs/more-features-2-plan.md §1), its ENCAPSULADED children and a server's diagnostics sensors
    /// with it. 400 <c>hostId</c> for an unknown host; 409 <c>sensor_not_movable</c> for a sensor something else places (a checklist's,
    /// a licence's, a DNS zone's, PNMT's own, a diagnostics set's, an ENCAPSULADED child).
    /// </summary>
    [HttpPost("{id:guid}/host")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorMoved)]
    public async Task<ActionResult<SensorDetail>> Move(Guid id, SensorHostRequest request, CancellationToken ct) =>
        await sensors.MoveAsync(id, request.HostId, CanSeeSecrets, ct);

    /// <summary>
    /// Acknowledges the sensor (docs/fix-run1-plan.md §4.2): writes its acknowledgement code with the person's name. 409
    /// <c>not_acknowledgeable</c>, or <c>nothing_to_acknowledge</c> when it is OK already; 400 <c>confirmation_required</c>.
    /// </summary>
    [HttpPost("{id:guid}/acknowledge")]
    [RequireRight(Area.Monitoring, Level.Acknowledge)]
    [Audit(AuditEvents.SensorAcknowledged)]
    public async Task<ActionResult<SensorDetail>> Acknowledge(Guid id, SensorAcknowledgeRequest request, CancellationToken ct) =>
        await sensors.AcknowledgeAsync(id, request, User, CanSeeSecrets, ct);

    [HttpPost("{id:guid}/tokens/rotate")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorTokensRotated)]
    public async Task<ActionResult<SensorIntegration>> RotateTokens(Guid id, RotateTokensRequest request, CancellationToken ct) =>
        await sensors.RotateTokensAsync(id, request, ct);

    [HttpPost("lookup")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [NotAudited("a lookup by token: changes nothing")]
    public async Task<ActionResult<TokenLookupResult>> Lookup(TokenLookupRequest request, CancellationToken ct) =>
        await sensors.LookupAsync(request, ct);

    /// <summary>Cookie's notes on the sensor (docs/cookie-object-notes-plan.md §5): those the reader may see, newest first.</summary>
    [HttpGet("{id:guid}/cookie-notes")]
    public async Task<ActionResult<IReadOnlyList<CookieObjectNoteItem>>> CookieNotes(Guid id, CancellationToken ct)
    {
        await sensors.EnsureExistsAsync(id, ct);
        return Ok(await notes.ListAsync(id, User, ct));
    }

    [HttpGet("{id:guid}/events")]
    public async Task<ActionResult<Paged<EventItem>>> Events(Guid id, [FromQuery] EventQuery query, CancellationToken ct)
    {
        await sensors.EnsureExistsAsync(id, ct);
        query.SensorId = id;
        return await events.ListAsync(query, ct);
    }

    [HttpGet("{id:guid}/notification-rules")]
    public async Task<ActionResult<IReadOnlyList<NotificationRuleItem>>> NotificationRules(Guid id, CancellationToken ct) =>
        Ok(await sensors.NotificationRulesAsync(id, CanSeeSecrets, ct));

    [HttpPut("{id:guid}/notification-rules/{ruleId:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.NotificationRuleSensorLinked)]
    public async Task<IActionResult> LinkRule(Guid id, Guid ruleId, CancellationToken ct)
    {
        await sensors.LinkRuleAsync(id, ruleId, ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}/notification-rules/{ruleId:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.NotificationRuleSensorUnlinked)]
    public async Task<IActionResult> UnlinkRule(Guid id, Guid ruleId, CancellationToken ct)
    {
        await sensors.UnlinkRuleAsync(id, ruleId, ct);
        return NoContent();
    }
    /// <summary>Many sensors' importance at once (docs/ai-operations-plan.md §11.1): how many changed.</summary>
    [HttpPut("importance")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.SensorsImportanceChanged)]
    public async Task<ActionResult<int>> Importance(ImportanceRequest request, CancellationToken ct) => Ok(await sensors.SetImportanceAsync(request, ct));
}
