using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;
using PNMTD.Lib.Helper;

namespace PNMTD.Api.V1;

/// <summary>
/// Checklists' assignments and days (docs/checklists-plan.md §6, §8.1, §8.3, §12): a checklist's assignments read with <i>View</i> and
/// changed with <i>Edit</i>, an occurrence skipped with <i>Edit</i>; <i>Today</i> for everyone signed in (one's own runs, everyone's with
/// <i>View</i>); the shift log with <i>View</i>; the settings read with <i>View</i>, changed with <i>Manage</i>. The handover of a run for
/// <i>View</i> or its assignee, the availability plan's marks and column for whoever sees the plan.
/// </summary>
[Route("api/v1/checklists")]
[Authorize]
public sealed class ChecklistAssignmentsController(ChecklistAssignmentService assignments, ChecklistDays days) : V1ControllerBase
{
    /// <summary>A checklist's assignments, each with its next occurrence and who it goes to, its last run and its sensor.</summary>
    [HttpGet("{id:guid}/assignments")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<IReadOnlyList<ChecklistAssignmentItem>> List(Guid id, CancellationToken ct) => await assignments.ListAsync(id, ct);

    /// <summary>A new assignment: 409 <c>too_many_assignments</c> past 20. Its runs and sensor are made at once.</summary>
    [HttpPost("{id:guid}/assignments")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistAssignmentCreated)]
    public async Task<ChecklistAssignmentItem> Create(Guid id, ChecklistAssignmentRequest request, CancellationToken ct) =>
        await assignments.CreateAsync(id, request, ct);

    /// <summary>The whole form; its runs that haven't opened follow it.</summary>
    [HttpPut("{id:guid}/assignments/{assignmentId:guid}")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistAssignmentChanged)]
    public async Task<ChecklistAssignmentItem> Update(Guid id, Guid assignmentId, ChecklistAssignmentRequest request, CancellationToken ct) =>
        await assignments.UpdateAsync(id, assignmentId, request, ct);

    /// <summary>Removed with its sensor; its runs stay.</summary>
    [HttpDelete("{id:guid}/assignments/{assignmentId:guid}")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistAssignmentRemoved)]
    public async Task<IActionResult> Delete(Guid id, Guid assignmentId, CancellationToken ct)
    {
        await assignments.DeleteAsync(id, assignmentId, ct);
        return NoContent();
    }

    /// <summary>An occurrence skipped by hand, today or later: 409 <c>run_finished</c>, 409 <c>closed_day</c>.</summary>
    [HttpPost("assignments/{id:guid}/skip")]
    [RequireRight(Area.Checklists, Level.Edit)]
    [Audit(AuditEvents.ChecklistOccurrenceSkipped)]
    public async Task<ChecklistAssignmentItem> Skip(Guid id, ChecklistSkipRequest request, CancellationToken ct) => await assignments.SkipAsync(id, request, ct);

    /// <summary>What the assignment editor picks from: people, groups, responsibilities, hosts, the other assignments, the defaults.</summary>
    [HttpGet("assignments/options")]
    [RequireRight(Area.Checklists, Level.Edit)]
    public async Task<ChecklistAssignmentOptions> Options(CancellationToken ct) => await assignments.OptionsAsync(ct);

    /// <summary>
    /// <i>Today</i> (§8.1): one's own runs of today for everyone signed in (the menu and the dashboard line ask with <c>mine=true</c>), every
    /// run of today with <i>View</i>, the checklists one may start with <i>Run</i>.
    /// </summary>
    [HttpGet("today")]
    public async Task<ChecklistToday> Today([FromQuery] bool mine, CancellationToken ct) => await days.TodayAsync(User, mine, ct);

    /// <summary>The shift log (§8.3): a day per row, newest first, by default the last 7 days, at most 92.</summary>
    [HttpGet("log")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<ChecklistLog> Log([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? checklistId, [FromQuery] Guid? userId,
        CancellationToken ct) => await days.LogAsync(from, to, checklistId, userId, User.UserId(), ct);

    [HttpGet("log/export.csv")]
    [RequireRight(Area.Checklists, Level.View)]
    [ProducesResponseType<FileContentResult>(StatusCodes.Status200OK, "text/csv")]
    public async Task<IActionResult> LogExport([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? checklistId, [FromQuery] Guid? userId,
        CancellationToken ct)
    {
        var log = await days.LogAsync(from, to, checklistId, userId, User.UserId(), ct);
        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(ChecklistDays.LogCsv(log))).ToArray(), "text/csv; charset=utf-8",
            $"shift-log-{log.From:yyyy-MM-dd}-{log.To:yyyy-MM-dd}.csv");
    }

    /// <summary>The handover a run shows first (§8.3): for <i>View</i> and the run's assignee; 204 when there is none.</summary>
    [HttpGet("runs/{runId:guid}/handover")]
    [ProducesResponseType<ChecklistHandover>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Handover(Guid runId, CancellationToken ct) =>
        await days.HandoverAsync(runId, User, ct) is { } handover ? Ok(handover) : NoContent();

    /// <summary>The availability plan's day marks (§8.3), for whoever sees the plan; empty for others.</summary>
    [HttpGet("plan-marks")]
    public async Task<IReadOnlyList<ChecklistPlanDay>> PlanMarks([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        await days.PlanMarksAsync(from, to, User, ct);

    /// <summary>The plan's <i>Status</i> column <i>Checklists done</i> (§8.3), by default this year.</summary>
    [HttpGet("plan-status")]
    public async Task<ChecklistPlanStatus> PlanStatus([FromQuery] int? year, CancellationToken ct) => await days.PlanStatusAsync(year, User, ct);

    [HttpGet("settings")]
    [RequireRight(Area.Checklists, Level.View)]
    public async Task<ChecklistSettingsItem> Settings(CancellationToken ct) => await assignments.SettingsAsync(ct);

    /// <summary>The defaults of new assignments and the sensors' default host (§8.1).</summary>
    [HttpPut("settings")]
    [RequireRight(Area.Checklists, Level.Manage)]
    [Audit(AuditEvents.ChecklistSettingsChanged)]
    public async Task<ChecklistSettingsItem> SaveSettings(ChecklistSettings request, CancellationToken ct) => await assignments.SaveSettingsAsync(request, ct);
}
