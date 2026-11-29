using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Notifications;

namespace PNMTD.Logics;

/// <summary>A person of a step now: available or not, why not ("off today", "no Pushover key"), and where the channel reaches them.</summary>
public sealed record LogicPersonNow(Guid Id, string Name, bool Available, string? Why, string? Recipient);

/// <summary>A step of a who's chain now (§5.1): as what, the group it is of, its people; <see cref="Empty"/> says why it has none.</summary>
public sealed record LogicStepNow(string As, Guid? GroupId, string? GroupName, bool StandIn, IReadOnlyList<LogicPersonNow> People, string? Empty)
{
    public bool Reachable => People.Any(p => p.Available);

    public IReadOnlyList<LogicPersonNow> Available => People.Where(p => p.Available).ToList();
}

/// <summary>
/// A who's chain now, for a channel (§5): the steps the action may reach in order (with <i>fallbacks</i> off only the first, and no
/// stand-in), why the who's own reference is gone (<see cref="Missing"/>), and whether a stand-in closes it.
/// </summary>
public sealed record LogicChainNow(LogicWho Who, LogicActionKind Channel, IReadOnlyList<LogicStepNow> Steps, string? Missing)
{
    public bool HasStandIn => Steps.Count > 0 && Steps[^1].StandIn;
}

/// <summary>The step an action reaches: its index in the chain and the people it reaches there (those available, not told yet).</summary>
public sealed record LogicReach(int Index, LogicStepNow Step, IReadOnlyList<LogicPersonNow> People);

/// <summary>
/// Who an action reaches (docs/logic-plan.md §5), and today's chain for the editor (§8.2), on the shared <see cref="PeopleChain"/>.
/// <list type="bullet">
/// <item><b>Available</b> (the plan's <i>Words</i>, D4): an active account, working that day by the plan, with the channel's detail (a
///   Pushover key for Pushover, an e-mail address for e-mail); with <i>working hours only</i>, outside them the plan's people aren't.</item>
/// <item><b>Fallbacks on:</b> the chain's first step with somebody available, all of a step's available people (a group, the global fallback
///   group), then the stand-in whatever their day. <b>Off:</b> the first step only, no stand-in (D3).</item>
/// <item><b>Escalation</b> (§4.5): the chain resolved again, the next step after the last one told.</item>
/// </list>
/// Each person who isn't available has a why. Resolved when the action runs (§5.2): a change of the plan during the night counts.
/// </summary>
public sealed class LogicPeople(IDbContextFactory<PnmtdDbContext> dbs, AvailabilityPlan plan)
{
    /// <summary>The who's chain at <paramref name="utc"/> for the channel (<see cref="LogicActionKind.Pushover"/>, <see cref="LogicActionKind.Email"/>; anything else needs no detail).</summary>
    public async Task<LogicChainNow> ChainAsync(LogicWho who, LogicActionKind channel, DateTime utc, CancellationToken ct)
    {
        if (who.Kind == LogicWhoKind.Same)
        {
            return new LogicChainNow(who, channel, [], null);
        }
        var shared = Shared(who);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var settings = await plan.SettingsAsync(ct);
        var chain = await PeopleChain.LoadAsync(db, [shared], settings, ct);
        var day = DateOnly.FromDateTime(Clock.ToLocal(utc));
        var snapshot = await plan.DayAsync(day, ct, chain.People([shared]));
        var steps = new List<LogicStepNow>();
        var seen = new HashSet<Guid>();
        foreach (var step in chain.Steps(shared, day, snapshot))
        {
            if (step.Source == PeopleSource.StandIn && !who.Fallbacks)
            {
                // D3: without the fallbacks, no stand-in either.
                continue;
            }
            var people = new List<LogicPersonNow>();
            foreach (var user in step.Users)
            {
                // Each person once, at their first place; the stand-in is theirs whatever came before.
                if (step.Source != PeopleSource.StandIn && !seen.Add(user))
                {
                    continue;
                }
                var person = chain.Person(user);
                if (person is null || (step.GroupId is not null && !person.Active))
                {
                    // A removed user, a group's deactivated member: not part of it any more.
                    continue;
                }
                var why = chain.Unavailable(step, user, shared, utc, snapshot);
                var recipient = Recipient(person, channel);
                if (why is null && recipient is null)
                {
                    why = channel == LogicActionKind.Pushover ? "no Pushover key" : "no e-mail address";
                }
                people.Add(new LogicPersonNow(user, person.Name, why is null, why, why is null ? recipient : null));
            }
            var groupName = step.GroupId is { } g ? chain.GroupName(g) : null;
            steps.Add(new LogicStepNow(step.As, step.GroupId, groupName, step.Source == PeopleSource.StandIn, people,
                people.Count > 0 ? null : EmptyWhy(step, groupName, snapshot.Closed(day))));
            if (!who.Fallbacks)
            {
                // D3: the first step only.
                break;
            }
        }
        return new LogicChainNow(who, channel, steps, chain.Missing(shared));
    }

    /// <summary>
    /// The step the action reaches: the first with somebody available, or for an escalation (§4.5) the first after the last step
    /// <paramref name="told"/> reached (<see cref="After"/>), and of it those not told yet; null when there is none.
    /// </summary>
    public static LogicReach? Reach(LogicChainNow chain, IReadOnlyCollection<LogicDelivery>? told = null)
    {
        var ids = told?.Select(d => d.UserId).OfType<Guid>().ToHashSet() ?? [];
        for (var i = After(chain, told); i < chain.Steps.Count; i++)
        {
            var people = chain.Steps[i].Available.Where(p => !ids.Contains(p.Id)).ToList();
            if (people.Count > 0)
            {
                return new LogicReach(i, chain.Steps[i], people);
            }
        }
        return null;
    }

    /// <summary>
    /// Where an escalation goes on (§4.5): after the last step of the chain, resolved again, that has someone told in it; the stand-in counts
    /// only when someone was told as the stand-in (they may be in the chain too). 0 when nobody was told.
    /// </summary>
    public static int After(LogicChainNow chain, IReadOnlyCollection<LogicDelivery>? told)
    {
        if (told is not { Count: > 0 })
        {
            return 0;
        }
        var ids = told.Select(d => d.UserId).OfType<Guid>().ToHashSet();
        var standIn = told.Any(d => d.As == "stand-in");
        return chain.Steps.ToList().FindLastIndex(s => (!s.StandIn || standIn) && s.People.Any(p => ids.Contains(p.Id))) + 1;
    }

    /// <summary>Why the steps from <paramref name="from"/> up to <paramref name="to"/> (not included) reached nobody: "Anna Muster is off today".</summary>
    public static IReadOnlyList<string> Passed(LogicChainNow chain, int from, int to)
    {
        var reasons = new List<string>();
        for (var i = Math.Max(0, from); i < Math.Min(to, chain.Steps.Count); i++)
        {
            var step = chain.Steps[i];
            if (step.People.Count == 0)
            {
                reasons.Add(step.Empty ?? $"no {step.As}");
                continue;
            }
            // One reason for the whole step when it is the day's ("a closed day", "outside working hours").
            var whys = step.People.Where(p => !p.Available).Select(p => p.Why).Distinct().ToList();
            if (whys is [("a closed day" or "outside working hours") and var common] && step.People.All(p => !p.Available))
            {
                reasons.Add(common!);
                continue;
            }
            reasons.AddRange(step.People.Where(p => !p.Available).Select(Sentence));
        }
        return reasons.Distinct().ToList();
    }

    /// <summary>Why nobody: the steps passed over, and the stand-in's absence or <i>fallbacks</i> off.</summary>
    public static string Nobody(LogicChainNow chain)
    {
        if (chain.Missing is { } missing)
        {
            return missing;
        }
        var reasons = Passed(chain, 0, chain.Steps.Count).ToList();
        if (!chain.Who.Fallbacks)
        {
            return $"{Join(reasons, "nobody is set")} (fallbacks off)";
        }
        if (!chain.HasStandIn)
        {
            reasons.Add("no stand-in");
        }
        return Join(reasons, "nobody is set");
    }

    /// <summary>"Anna Muster is off today", "Ben Keller has no Pushover key".</summary>
    public static string Sentence(LogicPersonNow p) => p.Why switch
    {
        null => p.Name,
        "off today" or "deactivated" => $"{p.Name} is {p.Why}",
        var w when w.StartsWith("no ", StringComparison.Ordinal) => $"{p.Name} has {w}",
        var w => $"{p.Name}: {w}",
    };

    /// <summary>As what a step reaches people, in a sentence: "the day's responsible", "fallback", "stand-in".</summary>
    public static string Label(LogicWho who, LogicStepNow step) =>
        who.Kind == LogicWhoKind.DayResponsible && step.As == "responsible" && !step.StandIn ? "the day's responsible" : step.As;

    /// <summary>"Anna Muster", "Ben Keller, Cleo Imhof", "Ben Keller, Cleo Imhof and 3 more".</summary>
    public static string Names(IEnumerable<LogicPersonNow> people)
    {
        var names = people.Select(p => p.Name).ToList();
        return names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(2))} and {names.Count - 2} more";
    }

    /// <summary>"Pushover", "e-mail"; null for a channel that needs no contact detail.</summary>
    public static string? ChannelName(LogicActionKind channel) => channel switch
    {
        LogicActionKind.Pushover => "Pushover",
        LogicActionKind.Email => "e-mail",
        _ => null,
    };

    /// <summary>
    /// Today's chain for the editor (§8.2), resolved as the action would be: the steps in order (those after the first only with
    /// <i>fallbacks</i> on), the one reached now, <i>"Anna Muster (the day's responsible), Pushover ✓"</i>, and what comes if not.
    /// </summary>
    public async Task<LogicWhoPreview> PreviewAsync(LogicWhoRequest request, CancellationToken ct)
    {
        var who = request.Who ?? new LogicWho();
        if (who.Kind == LogicWhoKind.Same)
        {
            return new LogicWhoPreview([], "The people the run reaches", null);
        }
        var chain = await ChainAsync(who, request.Channel, Clock.UtcNow, ct);
        var reach = Reach(chain);
        var steps = chain.Steps.Select((s, i) => new LogicWhoStep(s.As,
            s.People.Select(p => new LogicWhoPerson(p.Id, p.Name, p.Available, p.Why)).ToList(), reach?.Index == i)).ToList();
        if (reach is null)
        {
            return new LogicWhoPreview(steps, $"Nobody: {Nobody(chain)}", null);
        }
        var channel = ChannelName(request.Channel);
        var now = $"{Who(chain, reach.Step, reach.People)}{(channel is null ? " ✓" : $", {channel} ✓")}";
        var passed = Passed(chain, 0, reach.Index);
        if (passed.Count > 0)
        {
            now += $" ({string.Join("; ", passed)})";
        }
        var next = chain.Steps.Skip(reach.Index + 1).Where(s => s.Reachable).Select(s => Who(chain, s, s.Available, count: true)).ToList();
        var ifNot = next.Count == 0 ? "If not: nobody" : $"If not: {string.Join(", then ", next)}";
        return new LogicWhoPreview(steps, now, ifNot);
    }

    /// <summary>"Anna Muster (the day's responsible)", "IT group: Ben Keller, Cleo Imhof (global fallback)", "IT group (global fallback, 3 available)".</summary>
    public static string Who(LogicChainNow chain, LogicStepNow step, IReadOnlyList<LogicPersonNow> people, bool count = false)
    {
        var label = Label(chain.Who, step);
        if (step.GroupId is not null)
        {
            var group = step.GroupName ?? "a group";
            return count ? $"{group} ({label}, {people.Count} available)" : $"{group}: {Names(people)} ({label})";
        }
        return chain.Who.Kind == LogicWhoKind.Person && step.As == "person" ? Names(people) : $"{Names(people)} ({label})";
    }

    /// <summary>The logic's who as the shared chain's.</summary>
    public static PeopleWho Shared(LogicWho who) => new(who.Kind switch
    {
        LogicWhoKind.Responsibility => PeopleKind.Responsibility,
        LogicWhoKind.Person => PeopleKind.Person,
        LogicWhoKind.Group => PeopleKind.Group,
        _ => PeopleKind.DayResponsible,
    }, who.Id, who.StandInUserId, who.StandInGroupId, who.Hours);

    /// <summary>Where the channel reaches a person, as <see cref="NotificationService"/> takes it; "" for a channel that needs no detail, null when they have none.</summary>
    public static string? Recipient(PeoplePerson person, LogicActionKind channel) => channel switch
    {
        LogicActionKind.Pushover => string.IsNullOrWhiteSpace(person.PushoverKey) ? null : PushoverNotification.Prefix + person.PushoverKey.Trim(),
        LogicActionKind.Email => string.IsNullOrWhiteSpace(person.Email) ? null : person.Email.Trim(),
        _ => "",
    };

    /// <summary>A recipient as a run keeps and shows it: a Pushover key or a webhook's path can carry secrets (<see cref="Services.Domain.NotificationProviders.Mask"/>).</summary>
    public static string Shown(string recipient) =>
        Services.Domain.NotificationProviders.Match(recipient) is { } provider ? Services.Domain.NotificationProviders.Mask(recipient, provider) : recipient;

    private static string EmptyWhy(PeopleStep step, string? groupName, bool closed) => step.Source switch
    {
        PeopleSource.Plan when step.As == "responsible" => closed ? "a closed day" : "no responsible is set for the day",
        PeopleSource.Responsibility when step.As == "responsible" => "the responsibility has no responsible",
        PeopleSource.Person => "the person was removed",
        PeopleSource.Group or PeopleSource.Plan or PeopleSource.StandIn when step.GroupId is not null => $"{groupName ?? "the group"} has no active member",
        PeopleSource.StandIn => "the stand-in was removed",
        _ => $"no {step.As}",
    };

    private static string Join(IReadOnlyList<string> reasons, string none) => reasons.Count == 0 ? none : string.Join(", ", reasons);
}
