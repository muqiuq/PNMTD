using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Checklists;

/// <summary>
/// One step of a run's chain (docs/checklists-plan.md §6.1): the people, as what (responsible, fallback, global fallback, deputy, global
/// responsible, global deputy, member, stand-in), the group they are of, and a name for them.
/// </summary>
public sealed record ChecklistStep(IReadOnlyList<Guid> Users, string As, Guid? GroupId, string? Name);

/// <summary>
/// Who fills an assignment's runs and who is next (docs/checklists-plan.md §6.1), read once for a set of assignments: the shared
/// <see cref="PeopleChain"/> (docs/logic-plan.md §5.3) with the assignments as its whos. The first step of <see cref="Chain"/> is the run's
/// assignee; the later ones are escalated to, one at a time (§7.1); the stand-in comes last. Empty: nobody, or anyone with
/// <i>Checklists: Run</i>.
/// </summary>
public sealed class ChecklistAssignees
{
    private readonly PeopleChain people;

    private ChecklistAssignees(PeopleChain people)
    {
        this.people = people;
    }

    /// <summary>The groups' members whose weeks a plan snapshot should read (<see cref="AvailabilityPlan.ReadAsync"/>'s <c>alsoUsers</c>).</summary>
    public IEnumerable<Guid> Members => people.Members;

    public static async Task<ChecklistAssignees> LoadAsync(PnmtdDbContext db, IReadOnlyCollection<ChecklistAssignmentEntity> assignments,
        AvailabilitySettings settings, CancellationToken ct) =>
        new(await PeopleChain.LoadAsync(db, assignments.Select(WhoOf).OfType<PeopleWho>().ToList(), settings, ct));

    /// <summary>The assignment as the shared chain's who; null for <i>anyone</i>.</summary>
    public static PeopleWho? WhoOf(ChecklistAssignmentEntity a)
    {
        PeopleKind? kind = a.Assignee switch
        {
            ChecklistAssignee.DayResponsible => PeopleKind.DayResponsible,
            ChecklistAssignee.Responsibility => PeopleKind.Responsibility,
            ChecklistAssignee.Person => PeopleKind.Person,
            ChecklistAssignee.Group => PeopleKind.Group,
            _ => null,
        };
        return kind is { } k ? new PeopleWho(k, a.AssigneeId, a.StandInUserId, a.StandInGroupId) : null;
    }

    public string? NameOf(Guid user) => people.NameOf(user);

    public string? GroupName(Guid group) => people.GroupName(group);

    /// <summary>The chain for <paramref name="day"/> (§6.1), each person once, the inactive left out, the stand-in last.</summary>
    public IReadOnlyList<ChecklistStep> Chain(ChecklistAssignmentEntity a, DateOnly day, PlanSnapshot plan) =>
        WhoOf(a) is not { } who ? [] : people.Chain(who, day, plan).Select(step => new ChecklistStep(step.Users, step.As, step.GroupId,
            step.GroupId is { } g ? GroupName(g) : step.Users.Count == 1 ? NameOf(step.Users[0]) : $"{step.Users.Count} people")).ToList();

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
