using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Availability;
using PNMTD.Boards;

namespace PNMTD.Roadboard;

/// <summary>
/// Page 2 (docs/roadboard-plan.md §9): the availability plan for a phone. Every call goes through <see cref="AvailabilityService"/> with the
/// device's capped principal, so the plan's own rules decide (one's own column from today on, one's own notes); the checks here come on
/// top: the page and its editing switched on, the device's own person only, at most 62 days, and the others' cells only when <i>Team</i>
/// shows everyone.
/// </summary>
public sealed class RoadboardPlan(AvailabilityService availability)
{
    public const int MaxDays = 62;

    public async Task<RoadPlan> PlanAsync(RoadboardAccess.Grant grant, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var config = grant.Config;
        var inPlan = await availability.InPlanAsync(grant.Principal, ct);
        if (!config.Plan.Enabled || !(grant.Rights.Has(Area.Availability, Level.View) || inPlan))
        {
            throw new ApiException(StatusCodes.Status404NotFound, "plan_off", "The plan isn't on the roadboard.");
        }
        var today = AvailabilityPlan.Today;
        var start = from ?? today.AddDays(-config.Plan.DaysBack);
        var end = to ?? today.AddDays(config.Plan.DaysAhead);
        if (end < start || end.DayNumber - start.DayNumber >= MaxDays * 2)
        {
            throw ApiException.BadRequest($"From before to, at most {MaxDays * 2} days.");
        }
        var plan = await availability.PlanAsync(new AvailabilityPlanQuery { From = start, To = end }, grant.Principal, ct);
        var me = grant.User.Id;
        // Team (§9.2): everyone's cells, or one's own only. The people stay: the responsible, the fallback and the notes name them anyway.
        var team = config.Plan.Team;
        string Name(string name) => config.People == BoardPeople.Initials ? BoardData.Initials(name) : name;
        return new RoadPlan(plan.From, plan.To, plan.Today,
            plan.People.Select(p => new RoadPerson(p.Id, Name(p.Name), p.Code, p.Color, p.Id == me)).OrderByDescending(p => p.Me).ToList(),
            plan.Types.Where(t => !t.Retired).OrderBy(t => t.Order).Select(t => new RoadType(t.Id, t.Name, t.Code, t.Color, t.IsDayOff)).ToList(),
            plan.Days.Select(d => new RoadDay(d.Date, d.Weekday, d.Closed, d.Holiday, d.Hours, d.ResponsibleId, d.FallbackId, d.Comment,
                d.Cells.Where(c => team || c.UserId == me).Select(c => new RoadCell(c.UserId, c.TypeId)).ToList(),
                plan.InPlan && !d.Closed && d.Date >= plan.Today && d.Missing > 0 && d.Cells.All(c => c.UserId != me),
                d.Notes.Select(n => new RoadNote(n.Id, n.UserId, Name(n.Author), n.Text, n.ChangedAt, n.UserId == me)).ToList(),
                d.ResponsibleWorks, d.FallbackWorks, d.Counts)).ToList(),
            plan.InPlan, config.Plan.Edit && plan.InPlan, plan.ResponsibleLabel, plan.TimeZone, EditFrom(config), team,
            plan.Columns.Select(c => new RoadPlanColumn(c.Id, c.Name, c.Minimum)).ToList());
    }

    /// <summary>The first day of one's own column a phone may change: the near past (§9.3), <c>pastDays</c> back from today.</summary>
    public static DateOnly EditFrom(RoadConfig config) => AvailabilityPlan.Today.AddDays(-Math.Clamp(config.Plan.PastDays, 0, 31));

    private async Task EditableAsync(RoadboardAccess.Grant grant, CancellationToken ct)
    {
        if (!grant.Config.Plan.Enabled)
        {
            throw new ApiException(StatusCodes.Status404NotFound, "plan_off", "The plan isn't on the roadboard.");
        }
        if (!grant.Config.Plan.Edit)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "plan_read_only", "The plan is read-only on the roadboard.");
        }
        if (!await availability.InPlanAsync(grant.Principal, ct))
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "plan_read_only", "Only people in the plan set their days.");
        }
    }

    /// <summary>One's own column (§9.3): the device's person only, from <c>pastDays</c> back on, at most 62 days at once.</summary>
    public async Task<int> SaveCellsAsync(RoadboardAccess.Grant grant, RoadCellsRequest request, CancellationToken ct)
    {
        await EditableAsync(grant, ct);
        if (request.Cells is not { Count: > 0 and <= MaxDays })
        {
            throw ApiException.BadRequest($"1 to {MaxDays} days at once.");
        }
        var from = EditFrom(grant.Config);
        if (request.Cells.Any(c => c.Date < from))
        {
            throw ApiException.Forbidden(grant.Config.Plan.PastDays == 0
                ? "Your own column, from today on."
                : $"Your own column, from {grant.Config.Plan.PastDays} days back on.");
        }
        var me = grant.User.Id;
        return await availability.SaveCellsAsync(new AvailabilityCellsRequest(request.Cells.Select(c => new AvailabilityCellChange(me, c.Date, c.TypeId)).ToList()),
            grant.Principal, ct, from);
    }

    public async Task<AvailabilityNoteItem> AddNoteAsync(RoadboardAccess.Grant grant, AvailabilityNoteRequest request, CancellationToken ct)
    {
        await EditableAsync(grant, ct);
        return await availability.AddNoteAsync(request, grant.Principal, ct);
    }

    /// <summary>Only its author changes a note; the plan's service says so too.</summary>
    public async Task<AvailabilityNoteItem> ChangeNoteAsync(RoadboardAccess.Grant grant, Guid id, AvailabilityNoteChange request, CancellationToken ct)
    {
        await EditableAsync(grant, ct);
        return await availability.ChangeNoteAsync(id, request, grant.Principal, ct);
    }

    /// <summary>One's own notes only: the principal's <i>Availability</i> is capped at <i>View</i>, so another's is refused (§5.6).</summary>
    public async Task DeleteNoteAsync(RoadboardAccess.Grant grant, Guid id, CancellationToken ct)
    {
        await EditableAsync(grant, ct);
        await availability.DeleteNoteAsync(id, grant.Principal, ct);
    }
}
