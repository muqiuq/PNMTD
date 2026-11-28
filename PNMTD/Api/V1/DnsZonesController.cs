using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Services.Domain;

namespace PNMTD.Api.V1;

[Route("api/v1/dns-zones")]
[RequireRight(Area.Monitoring, Level.View)]
public sealed class DnsZonesController(DnsZoneService zones) : V1ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<Paged<DnsZoneItem>>> List([FromQuery] PageQuery query, CancellationToken ct) =>
        await zones.ListAsync(query, ct);

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DnsZoneDetail>> Get(Guid id, CancellationToken ct) => await zones.GetAsync(id, ct);

    [HttpPost]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsZoneCreated)]
    public async Task<ActionResult<DnsZoneDetail>> Create(DnsZoneRequest request, CancellationToken ct)
    {
        var zone = await zones.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = zone.Id }, zone);
    }

    [HttpPut("{id:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsZoneUpdated)]
    public async Task<ActionResult<DnsZoneDetail>> Update(Guid id, DnsZoneRequest request, CancellationToken ct) =>
        await zones.UpdateAsync(id, request, ct);

    [HttpDelete("{id:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsZoneDeleted)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await zones.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/force-update")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsZoneUpdateForced)]
    public async Task<IActionResult> ForceUpdate(Guid id, CancellationToken ct)
    {
        await zones.ForceUpdateAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// <i>Ignore</i>, and with a TTL or a value the record in the zone file (docs/fix-run1-plan.md §10.3): 409
    /// <c>zone_changed</c> when the zone file isn't the <c>zoneVersion</c> sent.
    /// </summary>
    [HttpPut("{id:guid}/records/{recordId:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsRecordUpdated, AuditEvents.DnsRecordChanged)]
    public async Task<ActionResult<DnsRecord>> UpdateRecord(Guid id, Guid recordId, DnsRecordRequest request, CancellationToken ct) =>
        await zones.UpdateRecordAsync(id, recordId, request, ct);

    /// <summary>The record's line out of the zone file (§10.3), from the <c>zoneVersion</c> the page loaded.</summary>
    [HttpDelete("{id:guid}/records/{recordId:guid}")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsRecordDeleted)]
    public async Task<IActionResult> DeleteRecord(Guid id, Guid recordId, [FromQuery] string? zoneVersion, CancellationToken ct)
    {
        await zones.DeleteRecordAsync(id, recordId, zoneVersion, ct);
        return NoContent();
    }

    /// <summary>A new record in the zone file (§10.5).</summary>
    [HttpPost("{id:guid}/records")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsRecordAdded)]
    public async Task<ActionResult<DnsRecord>> AddRecord(Guid id, DnsRecordAddRequest request, CancellationToken ct)
    {
        var record = await zones.AddRecordAsync(id, request, ct);
        return CreatedAtAction(nameof(Get), new { id }, record);
    }

    /// <summary>
    /// The last check's answer for a name and type becomes the zone file's (§10.4): only with <c>confirmed: true</c>, 409
    /// <c>check_again</c> when that check is older than the zone's interval.
    /// </summary>
    [HttpPost("{id:guid}/records/accept")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [Audit(AuditEvents.DnsRecordAccepted)]
    public async Task<ActionResult<DnsZoneDetail>> AcceptRecords(Guid id, DnsRecordAcceptRequest request, CancellationToken ct) =>
        await zones.AcceptAsync(id, request, ct);

    /// <summary>What the resolvers answer now, for the record form (§10.5).</summary>
    [HttpPost("{id:guid}/lookup")]
    [RequireRight(Area.Monitoring, Level.Edit)]
    [NotAudited("a lookup: changes nothing")]
    public async Task<ActionResult<DnsLookupResult>> Lookup(Guid id, DnsLookupRequest request, CancellationToken ct) =>
        await zones.LookupAsync(id, request, ct);

    [HttpGet("{id:guid}/log")]
    public async Task<ActionResult<Paged<DnsLogEntry>>> Log(Guid id, [FromQuery] PageQuery query, CancellationToken ct) =>
        await zones.LogAsync(id, query, ct);

    [HttpGet("log")]
    public async Task<ActionResult<Paged<DnsLogEntry>>> AllLogs([FromQuery] PageQuery query, CancellationToken ct) =>
        await zones.LogAsync(null, query, ct);
}
