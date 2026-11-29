using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Notifications;
using PNMTD.Redmine;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

/// <summary>
/// The actions (docs/logic-plan.md §4.3–§4.7, §5): each kind, the end actions, withdrawing, escalation and the dry run. Each call stands
/// alone and never throws for the action's own failure (only for the caller's cancellation):
/// <list type="bullet">
/// <item><see cref="LogicStepOutcome.Done"/>: it did what it says (a ticket only queued is done, without its number);</item>
/// <item><see cref="LogicStepOutcome.Nobody"/>: an action for people found nobody available, with why;</item>
/// <item><see cref="LogicStepOutcome.Failed"/>: something refused or broke (a board off, a delivery that failed, Redmine), with the reason;
///   what did go out is still recorded (the boards that got it, the deliveries that went);</item>
/// <item><see cref="LogicStepOutcome.Skipped"/>: there was nothing to do: a reference gone, the lounge closed or the notice removed, a sensor
///   that can't be acknowledged or is OK already, an escalation with no further step, <i>the same people</i> when the run reached nobody.</item>
/// </list>
/// A test (<see cref="LogicActionContext.Test"/>) puts "[Test] " before every title and subject, keeps board messages to 60 s, and never
/// passes a written event through. Board and lounge messages are sent with <c>Development:DoNotSendNotifications</c> too; Pushover, e-mail
/// and addresses are simulated, as the notification task does.
/// </summary>
public sealed partial class LogicActionRunner(IServiceScopeFactory scopes, IDbContextFactory<PnmtdDbContext> dbs, LogicPeople people,
    NotificationService notifications, PushoverPriorities priorities, ILogicLounge lounge, RedmineWorker redmine, IOptionsMonitor<RedmineOptions> redmineOptions,
    SensorAlarmService alarms, IConfiguration configuration, IHttpContextAccessor accessor, ILogger<LogicActionRunner> logger) : ILogicActionRunner
{
    public const string TestPrefix = "[Test] ";

    /// <summary>A test's board message lasts at most this long (§8.3).</summary>
    public const int TestSeconds = 60;

    /// <summary>A board message without its own duration: an hour, or Boards:MessageMaxMinutes when that is shorter.</summary>
    public const int DefaultSeconds = 3600;

    public const int MaxDetail = 500;
    public const int MaxLoungeTitle = 100;
    public const int MaxPushTitle = 250;
    public const int MaxPushText = 1024;
    public const int MaxMailText = 10_000;
    public const int MaxEventMessage = 1000;
    public const int MaxNote = 500;
    public const int MaxTicketSubject = 255;
    public const int MaxTicketText = 20_000;

    public Task<LogicStepResult> RunAsync(LogicActionContext context, LogicAction action, int index, CancellationToken ct) =>
        GuardAsync(action, index, 0, ct, () => ActAsync(context, action, index, end: false, [], ct));

    public Task<LogicStepResult> RunEndAsync(LogicActionContext context, LogicAction action, int index, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct) => GuardAsync(action, index, 0, ct, () => ActAsync(context, action, index, end: true, start, ct));

    public Task<LogicStepResult> EscalateAsync(LogicActionContext context, LogicAction action, int index, int step, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct) => GuardAsync(action, index, step, ct, async () =>
    {
        if (action.Kind is not (LogicActionKind.Pushover or LogicActionKind.Email))
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Only Pushover and e-mail escalate.", step);
        }
        var who = action.Who ?? new LogicWho();
        if (who.Kind == LogicWhoKind.Same || !who.Fallbacks)
        {
            return Result(index, action, LogicStepOutcome.Skipped,
                $"{Channel(action)}: the chain has no further step{(who.Fallbacks ? "" : " (fallbacks off)")}.", step);
        }
        // The chain's next step after the ones told (§4.5): this action's deliveries so far, its own and its escalations'.
        var told = start.Where(r => r.Index == index && r.Kind == action.Kind).SelectMany(r => r.Deliveries).Where(d => d.UserId is not null).ToList();
        return await PeopleAsync(context, action, index, end: false, start, step, told, ct);
    });

    private async Task<LogicStepResult> ActAsync(LogicActionContext c, LogicAction action, int index, bool end, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct) => action.Kind switch
    {
        LogicActionKind.BoardMessage => await BoardAsync(c, action, index, end, ct),
        LogicActionKind.LoungeMessage => await LoungeAsync(c, action, index, end, ct),
        LogicActionKind.LoungeLine => end
            ? await LoungeLineAsync(c, action, index, start, ct)
            : Result(index, action, LogicStepOutcome.Skipped, "Lounge: a line under the notice is an end action."),
        LogicActionKind.Pushover or LogicActionKind.Email => await PeopleAsync(c, action, index, end, start, 0, null, ct),
        LogicActionKind.Address => await AddressAsync(c, action, index, end, ct),
        LogicActionKind.SensorEvent => await SensorEventAsync(c, action, index, end, ct),
        LogicActionKind.Acknowledge => await AcknowledgeAsync(c, action, index, end, ct),
        LogicActionKind.ChecklistRun => await ChecklistRunAsync(c, action, index, ct),
        LogicActionKind.RedmineTicket => await TicketAsync(c, action, index, end, ct),
        _ => Result(index, action, LogicStepOutcome.Skipped, $"Unknown action {action.Kind}."),
    };

    /// <summary>An action's own failure becomes its outcome; only the caller's cancellation goes through.</summary>
    private async Task<LogicStepResult> GuardAsync(LogicAction action, int index, int step, CancellationToken ct, Func<Task<LogicStepResult>> act)
    {
        try
        {
            return await act();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Logic action {Index} ({Kind}) failed", index, action.Kind);
            return Result(index, action, LogicStepOutcome.Failed, $"{KindName(action.Kind)}: {e.Message}", step);
        }
    }

    private static LogicStepResult Result(int index, LogicAction action, LogicStepOutcome outcome, string detail, int step = 0) => new()
    {
        Index = index, Kind = action.Kind, Outcome = outcome, Detail = LogicTexts.Cut(detail, MaxDetail), At = Clock.UtcNow, Step = step,
    };

    /// <summary>"Board", "Lounge", "Pushover", "E-mail": how a detail line starts.</summary>
    public static string KindName(LogicActionKind kind) => kind switch
    {
        LogicActionKind.BoardMessage => "Board",
        LogicActionKind.LoungeMessage or LogicActionKind.LoungeLine => "Lounge",
        LogicActionKind.Pushover => "Pushover",
        LogicActionKind.Email => "E-mail",
        LogicActionKind.Address => "Address",
        LogicActionKind.SensorEvent => "Event",
        LogicActionKind.Acknowledge => "Acknowledge",
        LogicActionKind.ChecklistRun => "Checklist",
        LogicActionKind.RedmineTicket => "Redmine",
        _ => kind.ToString(),
    };

    private static string Channel(LogicAction action) => KindName(action.Kind);

    /// <summary>Who the audit log names for what a logic does: PNMT itself, the logic as its reference.</summary>
    private static AuditWho Who(LogicActionContext c) => AuditWho.System with { ActorRef = $"logic:{c.LogicId}" };

    /// <summary>"Logic «UPS on battery»": the logic as an acknowledgement, a checklist run and Redmine name it.</summary>
    private static string Named(LogicActionContext c) => $"Logic «{c.LogicName}»";

    // --- texts (§4.6) ---------------------------------------------------------------------------------------------------------

    private LogicTextValues Values(LogicActionContext c) => new(c.Event.HostName, c.Event.SensorName, c.Event.Code, c.Event.PreviousCode, c.Event.Message,
        c.Event.Created, c.OpenedAt, c.UtcNow, c.LogicName, Link(c.Event.SensorId), c.Count, c.Event.MessageNamesPeople);

    /// <summary>The sensor's page (§4.6 <c>{link}</c>): PNMT's public address and the web UI's sensor route; none without an address.</summary>
    private string? Link(Guid sensorId)
    {
        var root = new PublicUrls(configuration, accessor).Base;
        return string.IsNullOrEmpty(root) ? null : $"{root}/pnmt-admin/sensors/{sensorId}";
    }

    /// <summary>A title or subject, one line, its default when it renders empty, "[Test] " first in a test.</summary>
    private string Title(LogicActionContext c, LogicAction action, bool end, LogicTextTarget target, int max)
    {
        var values = Values(c);
        var fallback = LogicTexts.DefaultTitle(action.Kind, end);
        var title = LogicTexts.Render(action.Title, fallback, values, target, max, oneLine: true);
        if (title.Length == 0)
        {
            title = LogicTexts.Render(null, fallback, values, target, max, oneLine: true);
        }
        return c.Test ? LogicTexts.Cut(TestPrefix + title, max) : title;
    }

    private string Text(LogicActionContext c, LogicAction action, bool end, LogicTextTarget target, int max) =>
        LogicTexts.Render(action.Text, LogicTexts.DefaultText(action.Kind, end), Values(c), target, max);

    private bool Simulate => configuration.GetValue("Development:DoNotSendNotifications", false);

    /// <summary>A notification provider's "Simulated (…)." or an error, as a short clause.</summary>
    private static string Clause(string? text) => string.IsNullOrWhiteSpace(text) ? "no provider takes this recipient" : text.Trim().TrimEnd('.');

    /// <summary>Waits for nothing more: a task left running (a ticket still queued) logs its failure when it comes.</summary>
    private void Observe(Task task, string what) =>
        _ = task.ContinueWith(t => logger.LogWarning(t.Exception?.GetBaseException(), "Logic: {What} failed after the action returned", what),
            TaskContinuationOptions.OnlyOnFaulted);
}
