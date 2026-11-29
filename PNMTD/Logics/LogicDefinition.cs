using System.Text.Json;
using System.Text.Json.Serialization;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Logics;

// A logic's definition (docs/logic-plan.md §4, §12): the trigger, the conditions, the actions and end actions, and the timing. One JSON
// document per logic (logics.Definition), read and written here only. The same records are the API's (LogicRequest, LogicDetail), so the
// web UI's types come from them. Flat records: an action has every kind's fields, and only its kind's count (LogicValidator says which).

/// <summary>A logic's definition, version <see cref="V"/>.</summary>
public sealed record LogicDefinition
{
    /// <summary>The version of this shape; 1.</summary>
    public int V { get; init; } = 1;

    public LogicTrigger Trigger { get; init; } = new();

    /// <summary>Only if (§4.2): all must hold.</summary>
    public IReadOnlyList<LogicCondition> Conditions { get; init; } = [];

    /// <summary><i>While it lasts</i> only (§4.5): act only when it lasts this many minutes (1–240); null acts at once.</summary>
    public int? WaitMinutes { get; init; }

    /// <summary><i>Each time</i> only (§4.5): at most once every this many minutes per sensor (0–10080).</summary>
    public int CooldownMinutes { get; init; }

    /// <summary>Also while a rollout keeps the sensor quiet (§4.1); off by default.</summary>
    public bool DuringRollouts { get; init; }

    /// <summary>Then (§4.3), in order: 1 to Logic:MaxActions.</summary>
    public IReadOnlyList<LogicAction> Actions { get; init; } = [];

    /// <summary>
    /// When it's over (§4.4), <i>while it lasts</i> only: Pushover, e-mail (to <see cref="LogicWhoKind.Same"/> or anyone), an address, an
    /// event on a sensor, a line under the lounge notice. Withdrawing board messages is the board action's <see cref="LogicAction.WithdrawWhenOver"/>.
    /// </summary>
    public IReadOnlyList<LogicAction> EndActions { get; init; } = [];
}

/// <summary>When (§4.1).</summary>
public sealed record LogicTrigger
{
    public LogicScope Scope { get; init; } = new();

    /// <summary>Codes and ranges, <c>"471, 473-479"</c>; empty or null: <see cref="CodeKind"/> decides.</summary>
    public string? Codes { get; init; }

    /// <summary>The kind of code when <see cref="Codes"/> is empty.</summary>
    public LogicCodeKind CodeKind { get; init; } = LogicCodeKind.NotOk;

    public LogicChange Change { get; init; } = LogicChange.Starts;

    /// <summary>Optional: the message contains a text, or matches a regular expression (250 ms timeout).</summary>
    public LogicMessageMatch? Message { get; init; }

    /// <summary>What the notification rules did for the event (§6).</summary>
    public LogicNotified Notified { get; init; } = LogicNotified.Any;
}

/// <summary>The sensors a trigger covers (§4.1): the rules' scopes plus direct sensors, minus exclusions.</summary>
public sealed record LogicScope
{
    public IReadOnlyList<Guid> SensorIds { get; init; } = [];

    /// <summary>Every sensor of these hosts.</summary>
    public IReadOnlyList<Guid> HostIds { get; init; } = [];

    /// <summary>Every sensor, from <see cref="ImportanceAtLeast"/> up when that is set.</summary>
    public bool Everything { get; init; }

    public Importance? ImportanceAtLeast { get; init; }

    public IReadOnlyList<Guid> ExcludeSensorIds { get; init; } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicCodeKind>))]
public enum LogicCodeKind { Any, Ok, Warning, Failure, NotOk }

/// <summary><see cref="Starts"/>: the sensor's event before this one didn't match the codes. <see cref="EveryEvent"/>: every matching event.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LogicChange>))]
public enum LogicChange { Starts, EveryEvent }

public sealed record LogicMessageMatch(LogicMessageMode Mode, string Text);

[JsonConverter(typeof(JsonStringEnumConverter<LogicMessageMode>))]
public enum LogicMessageMode { Contains, Matches }

[JsonConverter(typeof(JsonStringEnumConverter<LogicNotified>))]
public enum LogicNotified { Any, NobodyReached, SomebodyReached }

/// <summary>A condition (§4.2). The fields of its <see cref="Kind"/> count.</summary>
public sealed record LogicCondition
{
    public LogicConditionKind Kind { get; init; }

    // Time: when; for Window the weekdays (none: every day) and from–to, "HH:mm" in PNMT's time zone (to before from: over midnight).
    public LogicTimeWhen? When { get; init; }

    public IReadOnlyList<DayOfWeek>? Weekdays { get; init; }

    public string? From { get; init; }

    public string? To { get; init; }

    // Sensor: the sensor is (Is true) or isn't (Is false) in the state, by its last event.
    public Guid? SensorId { get; init; }

    public LogicSensorState? State { get; init; }

    public bool Is { get; init; } = true;

    // HowOften: the trigger matched Count times within WithinMinutes, for this sensor (PerSensor) or any of the logic's.
    public int? Count { get; init; }

    public int? WithinMinutes { get; init; }

    public bool PerSensor { get; init; } = true;

    // HowMany: at least AtLeast of the trigger's sensors are now in State (NotOk or Failure), by their last events.
    public int? AtLeast { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicConditionKind>))]
public enum LogicConditionKind { Time, Sensor, HowOften, HowMany }

[JsonConverter(typeof(JsonStringEnumConverter<LogicTimeWhen>))]
public enum LogicTimeWhen { WorkingHours, OutsideWorkingHours, WorkingDay, ClosedDay, Window }

[JsonConverter(typeof(JsonStringEnumConverter<LogicSensorState>))]
public enum LogicSensorState { Ok, Warning, Failure, NotOk }

/// <summary>An action (§4.3) or an end action (§4.4). The fields of its <see cref="Kind"/> count; texts left empty use the defaults (§4.6).</summary>
public sealed record LogicAction
{
    public LogicActionKind Kind { get; init; }

    /// <summary>A board message's or lounge notice's title, a push's or mail's subject, a ticket's subject. Placeholders (§4.6).</summary>
    public string? Title { get; init; }

    /// <summary>The text; for <see cref="LogicActionKind.SensorEvent"/> the event's message, for <see cref="LogicActionKind.Acknowledge"/> the note.</summary>
    public string? Text { get; init; }

    // BoardMessage: the boards, or all that show messages; its kind; how long (10 s to Boards:MessageMaxMinutes); withdraw when it's over.
    public IReadOnlyList<Guid> BoardIds { get; init; } = [];

    public bool AllBoards { get; init; }

    /// <summary>A board message's kind, and a lounge notice's.</summary>
    public BoardMessageKind? BoardKind { get; init; }

    public int? Seconds { get; init; }

    public bool WithdrawWhenOver { get; init; }

    // Pushover, Email, ChecklistRun: who (§5). Pushover: the priority. Escalation (§4.5): every this many minutes while it lasts, the next step.
    public LogicWho? Who { get; init; }

    public LogicPushoverPriority Priority { get; init; } = LogicPushoverPriority.ByImportance;

    public int? EscalateEveryMinutes { get; init; }

    // Address: a notification address (pushover://…, an e-mail address, http(s)://…).
    public string? Address { get; init; }

    // SensorEvent: a Simple sensor, the code, and whether other logics may react to it (§7.4).
    public Guid? SensorId { get; init; }

    public int? Code { get; init; }

    public bool PassThrough { get; init; }

    // ChecklistRun: the checklist, due in this many minutes.
    public Guid? ChecklistId { get; init; }

    public int? DueMinutes { get; init; }

    // RedmineTicket: the project and tracker.
    public int? ProjectId { get; init; }

    public int? TrackerId { get; init; }

    // LoungeMessage: whether the voices may take it up (§4.7).
    public bool ForVoices { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicActionKind>))]
public enum LogicActionKind
{
    BoardMessage,
    LoungeMessage,
    Pushover,
    Email,
    Address,
    SensorEvent,
    Acknowledge,
    ChecklistRun,
    RedmineTicket,
    /// <summary>End actions only: a line under the lounge notice this run posted (§4.7).</summary>
    LoungeLine,
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicPushoverPriority>))]
public enum LogicPushoverPriority { ByImportance, Low, Normal, High, Emergency }

/// <summary>Whom an action reaches (§5).</summary>
public sealed record LogicWho
{
    public LogicWhoKind Kind { get; init; } = LogicWhoKind.DayResponsible;

    /// <summary>The responsibility, person or group.</summary>
    public Guid? Id { get; init; }

    /// <summary>On: the chain's first available step, then the stand-in. Off: the first step only (D3).</summary>
    public bool Fallbacks { get; init; } = true;

    public NotificationHours Hours { get; init; } = NotificationHours.Always;

    public Guid? StandInUserId { get; init; }

    public Guid? StandInGroupId { get; init; }

    /// <summary>What the Logic sensor does when nobody is available (§5.2).</summary>
    public LogicIfNobody IfNobody { get; init; } = LogicIfNobody.Warn;
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicWhoKind>))]
public enum LogicWhoKind
{
    DayResponsible,
    Responsibility,
    Person,
    Group,
    /// <summary>End actions only: whoever this run reached.</summary>
    Same,
}

[JsonConverter(typeof(JsonStringEnumConverter<LogicIfNobody>))]
public enum LogicIfNobody { Warn, Fail, Nothing }

/// <summary>Reading and writing a definition (§12): the one place that knows the JSON.</summary>
public static class LogicDefinitions
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The definition in a row; an empty or unreadable one reads as a new definition, which matches nothing until saved again.</summary>
    public static LogicDefinition Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new LogicDefinition();
        }
        try
        {
            return JsonSerializer.Deserialize<LogicDefinition>(json, Json) ?? new LogicDefinition();
        }
        catch (JsonException)
        {
            return new LogicDefinition();
        }
    }

    public static string Write(LogicDefinition definition) => JsonSerializer.Serialize(definition, Json);
}
