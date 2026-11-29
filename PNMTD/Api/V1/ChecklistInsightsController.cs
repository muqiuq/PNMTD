using Microsoft.AspNetCore.Mvc;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;

namespace PNMTD.Api.V1;

/// <summary>
/// A checklist's run calendar and its items' history (docs/checklists-plan.md §8.2), for its <i>Runs</i> tab: <i>Checklists: View</i>.
/// Dates are PNMT's local ones; without them, this month and the two before it.
/// </summary>
[Route("api/v1/checklists")]
[RequireRight(Area.Checklists, Level.View)]
public sealed class ChecklistInsightsController(ChecklistInsights insights) : V1ControllerBase
{
    /// <summary>A row per assignment, a cell per occurrence with its run's state and tone, and the runs when needed.</summary>
    [HttpGet("{id:guid}/calendar")]
    public async Task<ChecklistCalendar> Calendar(Guid id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        await insights.CalendarAsync(id, from, to, ct);

    /// <summary>Every item of the current revision with its answers over the runs: a Value item's numbers, the others' outcomes.</summary>
    [HttpGet("{id:guid}/items/history")]
    public async Task<ChecklistItemHistories> Items(Guid id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        await insights.ItemsAsync(id, from, to, ct);

    /// <summary>One item's answers, by its key across revisions: a reworded item keeps its history; 404 for a key no revision has.</summary>
    [HttpGet("{id:guid}/items/{key}/history")]
    public async Task<ChecklistItemHistory> Item(Guid id, string key, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        await insights.ItemAsync(id, key, from, to, ct);
}
