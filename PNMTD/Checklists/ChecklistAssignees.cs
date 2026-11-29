using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Responsibilities;

namespace PNMTD.Checklists;

/// <summary>
/// One step of a run's chain (docs/checklists-plan.md §6.1): the people, as what (responsible, fallback, global fallback, deputy, global
/// responsible, global deputy, member, stand-in), the group they are of, and a name for them.
/// </summary>
public sealed record ChecklistStep(IReadOnlyList<Guid> Users, string As, Guid? GroupId, string? Name);

/// <summary>
/// Who fills an assignment's runs and who is next (docs/checklists-plan.md §6.1), read once for a set of assignments: the people's names
/// and whether they are active, the groups' members, the responsibilities and the global responsible and deputy. The first step of
/// <see cref="Chain"/> is the run's assignee; the later ones are escalated to, one at a time (§7.1); the stand-in comes last. Empty:
/// nobody, or anyone with <i>Checklists: Run</i>.
/// </summary>
public sealed class ChecklistAssignees
{
    private readonly Dictionary<Guid, (string Name, bool Active)> users;
    private readonly Dictionary<Guid, (string Name, List<Guid> Members)> groups;
    private readonly Dictionary<Guid, ResponsibilityEntity> responsibilities;
    private readonly ResponsibilitySettingsEntity? global;
    private readonly AvailabilitySettings settings;

    private ChecklistAssignees(Dictionary<Guid, (string, bool)> users, Dictionary<Guid, (string, List<Guid>)> groups,
        Dictionary<Guid, ResponsibilityEntity> responsibilities, ResponsibilitySettingsEntity? global, AvailabilitySettings settings)
    {
        this.users = users;
        this.groups = groups;
        this.responsibilities = responsibilities;
        this.global = global;
        this.settings = settings;
    }

    /// <summary>The groups' members whose weeks a plan snapshot should read (<see cref="AvailabilityPlan.ReadAsync"/>'s <c>alsoUsers</c>).</summary>
    public IEnumerable<Guid> Members => groups.Values.SelectMany(g => g.Members).Distinct();

    public static async Task<ChecklistAssignees> LoadAsync(PnmtdDbContext db, IReadOnlyCollection<ChecklistAssignmentEntity> assignments,
        AvailabilitySettings settings, CancellationToken ct)
    {
        var groupIds = assignments.Where(a => a.Assignee == ChecklistAssignee.Group && a.AssigneeId != null).Select(a => a.AssigneeId!.Value)
            .Concat(assignments.Where(a => a.StandInGroupId != null).Select(a => a.StandInGroupId!.Value))
            .Concat(settings.GlobalFallbackGroupId is { } g ? [g] : []).Distinct().ToList();
        var groupNames = await db.Groups.AsNoTracking().Where(x => groupIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        var members = (await db.UserGroups.AsNoTracking().Where(m => groupIds.Contains(m.GroupId)).Select(m => new { m.GroupId, m.UserId }).ToListAsync(ct))
            .ToLookup(m => m.GroupId, m => m.UserId);
        var responsibilityIds = assignments.Where(a => a.Assignee == ChecklistAssignee.Responsibility && a.AssigneeId != null).Select(a => a.AssigneeId!.Value)
            .Distinct().ToList();
        var responsibilities = await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var global = responsibilityIds.Count > 0 ? await db.ResponsibilitySettings.AsNoTracking().FirstOrDefaultAsync(ct) : null;
        // Everyone: the plan's people come and go with the days, and names are cheap.
        var users = await db.Users.AsNoTracking().Select(u => new { u.Id, u.DisplayName, u.IsActive }).ToDictionaryAsync(u => u.Id, u => (u.DisplayName, u.IsActive), ct);
        return new ChecklistAssignees(users, groupNames.ToDictionary(x => x.Id, x => (x.Name, members[x.Id].ToList())), responsibilities, global, settings);
    }

    public string? NameOf(Guid user) => users.TryGetValue(user, out var u) ? u.Name : null;

    public string? GroupName(Guid group) => groups.TryGetValue(group, out var g) ? g.Name : null;

    private bool Active(Guid user) => users.TryGetValue(user, out var u) && u.Active;

    /// <summary>The chain for <paramref name="day"/> (§6.1), each person once, the inactive left out, the stand-in last.</summary>
    public IReadOnlyList<ChecklistStep> Chain(ChecklistAssignmentEntity a, DateOnly day, PlanSnapshot plan)
    {
        var steps = new List<ChecklistStep>();
        var seen = new HashSet<Guid>();
        void Add(IEnumerable<Guid> people, string As, Guid? group = null)
        {
            var who = people.Where(p => Active(p) && seen.Add(p)).ToList();
            if (who.Count > 0)
            {
                var name = group is { } g ? GroupName(g) : who.Count == 1 ? NameOf(who[0]) : $"{who.Count} people";
                steps.Add(new ChecklistStep(who, As, group, name));
            }
        }
        switch (a.Assignee)
        {
            case ChecklistAssignee.DayResponsible:
                // The plan's chain (§6.1): only who works that day; nobody on a closed day.
                foreach (var step in plan.ChainOn(day))
                {
                    var group = step.As == "global fallback" && settings.GlobalFallbackGroupId is { } g
                        && !(settings.GlobalFallbackUserId is { } u && step.UserIds is [var only] && only == u) ? g : (Guid?)null;
                    Add(step.UserIds, step.As, group);
                }
                break;
            case ChecklistAssignee.Responsibility when a.AssigneeId is { } rid && responsibilities.TryGetValue(rid, out var r):
                foreach (var step in EscalationOrder.Of(Person(r.ResponsibleId), Person(r.DeputyId), Person(global?.GlobalResponsibleId),
                    Person(global?.GlobalDeputyId)))
                {
                    Add([step.Person.Id], Role(step.Role));
                }
                break;
            case ChecklistAssignee.Person when a.AssigneeId is { } person:
                Add([person], "person");
                break;
            case ChecklistAssignee.Group when a.AssigneeId is { } gid && groups.TryGetValue(gid, out var members):
                // Any member who works that day; on a closed day (also on closed days) any member.
                Add(plan.Closed(day) ? members.Members : members.Members.Where(m => plan.Works(m, day)), "member", gid);
                break;
            case ChecklistAssignee.Anyone:
                return [];
        }
        if (a.StandInUserId is { } standIn)
        {
            Add([standIn], "stand-in");
        }
        else if (a.StandInGroupId is { } standInGroup && groups.TryGetValue(standInGroup, out var standIns))
        {
            Add(standIns.Members, "stand-in", standInGroup);
        }
        return steps;
    }

    private ResponsibilityPerson? Person(Guid? id) =>
        id is { } u && users.TryGetValue(u, out var p) ? new ResponsibilityPerson(u, p.Name, p.Active) : null;

    private static string Role(ResponsibilityRole role) => role switch
    {
        ResponsibilityRole.Responsible => "responsible",
        ResponsibilityRole.Deputy => "deputy",
        ResponsibilityRole.GlobalResponsible => "global responsible",
        _ => "global deputy",
    };

    /// <summary>The run's assignee from the chain's first step (§6.1); nobody when it is empty (anyone with <i>Run</i> may fill it).</summary>
    public static void Assign(ChecklistRunEntity run, IReadOnlyList<ChecklistStep> chain, ChecklistAssignee kind)
    {
        if (chain.Count == 0)
        {
            run.AssigneeUserId = null;
            run.AssigneeGroupId = null;
            run.AssigneeName = null;
            run.AssigneeAs = kind == ChecklistAssignee.Anyone ? null : "nobody";
            return;
        }
        var first = chain[0];
        run.AssigneeUserId = first.Users.Count == 1 ? first.Users[0] : null;
        run.AssigneeGroupId = first.GroupId;
        run.AssigneeName = first.Name is { } n ? Cut(n, 200) : null;
        run.AssigneeAs = kind == ChecklistAssignee.Person && first.As == "person" ? null : first.As;
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    /// <summary>The chain as the API shows it: the first step's name, as what, and its people.</summary>
    public ChecklistWhoItem Who(IReadOnlyList<ChecklistStep> chain, ChecklistAssignee kind) => chain.Count == 0
        ? new ChecklistWhoItem(null, kind == ChecklistAssignee.Anyone ? "anyone" : "nobody", [])
        : new ChecklistWhoItem(chain[0].Name, chain[0].As, chain[0].Users.Select(u => new Ref(u, NameOf(u) ?? "?")).ToList());
}
