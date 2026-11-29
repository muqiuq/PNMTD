using Microsoft.EntityFrameworkCore;
using PNMTD.Availability;
using PNMTD.Notifications;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

public sealed partial class LogicActionRunner
{
    /// <summary>One message to send: to whom (a person, or an address), where, and as what.</summary>
    private sealed record Target(Guid? UserId, string Name, string Recipient, string? As, string Because);

    /// <summary>
    /// Pushover or e-mail to people (§4.3, §5): resolved through <see cref="LogicPeople"/> now, or for <i>the same people</i> (end actions)
    /// the run's Ok deliveries, at their contact details of now; with <paramref name="told"/>, the escalation's next step (§4.5). Each
    /// delivery through <see cref="NotificationService.SendAsync"/> as the notification task sends, simulated with
    /// <c>Development:DoNotSendNotifications</c>. Done when every delivery went; Failed when one didn't; Nobody with why; Skipped for a
    /// who whose responsibility, person or group is gone, an escalation with no further step, and <i>the same people</i> when the run
    /// reached nobody.
    /// </summary>
    private async Task<LogicStepResult> PeopleAsync(LogicActionContext c, LogicAction action, int index, bool end, IReadOnlyList<LogicStepResult> start,
        int step, IReadOnlyList<LogicDelivery>? told, CancellationToken ct)
    {
        var channel = Channel(action);
        var label = step > 0 ? $"{channel}, escalation {step}" : channel;
        var who = action.Who ?? new LogicWho();
        List<Target> targets;
        string summary;
        if (who.Kind == LogicWhoKind.Same)
        {
            if (!end)
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"{label}: the same people is for end actions only.", step);
            }
            var (same, notes) = await SameAsync(action.Kind, start, ct);
            if (same is null)
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"{label}: the run reached nobody to tell.", step);
            }
            if (same.Count == 0)
            {
                return Result(index, action, LogicStepOutcome.Nobody, $"{label}: nobody: {string.Join(", ", notes)}", step);
            }
            targets = same;
            summary = $"{string.Join(", ", same.Select(t => t.Name))} (the same people{(notes.Count > 0 ? $"; {string.Join(", ", notes)}" : "")})";
        }
        else
        {
            var chain = await people.ChainAsync(who, action.Kind, c.UtcNow, ct);
            if (chain.Missing is { } missing)
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"{label}: {missing}.", step);
            }
            var reach = LogicPeople.Reach(chain, told);
            if (reach is null)
            {
                if (told is not null)
                {
                    var left = LogicPeople.Passed(chain, LogicPeople.After(chain, told), chain.Steps.Count);
                    return Result(index, action, LogicStepOutcome.Skipped,
                        $"{label}: the chain has no further step{(left.Count > 0 ? $" ({string.Join(", ", left)})" : "")}.", step);
                }
                return Result(index, action, LogicStepOutcome.Nobody, $"{label}: nobody: {LogicPeople.Nobody(chain)}", step);
            }
            var stepLabel = LogicPeople.Label(who, reach.Step);
            var because = Because(chain, reach.Step, step);
            targets = reach.People.Select(p => new Target(p.Id, p.Name, p.Recipient!, reach.Step.As, because)).ToList();
            var passed = LogicPeople.Passed(chain, LogicPeople.After(chain, told), reach.Index);
            var named = reach.Step.GroupId is not null ? $"{reach.Step.GroupName ?? "a group"}: {LogicPeople.Names(reach.People)}" : LogicPeople.Names(reach.People);
            var plain = who.Kind == LogicWhoKind.Person && reach.Step.As == "person";
            summary = passed.Count > 0 ? $"{named} ({stepLabel}: {string.Join(", ", passed)})"
                : plain ? named : $"{named} ({stepLabel})";
        }
        var (deliveries, failures) = await SendAsync(c, action, end, targets, ct);
        var simulated = Simulate ? " (simulated)" : "";
        var detail = $"{label}: {summary}{simulated}" + (failures.Count > 0 ? $"; failed: {string.Join("; ", failures)}" : "");
        return Result(index, action, failures.Count > 0 ? LogicStepOutcome.Failed : LogicStepOutcome.Done, detail, step) with { Deliveries = deliveries };
    }

    /// <summary>
    /// <i>The same people</i> (§4.4): whoever the run's Pushover and e-mail actions reached, once each, at their contact details for this
    /// channel now, not resolved again. Null when the run reached nobody; empty, with notes, when none of them can be reached now.
    /// </summary>
    private async Task<(List<Target>? Targets, List<string> Notes)> SameAsync(LogicActionKind kind, IReadOnlyList<LogicStepResult> start, CancellationToken ct)
    {
        var reached = start.Where(r => r.Kind is LogicActionKind.Pushover or LogicActionKind.Email).SelectMany(r => r.Deliveries)
            .Where(d => d.Ok && d.UserId is not null).GroupBy(d => d.UserId!.Value).Select(g => g.First()).ToList();
        if (reached.Count == 0)
        {
            return (null, []);
        }
        var ids = reached.Select(d => d.UserId!.Value).ToList();
        await using var db = await dbs.CreateDbContextAsync(ct);
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new PeoplePerson(u.Id, u.DisplayName, u.IsActive, u.Email, u.PushoverKey)).ToDictionaryAsync(u => u.Id, ct);
        var targets = new List<Target>();
        var notes = new List<string>();
        foreach (var d in reached)
        {
            if (!users.TryGetValue(d.UserId!.Value, out var person))
            {
                notes.Add($"{d.Person} was removed");
                continue;
            }
            if (!person.Active)
            {
                notes.Add($"{person.Name} is deactivated");
                continue;
            }
            if (LogicPeople.Recipient(person, kind) is not { Length: > 0 } recipient)
            {
                notes.Add($"{person.Name} has {(kind == LogicActionKind.Pushover ? "no Pushover key" : "no e-mail address")}");
                continue;
            }
            targets.Add(new Target(person.Id, person.Name, recipient, d.As, "to you: you were told when it started"));
        }
        return (targets, notes);
    }

    /// <summary>"to you as the day's responsible", "to you as a member of IT group (global fallback)": the e-mail's last line (§4.3).</summary>
    private static string Because(LogicChainNow chain, LogicStepNow step, int escalation)
    {
        var label = LogicPeople.Label(chain.Who, step);
        var text = chain.Who.Kind == LogicWhoKind.Person && step.As == "person" ? "to you"
            : step.GroupId is not null ? $"to you as a member of {step.GroupName ?? "a group"}{(step.As is "member" ? "" : $" ({label})")}"
            : $"to you as {(label.StartsWith("the ", StringComparison.Ordinal) ? label : "the " + label)}";
        return escalation > 0 ? $"{text}, next in line (escalation {escalation})" : text;
    }

    /// <summary>The deliveries, each through the notification service: what went, and what failed and why.</summary>
    private async Task<(List<LogicDelivery> Deliveries, List<string> Failures)> SendAsync(LogicActionContext c, LogicAction action, bool end,
        IReadOnlyList<Target> targets, CancellationToken ct)
    {
        var channel = LogicPeople.ChannelName(action.Kind) ?? "Pushover";
        var title = Title(c, action, end, LogicTextTarget.Person, MaxPushTitle);
        var text = Text(c, action, end, LogicTextTarget.Person, action.Kind == LogicActionKind.Pushover ? MaxPushText : MaxMailText);
        var priority = await PriorityAsync(action, ct);
        var simulate = Simulate;
        var deliveries = new List<LogicDelivery>();
        var failures = new List<string>();
        foreach (var t in targets)
        {
            var message = new NotificationMessage(t.Recipient, title, LogicTexts.Cut(text, MaxPushText), $"{text}\n\n— Logic «{c.LogicName}»: {t.Because}",
                c.Event.Importance, priority);
            var result = await notifications.SendAsync(message, $"logic {c.LogicName} → {t.Name}", simulate, ct);
            var ok = result is { Ok: true };
            deliveries.Add(new LogicDelivery(t.UserId, t.Name, channel, LogicPeople.Shown(t.Recipient), t.As, ok));
            if (!ok)
            {
                failures.Add($"{t.Name} ({Clause(result?.Detail)})");
            }
        }
        return (deliveries, failures);
    }

    /// <summary>
    /// Pushover's priority (§4.3): by the event's importance as rules send (null: the provider takes the settings' value for it), the
    /// settings' low, normal or high, or emergency (2), whose retry and expiry the provider adds from the settings.
    /// </summary>
    private async Task<int?> PriorityAsync(LogicAction action, CancellationToken ct)
    {
        if (action.Priority == LogicPushoverPriority.ByImportance)
        {
            return null;
        }
        if (action.Priority == LogicPushoverPriority.Emergency)
        {
            return PushoverPrioritySettings.Emergency;
        }
        var settings = await priorities.GetAsync(ct);
        return action.Priority switch
        {
            LogicPushoverPriority.Low => settings.Low,
            LogicPushoverPriority.High => settings.High,
            _ => settings.Normal,
        };
    }

    /// <summary>
    /// A notification address (§4.3) as rules have one: <c>pushover://…</c>, an e-mail address, an <c>http(s)://</c> webhook, matched by
    /// <see cref="NotificationProviders.Match"/>. Failed when no provider takes it or the send failed.
    /// </summary>
    private async Task<LogicStepResult> AddressAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var address = action.Address?.Trim();
        if (NotificationProviders.Match(address) is not { } provider)
        {
            return Result(index, action, LogicStepOutcome.Failed, "Address: it matches no provider (pushover://…, an e-mail address, http(s)://…).");
        }
        var shown = LogicPeople.Shown(address!);
        var title = Title(c, action, end, LogicTextTarget.Person, MaxPushTitle);
        var text = Text(c, action, end, LogicTextTarget.Person, provider == "pushover" ? MaxPushText : MaxMailText);
        var priority = provider == "pushover" ? await PriorityAsync(action, ct) : null;
        var message = new NotificationMessage(address!, title, LogicTexts.Cut(text, MaxPushText), text, c.Event.Importance, priority);
        var result = await notifications.SendAsync(message, $"logic {c.LogicName} → {provider}", Simulate, ct);
        var ok = result is { Ok: true };
        var delivery = new LogicDelivery(null, "", provider, shown, null, ok);
        return Result(index, action, ok ? LogicStepOutcome.Done : LogicStepOutcome.Failed,
            ok ? $"Address: {shown} ✓{(Simulate ? " (simulated)" : "")}" : $"Address: {shown} ✗ ({Clause(result?.Detail)})") with { Deliveries = [delivery] };
    }
}
