using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Responsibilities;

namespace PNMTD.Availability;

/// <summary>Whom a chain starts from (docs/logic-plan.md §5.1, docs/checklists-plan.md §6.1).</summary>
public enum PeopleKind { DayResponsible, Responsibility, Person, Group }

/// <summary>
/// A who (docs/logic-plan.md §5.3): the kind, its responsibility, person or group, the stand-in (a user, or a group), and the hours.
/// <see cref="Hours"/> counts for <see cref="PeopleChain.Unavailable"/> only: the checklists' chain has no hours.
/// </summary>
public sealed record PeopleWho(PeopleKind Kind, Guid? Id = null, Guid? StandInUserId = null, Guid? StandInGroupId = null,
    NotificationHours Hours = NotificationHours.Always);

/// <summary>Where a step of a chain comes from: the plan's chain of the day, a responsibility's escalation order, a person, a group, the stand-in.</summary>
public enum PeopleSource { Plan, Responsibility, Person, Group, StandIn }

/// <summary>A step of a chain: its people, as what (responsible, fallback, global fallback, deputy, …, member, stand-in), the group they are of.</summary>
public sealed record PeopleStep(IReadOnlyList<Guid> Users, string As, Guid? GroupId, PeopleSource Source);

/// <summary>A person a chain may name: active or not, and their contact details.</summary>
public sealed record PeoplePerson(Guid Id, string Name, bool Active, string? Email, string? PushoverKey);

/// <summary>
/// The one chain of people for checklists and logic (docs/logic-plan.md §5.3, docs/checklists-plan.md §6.1): the day's responsible with the
/// plan's chain (<see cref="PlanSnapshot.ChainOn"/>: the responsible, the fallback, the global fallback user, the global fallback group's
/// members), a responsibility with its escalation order (<see cref="EscalationOrder"/>), a person, a group's members, then the stand-in.
/// Read once for a set of whos: the people's names, whether they are active and their contact details, the groups' members, the
/// responsibilities and the global responsible and deputy.
/// <list type="bullet">
/// <item><see cref="Steps"/>: every step as the who names it, whoever works and whatever their account (logic says why someone isn't there);</item>
/// <item><see cref="Chain"/>: the checklists' chain, each person once, the inactive left out, the plan's people and a group's members only when
///   they work that day (a group's on a closed day: all of them), the stand-in whatever their day;</item>
/// <item><see cref="Unavailable"/>: logic's <i>available</i> (an active account that works that day, in working hours when the who says so).</item>
/// </list>
/// </summary>
public sealed class PeopleChain
{
    private readonly Dictionary<Guid, PeoplePerson> users;
    private readonly Dictionary<Guid, (string Name, List<Guid> Members)> groups;
    private readonly Dictionary<Guid, ResponsibilityEntity> responsibilities;
    private readonly ResponsibilitySettingsEntity? global;
    private readonly AvailabilitySettings settings;

    private PeopleChain(Dictionary<Guid, PeoplePerson> users, Dictionary<Guid, (string, List<Guid>)> groups,
        Dictionary<Guid, ResponsibilityEntity> responsibilities, ResponsibilitySettingsEntity? global, AvailabilitySettings settings)
    {
        this.users = users;
        this.groups = groups;
        this.responsibilities = responsibilities;
        this.global = global;
        this.settings = settings;
    }

    public static async Task<PeopleChain> LoadAsync(PnmtdDbContext db, IReadOnlyCollection<PeopleWho> whos, AvailabilitySettings settings, CancellationToken ct)
    {
        var groupIds = whos.Where(w => w.Kind == PeopleKind.Group && w.Id != null).Select(w => w.Id!.Value)
            .Concat(whos.Where(w => w.StandInGroupId != null).Select(w => w.StandInGroupId!.Value))
            .Concat(settings.GlobalFallbackGroupId is { } g ? [g] : []).Distinct().ToList();
        var groupNames = await db.Groups.AsNoTracking().Where(x => groupIds.Contains(x.Id)).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
        var members = (await db.UserGroups.AsNoTracking().Where(m => groupIds.Contains(m.GroupId)).Select(m => new { m.GroupId, m.UserId }).ToListAsync(ct))
            .ToLookup(m => m.GroupId, m => m.UserId);
        var responsibilityIds = whos.Where(w => w.Kind == PeopleKind.Responsibility && w.Id != null).Select(w => w.Id!.Value).Distinct().ToList();
        var responsibilities = await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var global = responsibilityIds.Count > 0 ? await db.ResponsibilitySettings.AsNoTracking().FirstOrDefaultAsync(ct) : null;
        // Everyone: the plan's people come and go with the days, and names are cheap.
        var users = await db.Users.AsNoTracking().Select(u => new PeoplePerson(u.Id, u.DisplayName, u.IsActive, u.Email, u.PushoverKey))
            .ToDictionaryAsync(u => u.Id, ct);
        return new PeopleChain(users, groupNames.ToDictionary(x => x.Id, x => (x.Name, members[x.Id].ToList())), responsibilities, global, settings);
    }

    /// <summary>The groups' members whose weeks a plan snapshot should read (<see cref="AvailabilityPlan.ReadAsync"/>'s <c>alsoUsers</c>).</summary>
    public IEnumerable<Guid> Members => groups.Values.SelectMany(g => g.Members).Distinct();

    /// <summary>Everyone the whos may name, for a snapshot that judges whether they work: the members, the persons, the responsibilities' people.</summary>
    public IEnumerable<Guid> People(IEnumerable<PeopleWho> whos) => Members
        .Concat(whos.SelectMany(w => new[] { w.Kind == PeopleKind.Person ? w.Id : null, w.StandInUserId }).OfType<Guid>())
        .Concat(responsibilities.Values.SelectMany(r => new[] { r.ResponsibleId, r.DeputyId }).OfType<Guid>())
        .Concat(new[] { global?.GlobalResponsibleId, global?.GlobalDeputyId, settings.GlobalFallbackUserId }.OfType<Guid>())
        .Distinct();

    public PeoplePerson? Person(Guid user) => users.GetValueOrDefault(user);

    public string? NameOf(Guid user) => users.TryGetValue(user, out var u) ? u.Name : null;

    public string? GroupName(Guid group) => groups.TryGetValue(group, out var g) ? g.Name : null;

    public string? ResponsibilityName(Guid responsibility) => responsibilities.TryGetValue(responsibility, out var r) ? r.Name : null;

    public bool Active(Guid user) => users.TryGetValue(user, out var u) && u.Active;

    /// <summary>Why the who's own reference is gone (a responsibility, person or group deleted); null when it is there.</summary>
    public string? Missing(PeopleWho who) => who.Kind switch
    {
        PeopleKind.Responsibility when who.Id is not { } r || !responsibilities.ContainsKey(r) => "the responsibility was removed",
        PeopleKind.Person when who.Id is not { } p || !users.ContainsKey(p) => "the person was removed",
        PeopleKind.Group when who.Id is not { } g || !groups.ContainsKey(g) => "the group was removed",
        _ => null,
    };

    /// <summary>
    /// Every step of the who's chain on <paramref name="day"/>, as it names people, the stand-in last: whoever works, active or not. The
    /// first is always the who's own (the day's responsible, a responsibility's responsible), empty when none is set. Within the plan's
    /// steps and the escalation order each person counts once, at their first place.
    /// </summary>
    public IReadOnlyList<PeopleStep> Steps(PeopleWho who, DateOnly day, PlanSnapshot plan)
    {
        var steps = new List<PeopleStep>();
        switch (who.Kind)
        {
            case PeopleKind.DayResponsible:
            {
                // The plan's chain (PlanSnapshot.ChainOn), before it leaves out whoever doesn't work.
                var row = plan.Row(day);
                var s = plan.Settings;
                steps.Add(new PeopleStep(row?.ResponsibleId is { } r ? [r] : [], "responsible", null, PeopleSource.Plan));
                if (row?.FallbackId is { } f)
                {
                    steps.Add(new PeopleStep([f], "fallback", null, PeopleSource.Plan));
                }
                if (s.GlobalFallbackUserId is { } u)
                {
                    steps.Add(new PeopleStep([u], "global fallback", null, PeopleSource.Plan));
                }
                if (s.GlobalFallbackGroupId is { } g)
                {
                    steps.Add(new PeopleStep(plan.MembersOf(g), "global fallback", g, PeopleSource.Plan));
                }
                break;
            }
            case PeopleKind.Responsibility when who.Id is { } rid && responsibilities.TryGetValue(rid, out var r):
            {
                var order = EscalationOrder.Of(Listed(r.ResponsibleId), Listed(r.DeputyId), Listed(global?.GlobalResponsibleId), Listed(global?.GlobalDeputyId));
                if (order.Count == 0 || order[0].Role != ResponsibilityRole.Responsible)
                {
                    steps.Add(new PeopleStep([], "responsible", null, PeopleSource.Responsibility));
                }
                steps.AddRange(order.Select(step => new PeopleStep([step.Person.Id], Role(step.Role), null, PeopleSource.Responsibility)));
                break;
            }
            case PeopleKind.Person when who.Id is { } person:
                steps.Add(new PeopleStep([person], "person", null, PeopleSource.Person));
                break;
            case PeopleKind.Group when who.Id is { } gid && groups.TryGetValue(gid, out var members):
                steps.Add(new PeopleStep(members.Members, "member", gid, PeopleSource.Group));
                break;
        }
        if (who.StandInUserId is { } standIn)
        {
            steps.Add(new PeopleStep([standIn], "stand-in", null, PeopleSource.StandIn));
        }
        else if (who.StandInGroupId is { } standInGroup && groups.TryGetValue(standInGroup, out var standIns))
        {
            steps.Add(new PeopleStep(standIns.Members, "stand-in", standInGroup, PeopleSource.StandIn));
        }
        return steps;
    }

    /// <summary>
    /// The checklists' chain on <paramref name="day"/> (docs/checklists-plan.md §6.1): each person once, the inactive left out, the plan's
    /// people only who works that day (nobody on a closed day), a group's members who work (on a closed day all of them), a responsibility's
    /// escalation order, a person and the stand-in whatever their day; empty steps left out.
    /// </summary>
    public IReadOnlyList<PeopleStep> Chain(PeopleWho who, DateOnly day, PlanSnapshot plan)
    {
        var chain = new List<PeopleStep>();
        var seen = new HashSet<Guid>();
        foreach (var step in Steps(who, day, plan))
        {
            var people = step.Users.Where(p => step.Source switch
            {
                PeopleSource.Plan => plan.Works(p, day),
                PeopleSource.Group => plan.Closed(day) || plan.Works(p, day),
                _ => true,
            } && Active(p) && seen.Add(p)).ToList();
            if (people.Count > 0)
            {
                chain.Add(step with { Users = people });
            }
        }
        return chain;
    }

    /// <summary>
    /// Why a person of a step isn't available at <paramref name="utc"/> (docs/logic-plan.md, <i>Words</i>; null when they are): removed,
    /// deactivated, a closed day, outside working hours (when the who says <i>working hours only</i>), off today. The stand-in counts
    /// whatever their day. What a channel needs (a Pushover key) is the caller's.
    /// </summary>
    public string? Unavailable(PeopleStep step, Guid user, PeopleWho who, DateTime utc, PlanSnapshot plan)
    {
        if (!users.TryGetValue(user, out var person))
        {
            return "removed";
        }
        if (!person.Active)
        {
            return "deactivated";
        }
        if (step.Source == PeopleSource.StandIn)
        {
            return null;
        }
        var day = DateOnly.FromDateTime(Clock.ToLocal(utc));
        if (plan.Closed(day))
        {
            return "a closed day";
        }
        if (who.Hours == NotificationHours.WorkingHours && !plan.Calendar.IsWorking(utc))
        {
            return "outside working hours";
        }
        return plan.Works(user, day) ? null : "off today";
    }

    /// <summary>A person for the escalation order as they are listed, active or not: <see cref="Chain"/> leaves the inactive out, logic names them.</summary>
    private ResponsibilityPerson? Listed(Guid? id) =>
        id is { } u && users.TryGetValue(u, out var p) ? new ResponsibilityPerson(u, p.Name, true) : null;

    public static string Role(ResponsibilityRole role) => role switch
    {
        ResponsibilityRole.Responsible => "responsible",
        ResponsibilityRole.Deputy => "deputy",
        ResponsibilityRole.GlobalResponsible => "global responsible",
        _ => "global deputy",
    };
}
