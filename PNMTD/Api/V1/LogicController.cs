using System.Text;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1;

/// <summary>
/// Logic (docs/logic-plan.md §13): the logics, their runs, the test, who an action reaches, the templates and where objects are used.
/// <i>Logic: View</i> reads and runs the dry run; <i>Edit</i> changes logics, sends a test for real and ends runs. Saving a logic also
/// needs each action's own right (§9.1), which <see cref="LogicService"/> checks.
/// </summary>
[Route("api/v1/logic")]
[RequireRight(Area.Logic, Level.View)]
public sealed class LogicController(LogicQueries queries, LogicService logics, LogicTester tester, LogicRunControl runs, LogicPeople people,
    PNMTD.Cookie.Lounge.LoungeNotices lounge, LogicPageQueries page)
    : V1ControllerBase
{
    /// <summary>Every logic, in the task's order (§8.1). Without Logic: Edit, a notification address shows masked.</summary>
    [HttpGet]
    public async Task<IReadOnlyList<LogicListItem>> List(CancellationToken ct) => await queries.ListAsync(CanSeeAddresses, ct);

    [HttpGet("{id:guid}")]
    public async Task<LogicDetail> Get(Guid id, CancellationToken ct) => await queries.GetAsync(id, CanSeeAddresses, ct);

    /// <summary>
    /// A new logic, last in the order: 400 for the definition, 403 <c>action_right</c> naming an action whose right is missing, 409
    /// <c>duplicate_name</c>, 409 <c>logic_cycle</c> for a cycle through pass through, 409 <c>too_many_logics</c>.
    /// </summary>
    [HttpPost]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicCreated)]
    [ProducesResponseType<LogicDetail>(StatusCodes.Status201Created)]
    public async Task<ActionResult<LogicDetail>> Create(LogicRequest request, CancellationToken ct)
    {
        var created = await logics.CreateAsync(request, Actor(), ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>The editor's save: as for create, and 409 <c>edit_conflict</c> when it changed since <c>updatedAt</c>.</summary>
    [HttpPut("{id:guid}")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicChanged)]
    public async Task<LogicDetail> Update(Guid id, LogicRequest request, CancellationToken ct) => await logics.UpdateAsync(id, request, Actor(), ct);

    /// <summary>On or off: switching on checks cycles (409 <c>logic_cycle</c>); off ends its open runs without their end actions (§4.4).</summary>
    [HttpPut("{id:guid}/enabled")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicSwitched)]
    public async Task<LogicDetail> Switch(Guid id, LogicEnabledRequest request, CancellationToken ct) =>
        await logics.SwitchAsync(id, request.Enabled, Actor(), ct);

    /// <summary>The new order: every logic's id once (400 otherwise).</summary>
    [HttpPut("order")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicsReordered)]
    public async Task<IActionResult> Reorder(LogicOrderRequest request, CancellationToken ct)
    {
        await logics.ReorderAsync(request.Ids, Actor(), ct);
        return NoContent();
    }

    /// <summary>A copy, off, named "… (copy)".</summary>
    [HttpPost("{id:guid}/duplicate")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicDuplicated)]
    [ProducesResponseType<LogicDetail>(StatusCodes.Status201Created)]
    public async Task<ActionResult<LogicDetail>> Duplicate(Guid id, CancellationToken ct)
    {
        var copy = await logics.DuplicateAsync(id, Actor(), ct);
        return CreatedAtAction(nameof(Get), new { id = copy.Id }, copy);
    }

    /// <summary>Deletes it with its runs; its open runs end without their end actions (§4.4).</summary>
    [HttpDelete("{id:guid}")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicDeleted)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await logics.DeleteAsync(id, Actor(), ct);
        return NoContent();
    }

    /// <summary>
    /// The test (§8.3): the dry run of a saved or unsaved definition with an event or a sample. <c>send</c> sends it for real, with "[Test] ",
    /// and needs <i>Logic: Edit</i> (403 otherwise); the tester audits that as <c>LogicTestSent</c>.
    /// </summary>
    [HttpPost("test")]
    [NotAudited("a dry run changes nothing; a test sent for real is audited by the tester (LogicTestSent)")]
    public async Task<LogicTestResult> Test(LogicTestRequest request, CancellationToken ct)
    {
        if (request.Send && !User.Has(Area.Logic, Level.Edit))
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "forbidden", "Sending a test for real needs Logic: Edit.");
        }
        return await tester.TestAsync(request, Actor(), ct);
    }

    /// <summary>The events the test offers: the scope's sensors' events of the last 7 days, newest first.</summary>
    [HttpPost("test/events")]
    [NotAudited("a read: the events a test can use")]
    public async Task<IReadOnlyList<LogicTestEventItem>> TestEvents(LogicTestEventsRequest request, CancellationToken ct) =>
        await tester.EventsAsync(request, ct);

    /// <summary>Who an action would reach now (§8.2), resolved as the action would be.</summary>
    [HttpPost("who")]
    [NotAudited("a read: today's chain for a who")]
    public async Task<LogicWhoPreview> Who(LogicWhoRequest request, CancellationToken ct) => await people.PreviewAsync(request, ct);

    /// <summary>The templates to start from (§8.1).</summary>
    [HttpGet("templates")]
    public async Task<IReadOnlyList<LogicTemplate>> Templates(CancellationToken ct) => await queries.TemplatesAsync(ct);

    /// <summary>The runs, newest first (§8.4).</summary>
    [HttpGet("runs")]
    public async Task<Paged<LogicRunItem>> Runs([FromQuery] LogicRunQuery query, CancellationToken ct) => await queries.RunsAsync(query, ct);

    [HttpGet("runs/export.csv")]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    public async Task<IActionResult> RunsExport([FromQuery] LogicRunQuery query, CancellationToken ct)
    {
        var csv = await queries.RunsCsvAsync(query, ct);
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", "logic-runs.csv");
    }

    [HttpGet("runs/{id:guid}")]
    public async Task<LogicRunItem> Run(Guid id, CancellationToken ct) => await queries.RunAsync(id, ct);

    /// <summary><i>End now</i> (§8.4): with or without the run's end actions; 409 <c>not_open</c>.</summary>
    [HttpPost("runs/{id:guid}/end")]
    [RequireRight(Area.Logic, Level.Edit)]
    [Audit(AuditEvents.LogicRunEnded)]
    public async Task<LogicRunItem> EndRun(Guid id, LogicRunEndRequest request, CancellationToken ct) =>
        await runs.EndAsync(id, request.EndActions, Actor(), ct);

    /// <summary>The logics that name an object, and their open runs on it (§8.5).</summary>
    [HttpGet("used-by")]
    public async Task<LogicUsedBy> UsedBy([FromQuery] LogicReferenceKind kind, [FromQuery] Guid id, CancellationToken ct) =>
        await queries.UsedByAsync(kind, id, ct);

    /// <summary>What the editor picks from (§8.2): people, groups, responsibilities, boards, checklists and hosts, with Logic: View only.</summary>
    [HttpGet("options")]
    public async Task<LogicPickers> Options(CancellationToken ct) => await page.PickersAsync(ct);

    /// <summary>The page's header (§8.1): the logic task, the notification task and the Logic sensor.</summary>
    [HttpGet("status")]
    public async Task<LogicStatus> Status(CancellationToken ct) => await page.StatusAsync(ct);

    /// <summary>Who reads the lounge, for the editor's warning on a lounge message (§4.7).</summary>
    [HttpGet("lounge-audience")]
    public async Task<LogicLoungeAudience> LoungeAudience(CancellationToken ct) => await lounge.AudienceAsync(ct);

    /// <summary>A Pushover key or a webhook's URL can carry a secret: shown to whoever may change the logic, masked for the others.</summary>
    private bool CanSeeAddresses => User.Has(Area.Logic, Level.Edit);

    private LogicActor Actor() => new(User.UserId(), Name(), UserRights.Of(User), AuditWho.From(HttpContext));

    private string Name() => User.FindFirst(SessionClaims.DisplayName)?.Value is { Length: > 0 } display ? display : User.Identity?.Name ?? "someone";
}
