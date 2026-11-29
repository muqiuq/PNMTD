using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Mcp;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// Who may see and fill a run (docs/checklists-plan.md §5.1, §10.1), the one rule of the run page, its files, the handover, <i>Today</i>,
/// the menu and Cookie's summary: Checklists: View sees every run and Run fills any; a run's assignee sees and fills it without any right.
/// The assignee is the run's person (<see cref="ChecklistRunEntity.AssigneeUserId"/>) or, for a run of a group, any of its members
/// (<see cref="ChecklistRunEntity.AssigneeGroupId"/>). Nothing fills a run through MCP or Cookie (§9).
/// </summary>
public static class ChecklistAccess
{
    /// <summary>The run is this user's: its person, or a member of the group it is for.</summary>
    public static async Task<bool> IsAssigneeAsync(PnmtdDbContext db, ClaimsPrincipal? user, ChecklistRunEntity run, CancellationToken ct) =>
        user?.UserId() is { } me && (run.AssigneeUserId == me
            || (run.AssigneeGroupId is { } group && await db.UserGroups.AsNoTracking().AnyAsync(m => m.GroupId == group && m.UserId == me, ct)));

    /// <summary>The runs that are one's own, as a query (<see cref="IsAssigneeAsync"/>'s rule): <i>Today</i>, the menu and Cookie's summary.</summary>
    public static IQueryable<ChecklistRunEntity> Mine(PnmtdDbContext db, IQueryable<ChecklistRunEntity> runs, Guid me) =>
        runs.Where(r => r.AssigneeUserId == me || (r.AssigneeGroupId != null && db.UserGroups.Any(m => m.GroupId == r.AssigneeGroupId && m.UserId == me)));

    /// <summary>The groups one is in, for telling one's own runs among many (<see cref="IsMine"/>).</summary>
    public static async Task<HashSet<Guid>> GroupsAsync(PnmtdDbContext db, Guid? me, CancellationToken ct) =>
        me is { } id ? (await db.UserGroups.AsNoTracking().Where(m => m.UserId == id).Select(m => m.GroupId).ToListAsync(ct)).ToHashSet() : [];

    /// <summary><see cref="IsAssigneeAsync"/> for a run already read, with one's groups (<see cref="GroupsAsync"/>).</summary>
    public static bool IsMine(ChecklistRunEntity run, Guid? me, IReadOnlySet<Guid> groups) =>
        me is { } id && (run.AssigneeUserId == id || (run.AssigneeGroupId is { } group && groups.Contains(group)));

    public static bool MaySee(ClaimsPrincipal? user, bool assignee) => user is not null && (user.Has(Area.Checklists, Level.View) || assignee);

    /// <summary>Ticking items, adding photos and completing (§5.2); a person, never an MCP token (§9).</summary>
    public static bool MayFill(ClaimsPrincipal? user, bool assignee) =>
        user is not null && !McpPrincipal.IsMcp(user) && (user.Has(Area.Checklists, Level.Run) || assignee);

    /// <summary>A run when needed, given up with a reason (§5.3): Run.</summary>
    public static bool MayCancel(ClaimsPrincipal? user, ChecklistRunEntity run) =>
        user is not null && !McpPrincipal.IsMcp(user) && user.Has(Area.Checklists, Level.Run) && run.AssignmentId is null
        && run.State is ChecklistRunState.Open or ChecklistRunState.InProgress;

    /// <summary>A completed run reopened for a mistaken tick (§5.2): Manage.</summary>
    public static bool MayReopen(ClaimsPrincipal? user, ChecklistRunEntity run) =>
        user is not null && user.Has(Area.Checklists, Level.Manage) && ChecklistRuns.IsCompleted(run.State);

    public static bool MayDelete(ClaimsPrincipal? user) => user is not null && user.Has(Area.Checklists, Level.Manage);

    /// <summary>What the run page offers the reader (§5.2): filling while it can be filled, cancelling, reopening, deleting.</summary>
    public static async Task<ChecklistRunMay> MayAsync(PnmtdDbContext db, ClaimsPrincipal? user, ChecklistRunEntity run, CancellationToken ct)
    {
        var assignee = await IsAssigneeAsync(db, user, run, ct);
        return new ChecklistRunMay(MayFill(user, assignee) && ChecklistRuns.IsFillable(run.State), MayCancel(user, run), MayReopen(user, run), MayDelete(user));
    }

    /// <summary>403 unless the user may see the run: View, or its assignee.</summary>
    public static async Task RequireSeeAsync(PnmtdDbContext db, ClaimsPrincipal? user, ChecklistRunEntity run, CancellationToken ct)
    {
        if (!MaySee(user, await IsAssigneeAsync(db, user, run, ct)))
        {
            throw Api.ApiException.MissingRight(Area.Checklists, Level.View);
        }
    }

    /// <summary>403 unless the user may fill the run: Run, or its assignee; never over MCP.</summary>
    public static async Task RequireFillAsync(PnmtdDbContext db, ClaimsPrincipal? user, ChecklistRunEntity run, CancellationToken ct)
    {
        if (!MayFill(user, await IsAssigneeAsync(db, user, run, ct)))
        {
            throw Api.ApiException.MissingRight(Area.Checklists, Level.Run);
        }
    }
}
