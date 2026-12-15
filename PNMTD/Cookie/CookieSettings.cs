using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Zabbix;

namespace PNMTD.Cookie;

/// <summary>A section of Admin → Cookie (docs/cookie-plan.md §9.3): its name, and its checks.</summary>
public interface ICookieSection
{
    static abstract string Section { get; }

    /// <summary>The problems with the values, by field; none when they can be saved.</summary>
    void Validate(ApiValidator v);
}

/// <summary>Identity (§9.3): who Cookie is. The prompts' {name}, {creator}, {organisation}, {tone} and {language}.</summary>
public sealed record IdentitySettings : ICookieSection
{
    public static string Section => "identity";

    public string Name { get; init; } = "Cookie";

    public string Creator { get; init; } = "Philipp";

    /// <summary>The organisation PNMT monitors for; "your organisation" when empty.</summary>
    public string Organisation { get; init; } = "";

    /// <summary>A friendly little robot, accurate and professional (docs/adjustments1.md).</summary>
    public string Tone { get; init; } = "a friendly little robot: warm, a bit playful and curious, and still accurate, professional and to the point";

    /// <summary>The default until 1.6, which <see cref="CookieBrain"/> reads as today's default.</summary>
    public const string ToneUntil16 = "warm, plain and to the point";

    public string Language { get; init; } = "English";

    public void Validate(ApiValidator v) => v
        .Check(Name.Trim().Length is > 0 and <= 40, "name", "1 to 40 characters.")
        .Check(Creator.Length <= 100, "creator", "At most 100 characters.")
        .Check(Organisation.Length <= 200, "organisation", "At most 200 characters.")
        .Check(Tone.Length <= 200, "tone", "At most 200 characters.")
        .Check(Language.Trim().Length is > 0 and <= 40, "language", "1 to 40 characters.");
}

/// <summary>Prompts (§9.3, docs/cookie-prompts.md): only the ones changed; the others are the defaults.</summary>
public sealed record PromptSettings : ICookieSection
{
    public static string Section => "prompts";

    /// <summary>A prompt's key (<see cref="CookiePrompts"/>) → its text.</summary>
    public Dictionary<string, string> Texts { get; init; } = [];

    public void Validate(ApiValidator v)
    {
        foreach (var (key, text) in Texts)
        {
            v.Check(CookiePrompts.Defaults.ContainsKey(key), $"texts.{key}", "Not one of Cookie's prompts.");
            v.Check(text.Length <= 12_000, $"texts.{key}", "At most 12,000 characters.");
            foreach (var placeholder in CookiePrompts.Required(key))
            {
                v.Check(text.Contains(placeholder, StringComparison.Ordinal), $"texts.{key}", $"{placeholder} can be moved, but not removed.");
            }
        }
    }
}

/// <summary>Where a narrower instruction applies (§9.3, Cases).</summary>
public enum InstructionScope { Location, Host, Project, SensorType }

public sealed record ScopedInstruction(Guid Id, InstructionScope Scope, string Value, string Label, string Text);

/// <summary>Cases (§9.3): what opens a case, when a problem is unresolved, and an instruction for each kind of case.</summary>
public sealed record CaseSettings : ICookieSection
{
    public static string Section => "cases";

    /// <summary>A Zabbix problem joins a host's case from this severity on (§4.1).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ZabbixSeverity ZabbixMinSeverity { get; init; } = ZabbixSeverity.Average;

    /// <summary>A problem without progress for this long gets a ticket (§7.1): 2 days.</summary>
    public double UnresolvedHours { get; init; } = 48;

    /// <summary>A kind's key (<see cref="CookiePrompts.CaseKinds"/>) → its instruction, when changed.</summary>
    public Dictionary<string, string> Instructions { get; init; } = [];

    public List<ScopedInstruction> Scoped { get; init; } = [];

    public void Validate(ApiValidator v)
    {
        v.Check(UnresolvedHours is >= 1 and <= 24 * 60, "unresolvedHours", "1 hour to 60 days.");
        foreach (var (key, text) in Instructions)
        {
            v.Check(CookiePrompts.CaseKinds.ContainsKey(key), $"instructions.{key}", "Not a kind of case.");
            v.Check(text.Length <= 6000, $"instructions.{key}", "At most 6,000 characters.");
        }
        v.Check(Scoped.Count <= 200, "scoped", "At most 200.");
        foreach (var s in Scoped)
        {
            v.Check(s.Value.Trim().Length is > 0 and <= 100, $"scoped.{s.Id}", "Choose what it applies to.");
            v.Check(s.Text.Trim().Length is > 0 and <= 6000, $"scoped.{s.Id}", "1 to 6,000 characters.");
        }
    }
}

/// <summary>How urgent something is (§8): info, important, urgent.</summary>
public enum Urgency { Info, Important, Urgent }

/// <summary>A watched Redmine project and its ticket rules (§7.2, §9.3).</summary>
public sealed record WatchedProject(
    int ProjectId,
    double FirstAnswerHours,
    double FirstAnswerReminderHours,
    int UpdateDays,
    int UpdateReminderDays,
    Guid? EscalationGroupId,
    List<int> StaffRoleIds,
    List<int> StopStatusIds)
{
    public static WatchedProject Default(int projectId) => new(projectId, 4, 3, 14, 12, null, [], []);
}

/// <summary>Redmine (§9.3): the watched projects, and where Cookie's own tickets go.</summary>
public sealed record CookieRedmineSettings : ICookieSection
{
    public static string Section => "redmine";

    public List<WatchedProject> Projects { get; init; } = [];

    /// <summary>The project for the tickets of §7.1 (the ticket after 2 days).</summary>
    public int? TicketProjectId { get; init; }

    public int? TicketTrackerId { get; init; }

    /// <summary>The away watch's settings (docs/cookie-redmine-tab-plan.md §6); its switch is <see cref="DutySwitches.AwayComments"/>.</summary>
    public AwayWatchSettings Away { get; init; } = new();

    public WatchedProject? Of(int projectId) => Projects.FirstOrDefault(p => p.ProjectId == projectId);

    public void Validate(ApiValidator v)
    {
        v.Check(Projects.Select(p => p.ProjectId).Distinct().Count() == Projects.Count, "projects", "Each project once.");
        foreach (var p in Projects)
        {
            var field = $"projects.{p.ProjectId}";
            v.Check(p.FirstAnswerHours is > 0 and <= 200, field, "The first answer: 0 to 200 working hours.");
            v.Check(p.FirstAnswerReminderHours > 0 && p.FirstAnswerReminderHours < p.FirstAnswerHours, field, "The reminder comes before the deadline.");
            v.Check(p.UpdateDays is >= 1 and <= 365, field, "Updates: 1 to 365 days.");
            v.Check(p.UpdateReminderDays >= 1 && p.UpdateReminderDays < p.UpdateDays, field, "The reminder comes before the deadline.");
        }
        v.Check(Away.AwayFlags.Count > 0, "away.awayFlags", "At least one: vacation, holiday or compensation.");
        v.Check(Away.AwayFlags.All(AwayWatchSettings.Allowed.Contains), "away.awayFlags", "Vacation, holiday or compensation.");
        v.Check(Away.Recipient != AwayRecipient.Person || Away.PersonId is not null, "away.personId", "Choose the person.");
    }
}

/// <summary>Who an important comment goes to (docs/cookie-redmine-tab-plan.md §6.5); each stands in for the other when it is nobody.</summary>
public enum AwayRecipient { Responsible, Person }

/// <summary>A comment Cookie couldn't judge (§6.7): told, marked <i>not judged</i>, or only recorded.</summary>
public enum AwayWithoutVerdict { Tell, Record }

/// <summary>
/// The away watch (docs/cookie-redmine-tab-plan.md §6): someone comments on a ticket whose assignee is away in the availability plan;
/// Cookie judges whether it is important; code tells the responsible of the day or a chosen person. Switched on with the duties.
/// </summary>
public sealed record AwayWatchSettings
{
    /// <summary>The checkboxes of a type that make a day an absence (§6.1); a default day off and a closed day never do.</summary>
    public static readonly IReadOnlyList<AvailabilityFlag> Allowed = [AvailabilityFlag.Vacation, AvailabilityFlag.Holiday, AvailabilityFlag.Compensation];

    public List<AvailabilityFlag> AwayFlags { get; init; } = [.. Allowed];

    /// <summary>Private notes count as comments too.</summary>
    public bool PrivateNotes { get; init; } = true;

    public AwayRecipient Recipient { get; init; } = AwayRecipient.Responsible;

    /// <summary>The chosen person: the recipient, or the stand-in for the responsible.</summary>
    public Guid? PersonId { get; init; }

    /// <summary>Pushover as well as e-mail.</summary>
    public bool Pushover { get; init; }

    public AwayWithoutVerdict WithoutVerdict { get; init; } = AwayWithoutVerdict.Tell;
}

/// <summary>The code's duties (§19.1): each off until an admin turns it on.</summary>
public sealed record DutySwitches(
    bool FirstAnswerReminder = false,
    bool FirstAnswerMissed = false,
    bool UpdateReminder = false,
    bool UpdateMissed = false,
    bool ProblemTicket = false,
    bool ClosingNote = false,
    bool AwayComments = false)
{
    public bool On(CookieDutyKind kind) => kind switch
    {
        CookieDutyKind.FirstAnswerReminder => FirstAnswerReminder,
        CookieDutyKind.FirstAnswerMissed => FirstAnswerMissed,
        CookieDutyKind.UpdateReminder => UpdateReminder,
        CookieDutyKind.UpdateMissed => UpdateMissed,
        CookieDutyKind.ProblemTicket => ProblemTicket,
        CookieDutyKind.ClosingNote => ClosingNote,
        _ => false,
    };
}

/// <summary>
/// The output limits of §6.1: what may go out, per day (and per hour for Pushover), each up to its ceiling in .env
/// (<see cref="CookieCeilingOptions"/>, docs/cookie-redmine-tab-plan.md §13).
/// </summary>
public sealed record OutputLimits(
    int PushoverPerPersonDay = 3,
    int PushoverPerPersonHour = 1,
    int EmailPerPersonDay = 10,
    int MessagesPerDay = 30,
    int TicketsPerDay = 5,
    int NotesPerTicketDay = 2,
    int RedmineNotesPerDay = 30,
    int PublicAnswersPerDay = 10,
    int ObjectNotesPerDay = 50,
    int BigBrotherPerDay = 10,
    int BigBrotherPerCaseDay = 2,
    int MaxNotesPerObject = 20,
    int AwayNoticesPerDay = 20,
    int AwayNoticesPerPersonDay = 10,
    int BoardMessagesPerDay = 10,
    int BoardMessagesPerBoardHour = 2,
    int RoadStatusPerDay = 10)
{
    /// <summary>
    /// The ceilings without a <c>Cookie__Ceilings__*</c> line: those that were in code before 1.20, and the board messages' of 1.24
    /// (docs/board-messages-plan.md §8.3).
    /// </summary>
    public static readonly OutputLimits DefaultCeilings = new(10, 5, 50, 200, 20, 10, 200, 50, 200, 30, 5, 100, 100, 50, 50, 10, 50);

    /// <summary>
    /// Each limit as it counts: at most its ceiling. A saved value above a ceiling lowered in .env, or one a rollback brought back,
    /// counts as the ceiling (§13.2).
    /// </summary>
    public OutputLimits Within(OutputLimits ceilings) => new(
        Math.Min(PushoverPerPersonDay, ceilings.PushoverPerPersonDay), Math.Min(PushoverPerPersonHour, ceilings.PushoverPerPersonHour),
        Math.Min(EmailPerPersonDay, ceilings.EmailPerPersonDay), Math.Min(MessagesPerDay, ceilings.MessagesPerDay), Math.Min(TicketsPerDay, ceilings.TicketsPerDay),
        Math.Min(NotesPerTicketDay, ceilings.NotesPerTicketDay), Math.Min(RedmineNotesPerDay, ceilings.RedmineNotesPerDay),
        Math.Min(PublicAnswersPerDay, ceilings.PublicAnswersPerDay), Math.Min(ObjectNotesPerDay, ceilings.ObjectNotesPerDay),
        Math.Min(BigBrotherPerDay, ceilings.BigBrotherPerDay), Math.Min(BigBrotherPerCaseDay, ceilings.BigBrotherPerCaseDay),
        Math.Min(MaxNotesPerObject, ceilings.MaxNotesPerObject), Math.Min(AwayNoticesPerDay, ceilings.AwayNoticesPerDay),
        Math.Min(AwayNoticesPerPersonDay, ceilings.AwayNoticesPerPersonDay), Math.Min(BoardMessagesPerDay, ceilings.BoardMessagesPerDay),
        Math.Min(BoardMessagesPerBoardHour, ceilings.BoardMessagesPerBoardHour), Math.Min(RoadStatusPerDay, ceilings.RoadStatusPerDay));

    /// <summary>The limits whose value is above its ceiling, with that ceiling (for the check on save).</summary>
    public IEnumerable<(string Name, int Ceiling)> Above(OutputLimits ceilings) => GetType().GetProperties().Where(p => p.PropertyType == typeof(int))
        .Select(p => (p.Name, Value: (int)p.GetValue(this)!, Ceiling: (int)p.GetValue(ceilings)!)).Where(x => x.Value > x.Ceiling).Select(x => (x.Name, x.Ceiling));
}

/// <summary>An action's level (§6): never, through a person, or on Seraph's approval.</summary>
public enum ActionLevel { Off, Propose, Auto }

/// <summary>An action's level and the confidence below which it goes to a person (§6, §21.1).</summary>
public sealed record ActionRule(ActionLevel Level, double MinConfidence = 0.7);

/// <summary>
/// The level of each of Cookie's actions (§6, §13.4, §21.1): what leaves PNMT or reaches people starts at <i>Propose</i>; a note
/// on a host, sensor or location and an <i>AI every time</i> rule's event start at <i>Auto</i>.
/// </summary>
public sealed record ActionLevels
{
    public ActionRule Pushover { get; init; } = new(ActionLevel.Propose);

    public ActionRule Email { get; init; } = new(ActionLevel.Propose);

    public ActionRule Ticket { get; init; } = new(ActionLevel.Propose);

    public ActionRule PrivateNote { get; init; } = new(ActionLevel.Propose);

    public ActionRule PublicAnswer { get; init; } = new(ActionLevel.Propose);

    public ActionRule ObjectNote { get; init; } = new(ActionLevel.Auto);

    public ActionRule MailEvent { get; init; } = new(ActionLevel.Auto);

    /// <summary>
    /// The access watch's notice (docs/cookie-access-plan.md §6.4): <i>Auto</i> as the safest default, because <i>Propose</i> holds a
    /// break-in in the inbox until someone looks; below 0.6, a verdict goes one lower.
    /// </summary>
    public ActionRule AccessNotice { get; init; } = new(ActionLevel.Auto, 0.6);

    /// <summary>
    /// The away watch's notice (docs/cookie-redmine-tab-plan.md §6.4): <i>Auto</i>, since a person in the loop would hold an important
    /// comment back until they look. <i>Off</i>: Cookie judges nothing, and code tells as without a verdict.
    /// </summary>
    public ActionRule AwayNotice { get; init; } = new(ActionLevel.Auto, 0.7);

    /// <summary>
    /// A message box on boards (docs/board-messages-plan.md §8.1): <i>Propose</i>, as everything that reaches people; it also needs boards
    /// chosen for Cookie and <i>Boards: Message</i> for Cookie's group.
    /// </summary>
    public ActionRule BoardMessage { get; init; } = new(ActionLevel.Propose);

    /// <summary>
    /// The roadboard's status line (docs/roadboard-plan.md §8.3): <i>Propose</i>, as everything that reaches people; it also needs
    /// <i>Roadboard: Message</i> for Cookie's group and the roadboard switched on.
    /// </summary>
    public ActionRule RoadStatus { get; init; } = new(ActionLevel.Propose);

    public ActionRule Of(CookieActionKind kind) => kind switch
    {
        CookieActionKind.Pushover => Pushover,
        CookieActionKind.Email => Email,
        CookieActionKind.Ticket => Ticket,
        CookieActionKind.PrivateNote => PrivateNote,
        CookieActionKind.PublicAnswer => PublicAnswer,
        CookieActionKind.ObjectNote => ObjectNote,
        CookieActionKind.MailEvent => MailEvent,
        CookieActionKind.AccessNotice => AccessNotice,
        CookieActionKind.AwayNotice => AwayNotice,
        CookieActionKind.BoardMessage => BoardMessage,
        CookieActionKind.RoadStatus => RoadStatus,
        _ => new ActionRule(ActionLevel.Propose, 0),
    };
}

/// <summary>Actions (§6, §9.3): the duties' switches, the output limits, and Cookie's actions (§21.1).</summary>
public sealed record ActionSettings : ICookieSection
{
    public static string Section => "actions";

    public DutySwitches Duties { get; init; } = new();

    public OutputLimits Limits { get; init; } = new();

    public ActionLevels Levels { get; init; } = new();

    /// <summary>The boards Cookie may send messages to, and for how long they show (docs/board-messages-plan.md §8.1).</summary>
    public BoardMessageSettings BoardMessages { get; init; } = new();

    /// <summary>How long Cookie's status lines show (docs/roadboard-plan.md §8.3): 4 hours, at most 24.</summary>
    public RoadStatusSettings RoadStatus { get; init; } = new();

    /// <summary>Cookie writes the reminders' and escalations' texts while it runs (§21.1); the templates otherwise.</summary>
    public bool CookieWritesDuties { get; init; }

    /// <summary>The big brother may be called (§15); off until an admin turns it on, because it costs money.</summary>
    public bool BigBrother { get; init; }

    /// <summary>
    /// Seraph stops an order from the chat when it rejects it with at least this confidence (docs/cookie-powers-plan.md §6.1); a reject
    /// below it is a doubt, and the order waits for the admin in the inbox.
    /// </summary>
    public double SeraphVetoConfidence { get; init; } = 0.9;

    public void Validate(ApiValidator v)
    {
        foreach (var kind in Enum.GetValues<CookieActionKind>().Where(k => k is not (CookieActionKind.HandToPerson)))
        {
            var rule = Levels.Of(kind);
            v.Check(rule.MinConfidence is >= 0 and <= 1, $"levels.{JsonNamingPolicy.CamelCase.ConvertName(kind.ToString())}", "A confidence of 0 to 1.");
        }
        v.Check(SeraphVetoConfidence is >= 0.5 and <= 1, "seraphVetoConfidence", "A confidence of 0.5 to 1.");
        v.Check(BoardMessages.BoardIds is { Count: <= 50 }, "boardMessages.boardIds", "At most 50 boards.");
        v.Check(BoardMessages.Seconds is >= BoardMessageSettings.MinSeconds and <= BoardMessageSettings.MaxSeconds, "boardMessages.seconds",
            $"{BoardMessageSettings.MinSeconds} to {BoardMessageSettings.MaxSeconds} seconds.");
        v.Check(RoadStatus.Hours is >= 1 and <= 24, "roadStatus.hours", "1 to 24 hours.");
        // The ceilings are in .env (docs/cookie-redmine-tab-plan.md §13): CookieService checks them on save, and every reader caps by them.
        var values = Limits.GetType().GetProperties().Where(p => p.PropertyType == typeof(int));
        foreach (var p in values)
        {
            v.Check((int)p.GetValue(Limits)! >= 0, $"limits.{JsonNamingPolicy.CamelCase.ConvertName(p.Name)}", "0 or more.");
        }
    }
}

/// <summary>
/// Cookie's board messages (docs/board-messages-plan.md §8.1): the boards it may send to (none by default, so it sends none until an
/// admin picks one), and how long its messages show: 60 s, at most 10 min (and never above Boards:MessageMaxMinutes).
/// </summary>
public sealed record BoardMessageSettings
{
    public const int MinSeconds = 10;
    public const int MaxSeconds = 600;

    public IReadOnlyList<Guid> BoardIds { get; init; } = [];

    public int Seconds { get; init; } = 60;
}

/// <summary>Cookie's status lines on the roadboard (docs/roadboard-plan.md §8.3): how many hours they show, 4 by default, at most 24.</summary>
public sealed record RoadStatusSettings
{
    public int Hours { get; init; } = 4;
}

/// <summary>Models (§9.3): what overrides the .env defaults, and the limits per round.</summary>
public sealed record ModelSettings : ICookieSection
{
    public static string Section => "models";

    /// <summary>Empty: Cookie__Model.</summary>
    public string? Model { get; init; }

    /// <summary>Empty: Cookie__Providers.</summary>
    public string? Providers { get; init; }

    public string TriageEffort { get; init; } = "low";

    public string WorkEffort { get; init; } = "medium";

    public int SleepMinutes { get; init; } = 5;

    public int MaxCasesPerRound { get; init; } = 5;

    public int MaxToolCalls { get; init; } = 30;

    /// <summary>Empty: Cookie__BudgetUsd.</summary>
    public decimal? BudgetUsd { get; init; }

    /// <summary>Empty: Cookie__SeraphModel (§5).</summary>
    public string? SeraphModel { get; init; }

    /// <summary>Empty: Cookie__SeraphProviders.</summary>
    public string? SeraphProviders { get; init; }

    public string SeraphEffort { get; init; } = "medium";

    /// <summary>Empty: Cookie__BigBrother__Primary__Model and __Backup__Model (§15.6).</summary>
    public string? BigBrotherPrimary { get; init; }

    public string? BigBrotherBackup { get; init; }

    /// <summary>Seraph's sample of Cookie's internal notes for its daily drift report: 1 in this many (§5).</summary>
    public int SeraphSampleEvery { get; init; } = 10;

    public static readonly string[] Efforts = ["minimal", "low", "medium", "high"];

    public void Validate(ApiValidator v) => v
        .Check(Model is null || Model.Length <= 200, "model", "At most 200 characters.")
        .Check(Providers is null || Providers.Length <= 300, "providers", "At most 300 characters.")
        .Check(Efforts.Contains(TriageEffort), "triageEffort", "minimal, low, medium or high.")
        .Check(Efforts.Contains(WorkEffort), "workEffort", "minimal, low, medium or high.")
        .Check(SleepMinutes is >= 1 and <= 120, "sleepMinutes", "1 to 120 minutes.")
        .Check(MaxCasesPerRound is >= 1 and <= 20, "maxCasesPerRound", "1 to 20.")
        .Check(MaxToolCalls is >= 0 and <= 60, "maxToolCalls", "0 to 60.")
        .Check(BudgetUsd is null or >= 0 and <= 10_000, "budgetUsd", "0 to 10,000 USD.")
        .Check(SeraphModel is null || SeraphModel.Length <= 200, "seraphModel", "At most 200 characters.")
        .Check(SeraphProviders is null || SeraphProviders.Length <= 300, "seraphProviders", "At most 300 characters.")
        .Check(Efforts.Contains(SeraphEffort), "seraphEffort", "minimal, low, medium or high.")
        .Check(BigBrotherPrimary is null || BigBrotherPrimary.Length <= 200, "bigBrotherPrimary", "At most 200 characters.")
        .Check(BigBrotherBackup is null || BigBrotherBackup.Length <= 200, "bigBrotherBackup", "At most 200 characters.")
        .Check(SeraphSampleEvery is >= 1 and <= 100, "seraphSampleEvery", "1 to 100.");
}

/// <summary>A lesson (§11): a short rule from people's ratings; one that is "never send X" names what to suppress.</summary>
public sealed record Lesson(Guid Id, string Text, bool Active = true, string? SuppressScope = null, string? SuppressValue = null, bool ByPerson = false);

/// <summary>Lessons (§11, §21.1): versioned like every section, edited and disabled by admins, written by the summariser.</summary>
public sealed record LessonSettings : ICookieSection
{
    public static string Section => "lessons";

    public const int MaxActive = 30;

    public List<Lesson> Lessons { get; init; } = [];

    public void Validate(ApiValidator v)
    {
        v.Check(Lessons.Count <= 100, "lessons", "At most 100.");
        v.Check(Lessons.Count(l => l.Active) <= MaxActive, "lessons", $"At most {MaxActive} active.");
        v.Check(Lessons.Select(l => l.Id).Distinct().Count() == Lessons.Count, "lessons", "Each lesson once.");
        foreach (var l in Lessons)
        {
            v.Check(l.Text.Trim().Length is > 0 and <= 300, $"lessons.{l.Id}", "1 to 300 characters.");
            v.Check(l.SuppressScope is null || Instructions.SuppressScopes.Contains(l.SuppressScope), $"lessons.{l.Id}", "channel, sensor-type or case-kind.");
            if (l.SuppressScope is { } scope)
            {
                var d = new InstructionDraft("suppress", scope, l.SuppressValue, l.SuppressValue, l.Text, Lib.Helper.Clock.UtcNow.AddDays(1));
                var check = new ApiValidator();
                Instructions.Validate(d, check);
                v.Check(!check.HasErrors, $"lessons.{l.Id}", "What it suppresses: pushover, email, ticket, redmine-note or board-message; a sensor type; problem or ticket.");
            }
        }
    }
}

/// <summary>Rights (§9.3): the group whose rights Cookie reads with. Never the admin flag.</summary>
public sealed record CookieRightsSettings : ICookieSection
{
    public static string Section => "rights";

    public Guid? GroupId { get; init; }

    public void Validate(ApiValidator v)
    {
    }
}

/// <summary>A saved version of a section: who, when, why.</summary>
public sealed record CookieSettingsVersion(int Version, DateTime ChangedAt, string ChangedBy, string? Note);

/// <summary>
/// The sections of Admin → Cookie (docs/cookie-plan.md §9.3, §19.3): the newest version of each, or its defaults; every save a
/// new version; a rollback saves an old version again. Cookie's tools can't reach them (§13.1).
/// </summary>
public sealed class CookieSettings(IDbContextFactory<PnmtdDbContext> dbs, IMemoryCache cache, IOptionsMonitor<CookieOptions> options)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly IReadOnlyList<string> Sections =
    [
        IdentitySettings.Section, PromptSettings.Section, CaseSettings.Section, CookieRedmineSettings.Section, ActionSettings.Section,
        ModelSettings.Section, CookieRightsSettings.Section, LessonSettings.Section, Access.AccessSettings.Section, Lounge.LoungeSettings.Section,
    ];

    private static string Key(string section) => $"cookie-settings:{section}";

    /// <summary>The ceilings from .env (docs/cookie-redmine-tab-plan.md §13).</summary>
    public OutputLimits Ceilings => options.CurrentValue.Ceilings.ToLimits();

    /// <summary>The output limits as they count: the saved ones, each at most its ceiling. Every reader of a limit uses this.</summary>
    public async Task<OutputLimits> LimitsAsync(CancellationToken ct) => (await GetAsync<ActionSettings>(ct)).Limits.Within(Ceilings);

    public async Task<T> GetAsync<T>(CancellationToken ct) where T : class, ICookieSection, new() =>
        (await cache.GetOrCreateAsync(Key(T.Section), async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            await using var db = await dbs.CreateDbContextAsync(ct);
            var section = T.Section;
            var json = await db.CookieSettings.AsNoTracking().Where(s => s.Section == section).OrderByDescending(s => s.Version)
                .Select(s => s.Json).FirstOrDefaultAsync(ct);
            return Parse<T>(json) ?? new T();
        }))!;

    /// <summary>Checks and saves a new version; returns it.</summary>
    public async Task<int> SaveAsync<T>(T value, Guid? userId, string userName, string? note, CancellationToken ct) where T : class, ICookieSection, new()
    {
        var v = new ApiValidator();
        value.Validate(v);
        v.ThrowIfInvalid();
        return await SaveJsonAsync(T.Section, JsonSerializer.Serialize(value, Json), userId, userName, note, ct);
    }

    public async Task<IReadOnlyList<CookieSettingsVersion>> VersionsAsync(string section, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.CookieSettings.AsNoTracking().Where(s => s.Section == section).OrderByDescending(s => s.Version)
            .Select(s => new CookieSettingsVersion(s.Version, s.ChangedAt, s.ChangedByName, s.Note)).Take(200).ToListAsync(ct);
    }

    public async Task<string?> JsonAsync(string section, int version, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.CookieSettings.AsNoTracking().Where(s => s.Section == section && s.Version == version).Select(s => s.Json)
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>The old version's values as a new version.</summary>
    public async Task<int> RollbackAsync(string section, int version, Guid? userId, string userName, CancellationToken ct)
    {
        var json = await JsonAsync(section, version, ct) ?? throw ApiException.NotFound("Version");
        return await SaveJsonAsync(section, json, userId, userName, $"Rolled back to version {version}", ct);
    }

    private async Task<int> SaveJsonAsync(string section, string json, Guid? userId, string userName, string? note, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var last = await db.CookieSettings.Where(s => s.Section == section).MaxAsync(s => (int?)s.Version, ct) ?? 0;
        db.CookieSettings.Add(new CookieSettingEntity
        {
            Section = section, Version = last + 1, Json = json, ChangedAt = Clock.UtcNow, ChangedById = userId, ChangedByName = userName,
            Note = note is { Length: > 300 } n ? n[..300] : note,
        });
        await db.SaveChangesAsync(ct);
        cache.Remove(Key(section));
        return last + 1;
    }

    public static T? Parse<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
