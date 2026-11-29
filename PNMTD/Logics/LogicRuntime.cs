using System.Text.Json.Serialization;
using PNMTD.Auth.Rights;
using PNMTD.Audit;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Logics;

// What the parts of logic hand each other (docs/logic-plan.md §7): the event a run is about, the context an action runs in, and what each
// action did. A run keeps its steps as JSON (logic_runs.Steps, EndSteps): LogicStepResult is stored, so its fields only grow.

/// <summary>Who does something to logics through the API: the user, their rights (for the actions' own rights, §9.1), and the audit's who.</summary>
public sealed record LogicActor(Guid? UserId, string Name, UserRights Rights, AuditWho Who);

/// <summary>
/// The event a run is about (§7.2), with the names an action's texts need. <see cref="EventId"/> is null for a test's sample.
/// <see cref="MessageNamesPeople"/>: the sensor's messages name people (servers' and routers' logins, advanced sensors so marked): left out
/// on boards and in the lounge (§4.6).
/// </summary>
public sealed record LogicEvent(
    Guid? EventId,
    Guid SensorId,
    string SensorName,
    Guid HostId,
    string HostName,
    int Code,
    string? Message,
    DateTime Created,
    int? PreviousCode,
    Importance Importance,
    bool MessageNamesPeople);

/// <summary>
/// What an action runs in: the logic, the run, the event, when the run opened (for <c>{since}</c>), a test (titles get "[Test] ", board
/// messages last 60 s, events written never pass through), the run's chain (§7.4), and <c>{count}</c> for <i>how often</i> / <i>how many</i>.
/// </summary>
public sealed record LogicActionContext(
    Guid LogicId,
    string LogicName,
    Guid RunId,
    LogicEvent Event,
    DateTime OpenedAt,
    bool Test,
    IReadOnlyList<Guid> Chain,
    int? Count,
    DateTime UtcNow);

/// <summary>How an action came out (§7.2): done, it reached nobody, it failed, or it was skipped (the lounge closed, a reference gone).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogicStepOutcome>))]
public enum LogicStepOutcome { Done, Nobody, Failed, Skipped }

/// <summary>One person or address an action reached, or tried to: as what (<c>responsible</c>, <c>fallback</c>, <c>stand-in</c>, …).</summary>
public sealed record LogicDelivery(Guid? UserId, string Person, string Channel, string Recipient, string? As, bool Ok);

/// <summary>
/// What one action did (§4.3, §7.2), kept on the run: its index in the definition's actions (or end actions), its kind, the outcome and a
/// line why ("the fallback: Anna Muster is off today"), and what it made: board messages, deliveries, a lounge notice, an event written, a
/// ticket, a checklist run. <see cref="Step"/> is the escalation step (0 for the action itself).
/// </summary>
public sealed record LogicStepResult
{
    public int Index { get; init; }

    public LogicActionKind Kind { get; init; }

    public LogicStepOutcome Outcome { get; init; }

    public string Detail { get; init; } = "";

    public DateTime At { get; init; }

    public int Step { get; init; }

    public IReadOnlyList<Guid> BoardMessageIds { get; init; } = [];

    public IReadOnlyList<LogicDelivery> Deliveries { get; init; } = [];

    public long? LoungeMessageId { get; init; }

    public Guid? EventId { get; init; }

    public int? TicketId { get; init; }

    public Guid? ChecklistRunId { get; init; }

    /// <summary>The lounge notice was removed by an admin: its end line is not posted (§4.7).</summary>
    public bool Removed { get; init; }
}

/// <summary>What an action would do now (the dry run, §8.3): possible or not and why, the rendered texts, who, which boards.</summary>
public sealed record LogicStepPreview(
    int Index,
    LogicActionKind Kind,
    bool Possible,
    string Summary,
    string? Title,
    string? Text,
    IReadOnlyList<LogicDelivery> Deliveries,
    IReadOnlyList<string> Boards);

/// <summary>
/// The actions (§4.3, §4.4, §4.5), for the logic task and the test. Each call stands alone and never throws for an action's own failure:
/// it returns <see cref="LogicStepOutcome.Failed"/> with the reason. Implemented by <c>LogicActionRunner</c>.
/// </summary>
public interface ILogicActionRunner
{
    /// <summary>An action of <i>Then</i>.</summary>
    Task<LogicStepResult> RunAsync(LogicActionContext context, LogicAction action, int index, CancellationToken ct);

    /// <summary>
    /// An end action (§4.4): <see cref="LogicWhoKind.Same"/> reaches the deliveries of <paramref name="start"/>; a lounge line goes under the
    /// notice of <paramref name="start"/>.
    /// </summary>
    Task<LogicStepResult> RunEndAsync(LogicActionContext context, LogicAction action, int index, IReadOnlyList<LogicStepResult> start, CancellationToken ct);

    /// <summary>Withdraws the board messages that <paramref name="start"/> sent for board actions with <see cref="LogicAction.WithdrawWhenOver"/> and that are still open.</summary>
    Task<IReadOnlyList<LogicStepResult>> WithdrawAsync(LogicActionContext context, LogicDefinition definition, IReadOnlyList<LogicStepResult> start, CancellationToken ct);

    /// <summary>Escalation step <paramref name="step"/> (1, 2, …) of a Pushover or e-mail action (§4.5): the chain's next step after the ones told.</summary>
    Task<LogicStepResult> EscalateAsync(LogicActionContext context, LogicAction action, int index, int step, IReadOnlyList<LogicStepResult> start, CancellationToken ct);

    /// <summary>The dry run: what the action would do now, sending nothing.</summary>
    Task<LogicStepPreview> PreviewAsync(LogicActionContext context, LogicAction action, int index, bool end, CancellationToken ct);
}
