using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Cookie;

/// <summary>Triage's answer (docs/cookie-prompts.md §4): the overall state and why, and the cases that need attention now.</summary>
public sealed record TriageAnswer(
    [property: Description("all-fine, info, warning or alert")] OverallState State,
    [property: Description("Why, in one sentence of at most 160 characters")] string Reason,
    [property: Description("The cases that need attention in this round, most important first; ids from the brief only")] IReadOnlyList<TriageCase> Cases,
    [property: Description(CoffeeAnswer.Description)] string Coffee = "");

/// <summary>The coffee sentence (docs/cookie-prompts.md §4, §5): how things are, as a colleague would say it.</summary>
public static class CoffeeAnswer
{
    public const string Description =
        "How things are, in one sentence of at most 160 characters, as you would tell a colleague over coffee: plain, human, in your own voice";
}

public sealed record TriageCase(
    [property: Description("The case's id, from the brief")] string Id,
    [property: Description("Why it needs attention, at most 200 characters")] string Why);

/// <summary>A case's work ends in a note, and the proposals it needs now (§21.1); most rounds need none.</summary>
public sealed record CaseNoteAnswer(
    [property: Description("What is going on, what should happen next and who should do it; at most 600 characters")] string Note,
    [property: Description("info, important or urgent")] Urgency Urgency,
    [property: Description("Who should look at it, in a few words; empty when nobody needs to")] string Attention,
    [property: Description("What you propose to do now, at most 3; empty when nothing is needed")] IReadOnlyList<ProposedAction>? Proposals = null,
    [property: Description("True when something is broken and needs a technical fix that nobody has found yet")] bool NeedsFixing = false,
    [property: Description("Only for a case raised in the lounge: true when it doesn't hold up or someone already takes care of it; false otherwise")] bool Settled = false);

/// <summary>Whether a person's message gives an instruction, filled in for them to confirm (§10.3, §21.1).</summary>
public sealed record InstructionAnswer(
    [property: Description("True when the person gives an instruction: mute something, suppress a kind of message, or a note on how you should work for a while")] bool IsInstruction,
    [property: Description("mute, suppress or note")] string Kind,
    [property: Description("For mute: host, sensor, location or case; for suppress: channel, sensor-type or case-kind; empty for a note")] string Scope,
    [property: Description("For mute: the id from your data; for suppress: pushover, email, ticket, redmine-note, a sensor type, problem or ticket; empty for a note")] string Value,
    [property: Description("What it is about, for people: the host's name, the channel")] string Label,
    [property: Description("The instruction, or why; at most 300 characters")] string Text,
    [property: Description("For how many days, 1 to 30")] int Days);

/// <summary>The status line (docs/cookie-prompts.md §5).</summary>
public sealed record StatusAnswer([property: Description("One sentence, at most 160 characters")] string Reason,
    [property: Description(CoffeeAnswer.Description)] string Coffee = "");

/// <summary>
/// Puts Cookie's prompts together (docs/cookie-prompts.md): identity, goals and rules every time, then the step's prompt or the
/// case's instructions, with the parts in braces filled in by code. The prompts come from Admin → Cookie, or their defaults.
/// </summary>
public sealed class CookieBrain(CookieSettings settings, Instructions instructions, PrivacyFilter privacy)
{
    /// <summary>What package nine adds to every case, fixed in code: Cookie can't act yet (§3.4).</summary>
    public const string WatchOnly =
        "This version of you only watches. You read with your tools and write case notes; you can't send, post, open or propose " +
        "anything yet. Where the instructions say to propose or send something, write in your note what should happen and who " +
        "should do it.";

    public const int StatusChars = 160;

    /// <summary>The actions Cookie proposes, in the order the prompts name them.</summary>
    private static readonly CookieActionKind[] Proposable =
    [
        CookieActionKind.Pushover, CookieActionKind.Email, CookieActionKind.Ticket, CookieActionKind.PrivateNote, CookieActionKind.PublicAnswer,
        CookieActionKind.ObjectNote, CookieActionKind.BoardMessage, CookieActionKind.RoadStatus,
    ];

    /// <summary>
    /// What the roadboard's status line is for (docs/roadboard-plan.md §8.3), fixed in code: colleagues on the road, now; never a single
    /// sensor's failure; nothing a phone on a train shouldn't show.
    /// </summary>
    public const string RoadStatusRules =
        "A road-status sets the roadboard's one status line (RoadStatusNow), read by every colleague on the road on their phone: for what they " +
        "should know now, such as an outage or incident that affects many, planned maintenance as it starts, and the all-clear afterwards (success). " +
        "Never for one sensor's routine failure. Name no person, no customer, no address and no secret: it is read on phones in trains. Never " +
        "propose one while a person's line is up. Put the line (at most 300 characters, one paragraph) in Text, a short title in Subject, and " +
        "BoardKind: alert, warning, maintenance, information, or success when it is resolved.";

    /// <summary>The gate of Cookie's status line (docs/roadboard-plan.md §8.3): Roadboard: Message for Cookie's group; the executor checks the rest.</summary>
    public static bool RoadOpen(UserRights? rights) => rights?.Has(Area.Roadboard, Level.Message) == true;

    /// <summary>
    /// What a board message is for (docs/board-messages-plan.md §8.2), fixed in code: the room, not a person; once per incident and board;
    /// nothing a corridor shouldn't read.
    /// </summary>
    public const string BoardMessageRules =
        "A board-message is a large message box on a wall's board (BoardsYouMayMessage), for what a room of people should know now: an outage or " +
        "an incident that affects many, planned maintenance as it starts, and the all-clear afterwards (success). Never for one sensor's routine " +
        "failure; at most one per incident and board. Name no person, no customer, no address and no secret: a board may hang in a corridor. " +
        "Put the board's id in ObjectId, the title (at most 100 characters) in Subject, a short text (at most 1000) in Text, and BoardKind: " +
        "alert for urgent, warning for important, information for info, maintenance for planned work, success when it is resolved.";

    /// <summary>Both gates of a board message (docs/board-messages-plan.md §8.1): boards chosen for Cookie, and Boards: Message for its group.</summary>
    public static bool BoardsOpen(ActionSettings actions, UserRights? rights) =>
        actions.BoardMessages.BoardIds.Count > 0 && rights?.Has(Area.Boards, Level.Message) == true;

    /// <summary>The boards Cookie may send to now, for the brief: chosen for it, on, and showing messages; their reach, never their URLs.</summary>
    public static async Task<IReadOnlyList<object>> BoardsYouMayMessageAsync(PnmtdDbContext db, ActionSettings actions, Pseudonyms p, CancellationToken ct)
    {
        var ids = actions.BoardMessages.BoardIds.ToList();
        if (ids.Count == 0)
        {
            return [];
        }
        var rows = await db.Boards.AsNoTracking().Where(b => ids.Contains(b.Id) && b.Enabled).Select(b => new { b.Id, b.Name, b.Description, b.Layout, b.Networks })
            .ToListAsync(ct);
        return [.. rows.Where(b => Boards.BoardLayouts.Read(b.Layout).Look.Messages).Select(b =>
        {
            var networks = Connectors.ConnectorNetworks.Read(b.Networks);
            return (object)new
            {
                id = b.Id, name = p.Mask(b.Name), description = b.Description is null ? null : p.Mask(b.Description),
                reach = networks.Count == 0 || Connectors.ConnectorNetworks.AnyAddress(networks) ? "anyone with its URL" : "its networks and signed-in users",
            };
        })];
    }

    /// <summary>
    /// What Cookie may propose now (§6, §21.1), fixed in code from the levels on Admin → Cookie → Actions and from what is
    /// available (docs/cookie-fallback-plan.md §4.1); with every action off, it only watches, as in package nine.
    /// </summary>
    public async Task<string> ActingAsync(IntegrationsReading reading, CancellationToken ct, UserRights? rights = null)
    {
        var kinds = await OnAsync(reading, ct, rights);
        var on = kinds.Select(ProposedAction.Name).ToList();
        var fallback = reading.CanTicket ? "" : " " + NoTicketSystem(reading);
        if (on.Count == 0)
        {
            return WatchOnly + fallback;
        }
        return "You may propose actions now: " + string.Join(", ", on) + ", and hand-to-person for anything else. Each proposal goes through " +
            "code (rights, limits, duplicates, mute and suppress) and Seraph, the reviewer; some wait for a person. Propose only what the case " +
            "needs now; most rounds need none, and a note is enough when someone is already on it. Name people only by the user ids in " +
            "PeopleYouMayAddress, tickets by their number, hosts and sensors by their ids. Write each text as it is to be sent, in the " +
            "requester's language for a public answer, and never with secrets." + fallback +
            (kinds.Contains(CookieActionKind.BoardMessage) ? " " + BoardMessageRules : "") +
            (kinds.Contains(CookieActionKind.RoadStatus) ? " " + RoadStatusRules : "");
    }

    /// <summary>
    /// What the chat says about Cookie's abilities (docs/cookie-fallback-plan.md §5.1): the same actions and conditions the
    /// cases get, and that nothing asked in the chat becomes a proposal.
    /// </summary>
    public async Task<string> ChatActingAsync(IntegrationsReading reading, CancellationToken ct, UserRights? rights = null)
    {
        var on = (await OnAsync(reading, ct, rights)).Select(k => $"{ProposedAction.Name(k)} ({Condition(k)})").ToList();
        var text = on.Count == 0
            ? "You only watch: you propose nothing, from the chat or from a case. For anything the person wants done, say what would happen and " +
              "who could do it."
            : "From the cases you work on your own, you may propose: " + string.Join(", ", on) + ". Each goes through code, Seraph and, at Propose, " +
              "a person in the decisions inbox; the levels are on Admin → Cookie → Actions. " + ChatNoProposal;
        if (!reading.CanTicket)
        {
            text += " " + NoTicketSystem(reading);
        }
        return text + " To test their own Pushover or e-mail, an admin uses Admin → Debug.";
    }

    public const string ChatNoProposal = "Nothing asked in this chat becomes a proposal: say what you would do from a case, under which conditions, " +
        "and who can do it now.";

    /// <summary>
    /// What an admin's empowered message allows (docs/cookie-powers-plan.md §5), fixed in code in place of <see cref="ChatActingAsync"/>'s
    /// sentence: the actions possible now, to anyone in PeopleYouMayAddress, as the person asks; code and Seraph still check each one.
    /// </summary>
    public static string Powers(IntegrationsReading reading, string asker)
    {
        var on = string.Join(", ", Proposable.Where(k => Possible(k, reading)).Select(ProposedAction.Name));
        return $"This message comes with your powers: {asker}, an admin, switched them on for this one message and confirmed a warning. From this " +
            $"message you may propose: {on}, as the person asks: to anyone in PeopleYouMayAddress, with the urgency and the text they want, also " +
            "outside working hours. Code still checks the targets, Seraph reads every order and stops a harmful one, and every action is logged under " +
            "their name; code tells them what came of each, so never claim that something was sent. Propose exactly what the message asks for: " +
            "nothing more, and nothing on your own judgement. If it asks for something you can't do (someone outside PNMT, a ticket without a ticket " +
            "system, deleting or changing anything), say so instead of proposing. Look up the ids you need with your tools." +
            (reading.CanTicket ? "" : $" Tickets aren't possible now: {reading.NoTicketReason}");
    }

    private async Task<List<CookieActionKind>> OnAsync(IntegrationsReading reading, CancellationToken ct, UserRights? rights = null)
    {
        var actions = await settings.GetAsync<ActionSettings>(ct);
        var boards = BoardsOpen(actions, rights);
        return [.. Proposable.Where(k => actions.Levels.Of(k).Level != ActionLevel.Off
            && (k == CookieActionKind.BoardMessage ? boards : k == CookieActionKind.RoadStatus ? RoadOpen(rights) : Possible(k, reading)))];
    }

    /// <summary>Whether what is available allows the action at all (docs/cookie-fallback-plan.md §4.1).</summary>
    public static bool Possible(CookieActionKind kind, IntegrationsReading reading) => kind switch
    {
        CookieActionKind.Ticket => reading.CanTicket,
        CookieActionKind.PrivateNote or CookieActionKind.PublicAnswer => reading.RedmineWritable,
        // Its gates are the boards chosen and Cookie's right (BoardsOpen); an order from the chat never sends one.
        CookieActionKind.BoardMessage or CookieActionKind.RoadStatus => false,
        _ => true,
    };

    private static string Condition(CookieActionKind kind) => kind switch
    {
        CookieActionKind.Pushover => "only for what is urgent, to a PNMT user with a Pushover key who works today, in working hours",
        CookieActionKind.Email => "for what is important or urgent, to a PNMT user with an e-mail address who works today",
        CookieActionKind.Ticket => "for a problem nobody takes care of",
        CookieActionKind.PrivateNote => "on the case's ticket, to staff",
        CookieActionKind.PublicAnswer => "on a support ticket, to its requester",
        CookieActionKind.BoardMessage => "a message box on a wall's board, for what a room should know now: an outage, maintenance, the all-clear",
        CookieActionKind.RoadStatus => "the roadboard's status line, for what colleagues on the road should know now: an outage, maintenance, the all-clear",
        _ => "on a host or sensor, shown on its page to the people who look after it; read your notes there first (host_get, sensor_get) and don't repeat one",
    };

    /// <summary>The sentence for a Cookie without a ticket system it can write to (docs/cookie-fallback-plan.md §4.1).</summary>
    public static string NoTicketSystem(IntegrationsReading reading) =>
        (reading.RedmineWritable
            ? "You have no project for your own tickets (Admin → Cookie → Redmine → Cookie's tickets): don't propose tickets."
            : $"There is no ticket system you can write to now: {reading.RedmineReason}. Don't propose tickets or notes on tickets.") +
        " What would have been a ticket is an e-mail to whoever is responsible (PeopleYouMayAddress), important; when it is urgent, Pushover too.";

    /// <summary>What isn't there (docs/cookie-fallback-plan.md §4.2), fixed in code after the instructions; empty when everything is.</summary>
    public static string Missing(IntegrationsReading reading)
    {
        var parts = new List<string>();
        if (!reading.RedmineReadable)
        {
            parts.Add($"{reading.RedmineReason}: don't look for tickets, and don't count on one being open.");
        }
        if (!reading.Zabbix)
        {
            parts.Add($"{reading.ZabbixReason}: don't look for Zabbix problems or acknowledgements; PNMT's own sensors are what you have.");
        }
        return string.Join(" ", parts);
    }

    /// <summary>The case's instructions with what isn't there appended (§4.2).</summary>
    public static string WithMissing(string instructions, IntegrationsReading reading) =>
        Missing(reading) is { Length: > 0 } missing ? $"{instructions}\n\n{missing}" : instructions;

    public async Task<string> PromptAsync(string key, CancellationToken ct)
    {
        var prompts = await settings.GetAsync<PromptSettings>(ct);
        return prompts.Texts.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text : CookiePrompts.Defaults[key].Text;
    }

    public async Task<string> CaseInstructionAsync(string kind, CancellationToken ct)
    {
        var cases = await settings.GetAsync<CaseSettings>(ct);
        return cases.Instructions.TryGetValue(kind, out var text) && !string.IsNullOrWhiteSpace(text) ? text : CookiePrompts.CaseKinds[kind].Text;
    }

    /// <summary>The values every prompt may use.</summary>
    public async Task<Dictionary<string, string>> ValuesAsync(CancellationToken ct)
    {
        var identity = await settings.GetAsync<IdentitySettings>(ct);
        var redmine = await settings.GetAsync<CookieRedmineSettings>(ct);
        // People's instructions and the lessons go into every prompt: masked like everything else that leaves PNMT (§13.2).
        var p = await privacy.OpenAsync(ct);
        var active = (await settings.GetAsync<LessonSettings>(ct)).Lessons.Where(l => l.Active).ToList();
        var instructionText = p.Mask(Instructions.PromptText(await instructions.ActiveAsync(ct)));
        var lessonText = active.Count > 0 ? p.Mask(string.Join("\n", active.Select(l => $"- {l.Text}"))) : "None yet.";
        await p.SaveAsync(ct);
        // A saved prompt that still says {first_answer_hours} gets the first project's, as before; a ticket case gets its own (TicketValues).
        var first = redmine.Projects.FirstOrDefault() ?? WatchedProject.Default(0);
        return new Dictionary<string, string>
        {
            ["ticket_deadlines"] = TicketDeadlines(redmine.Projects),
            ["name"] = identity.Name,
            ["creator"] = identity.Creator,
            ["organisation"] = string.IsNullOrWhiteSpace(identity.Organisation) ? "your organisation" : identity.Organisation,
            // The tone shipped until 1.6 counts as not chosen: an installation that saved it gets today's default.
            ["tone"] = identity.Tone == IdentitySettings.ToneUntil16 ? new IdentitySettings().Tone : identity.Tone,
            ["language"] = identity.Language,
            ["first_answer_hours"] = Hours(first.FirstAnswerHours),
            ["update_days"] = first.UpdateDays.ToString(CultureInfo.InvariantCulture),
            // Mute, suppress and instructions (§10.3), and the lessons (§11).
            ["instructions"] = instructionText,
            ["lessons"] = lessonText,
            ["max_chars"] = StatusChars.ToString(CultureInfo.InvariantCulture),
            ["now"] = Clock.LocalNow.ToString("dddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// The goals' ticket deadlines (docs/cookie-redmine-tab-plan.md §5): one project's numbers, or each project's when the watched
    /// projects differ, since a single number would be wrong for some of their tickets.
    /// </summary>
    public static string TicketDeadlines(IReadOnlyList<WatchedProject> projects)
    {
        var deadlines = projects.Select(p => (p.FirstAnswerHours, p.UpdateDays)).Distinct().ToList();
        if (deadlines.Count > 1)
        {
            return "a first answer and updates within the deadlines of their project, which each ticket's case gives";
        }
        var (hours, days) = deadlines.Count == 1 ? deadlines[0] : (WatchedProject.Default(0).FirstAnswerHours, WatchedProject.Default(0).UpdateDays);
        return $"a first answer within {Hours(hours)} working hours, and an update at least every {days.ToString(CultureInfo.InvariantCulture)} days";
    }

    /// <summary>
    /// A ticket case's values (docs/cookie-redmine-tab-plan.md §5): its own project's deadlines, and the calendar days since staff last
    /// moved it, counted from where code's update duties start (CaseRules.TicketDuties). <c>days</c> is the same number, for a saved
    /// instruction that still says "no update for {days} days".
    /// </summary>
    public static Dictionary<string, string> TicketValues(CookieCaseEntity c, CookieRedmineSettings redmine, DateTime now)
    {
        var project = (c.ProjectId is { } id ? redmine.Of(id) : null) ?? WatchedProject.Default(c.ProjectId ?? 0);
        var since = c.LastStaffUpdateAt ?? c.FirstAnswerAt ?? c.TicketCreatedAt;
        var days = (since is { } s ? Math.Max(0, (int)Math.Floor((now - s).TotalDays)) : 0).ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string>
        {
            ["first_answer_hours"] = Hours(project.FirstAnswerHours),
            ["first_answer_reminder_hours"] = Hours(project.FirstAnswerReminderHours),
            ["update_days"] = project.UpdateDays.ToString(CultureInfo.InvariantCulture),
            ["update_reminder_days"] = project.UpdateReminderDays.ToString(CultureInfo.InvariantCulture),
            ["days_without_update"] = days,
            ["days"] = days,
        };
    }

    private static string Hours(double hours) => hours.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Prompts 1 to 3: who Cookie is, its goals, its rules.</summary>
    public async Task<string> BaseAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct) => string.Join("\n\n",
        CookiePrompts.Fill(await PromptAsync("identity", ct), values),
        CookiePrompts.Fill(await PromptAsync("goals", ct), values),
        CookiePrompts.Fill(await PromptAsync("rules", ct), values));

    /// <summary>
    /// The kind of case for its instructions (§9.3, Cases): a ticket waits for its first answer or for an update; a problem is
    /// unresolved, recurring, a Zabbix problem or a bad sensor. Several failing at once is an extra instruction.
    /// </summary>
    public static string KindOf(CookieCaseEntity c, IReadOnlyList<CaseMember> members, int recurrences, double unresolvedHours, DateTime now) => c.Kind switch
    {
        CookieCaseKind.Ticket => c.FirstAnswerAt is null && !c.AuthorIsStaff ? "firstAnswer" : "noUpdate",
        CookieCaseKind.Request => "request",
        CookieCaseKind.Access => Access.AccessJudge.Instruction,
        CookieCaseKind.Raised => "raised",
        _ when now - c.ProgressAt >= TimeSpan.FromHours(unresolvedHours) => "unresolved",
        _ when recurrences >= 3 => "recurring",
        _ when members.Count > 0 && members.All(m => m.Type == CaseMember.Zabbix) => "zabbixProblem",
        _ => "badSensor",
    };

    /// <summary>The instructions for a case: its kind's, then the narrower ones whose scope it is in.</summary>
    public async Task<string> InstructionsAsync(CookieCaseEntity c, string kind, IReadOnlyList<CaseMember> members, bool manyAtOnce,
        IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var cases = await settings.GetAsync<CaseSettings>(ct);
        var parts = new List<string> { CookiePrompts.Fill(await CaseInstructionAsync(kind, ct), values) };
        if (manyAtOnce && kind != "manyAtOnce")
        {
            parts.Add(CookiePrompts.Fill(await CaseInstructionAsync("manyAtOnce", ct), values));
        }
        var types = members.Select(m => m.SensorType).Where(t => t is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in cases.Scoped)
        {
            var applies = s.Scope switch
            {
                InstructionScope.Location => c.LocationId?.ToString() == s.Value.Trim(),
                InstructionScope.Host => c.HostId?.ToString() == s.Value.Trim(),
                InstructionScope.Project => c.ProjectId?.ToString(CultureInfo.InvariantCulture) == s.Value.Trim(),
                InstructionScope.SensorType => types.Contains(s.Value.Trim()),
                _ => false,
            };
            if (applies)
            {
                parts.Add($"For {s.Label}:\n{s.Text}");
            }
        }
        return string.Join("\n\n", parts);
    }

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, Ai.AiJson.Options);
}
