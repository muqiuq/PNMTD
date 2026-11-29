using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// The templates of the page's <i>New from a template</i> (docs/logic-plan.md §3, §8.1): U1, U2, U3, U4 (its two logics), U6, U7, U8, U14 and
/// U15, each a definition with good texts and an empty id for every blank (a sensor, a host, a board, a responsibility, a group, a
/// checklist) that the editor asks for. Filled in, each passes the validator.
/// </summary>
public static class LogicTemplates
{
    /// <summary>A blank the editor asks for.</summary>
    private static readonly Guid Blank = Guid.Empty;

    private static readonly LogicWho DayResponsible = new() { Kind = LogicWhoKind.DayResponsible, Fallbacks = true };

    private static readonly LogicWho Same = new() { Kind = LogicWhoKind.Same };

    private static LogicAction Resolved => new()
    {
        Kind = LogicActionKind.Pushover, Who = Same, Title = "Resolved: {host}: {sensor}", Text = "{sensor} is {state} again (since {since}).",
    };

    private static LogicAction Board(BoardMessageKind kind, string title, string text, bool all = false) => new()
    {
        Kind = LogicActionKind.BoardMessage, BoardIds = all ? [] : [Blank], AllBoards = all, BoardKind = kind, Seconds = 3600, WithdrawWhenOver = true,
        Title = title, Text = text,
    };

    private static LogicTrigger Sensors(int count, string? codes, LogicCodeKind kind = LogicCodeKind.NotOk) => new()
    {
        Scope = new LogicScope { SensorIds = [.. Enumerable.Repeat(Blank, count)] }, Codes = codes, CodeKind = kind,
    };

    public static readonly IReadOnlyList<LogicTemplate> All =
    [
        new("u1", "A code on a board and to the responsible",
            "When a sensor sends a certain code (471: the UPS starts): an alert on a board, and Pushover to the day's responsible, with the "
            + "fallbacks when they aren't available. When it's over: the box is withdrawn, and the same people hear it's resolved.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(1, "471"),
                Actions =
                [
                    Board(BoardMessageKind.Alert, "{host}: {sensor}", "{state} — code {code} since {time}. {message}"),
                    new() { Kind = LogicActionKind.Pushover, Who = DayResponsible, Priority = LogicPushoverPriority.High, Title = "{host}: {sensor} — {state}",
                        Text = "Code {code} at {time}. {message}\n{link}" },
                ],
                EndActions = [Resolved],
            }),
        new("u2", "Only if it lasts",
            "When one of two uplinks fails and is still failing 5 minutes later: Pushover to a responsibility's people, by its escalation order. "
            + "A short flap sends nothing. When it's over: resolved, to the same people.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(2, null, LogicCodeKind.Failure),
                WaitMinutes = 5,
                Actions =
                [
                    new() { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Responsibility, Id = Blank, Fallbacks = true },
                        Title = "{host}: {sensor} — failing for 5 minutes", Text = "Code {code} since {time}. {message}\n{link}" },
                ],
                EndActions = [Resolved],
            }),
        new("u3", "The safety net",
            "When a sensor of importance High fails and no notification rule reached anybody: Pushover to the day's responsible with the "
            + "fallbacks, and the stand-in group when nobody is available. At most once an hour per sensor.",
            LogicMode.EachTime, new LogicDefinition
            {
                Trigger = new LogicTrigger
                {
                    Scope = new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, CodeKind = LogicCodeKind.Failure,
                    Notified = LogicNotified.NobodyReached,
                },
                CooldownMinutes = 60,
                Actions =
                [
                    new() { Kind = LogicActionKind.Pushover, Who = DayResponsible with { StandInGroupId = Blank }, Priority = LogicPushoverPriority.High,
                        Title = "Nobody was told: {host}: {sensor}", Text = "{state} — code {code} at {time}, and no notification rule reached anybody. {message}\n{link}" },
                ],
            }),
        new("u4", "Office hours on the wall",
            "When a sensor sends a 4xx code in working hours: a warning on a board, withdrawn when it's over. Its twin, Nights on the phone, "
            + "takes the hours outside.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(1, "400-499"),
                Conditions = [new() { Kind = LogicConditionKind.Time, When = LogicTimeWhen.WorkingHours }],
                Actions = [Board(BoardMessageKind.Warning, "{host}: {sensor}", "{state} — code {code} since {time}. {message}")],
            }),
        new("u4-night", "Nights on the phone",
            "When a sensor sends a 4xx code outside working hours: an emergency Pushover to the day's responsible with the fallbacks, which repeats "
            + "until it is acknowledged in the app. When it's over: resolved. Its twin, Office hours on the wall, takes working hours.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(1, "400-499"),
                Conditions = [new() { Kind = LogicConditionKind.Time, When = LogicTimeWhen.OutsideWorkingHours }],
                Actions =
                [
                    new() { Kind = LogicActionKind.Pushover, Who = DayResponsible, Priority = LogicPushoverPriority.Emergency, Title = "{host}: {sensor} — {state}",
                        Text = "Code {code} at {time}. {message}\n{link}" },
                ],
                EndActions = [Resolved],
            }),
        new("u6", "A site is down",
            "When a sensor of a site's hosts fails and at least 3 of their sensors are failing now: an alert on every board, and Pushover to the "
            + "site's responsibility. When it's over: withdrawn, and resolved to the same people.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = new LogicTrigger { Scope = new LogicScope { HostIds = [Blank] }, CodeKind = LogicCodeKind.Failure },
                Conditions = [new() { Kind = LogicConditionKind.HowMany, AtLeast = 3, State = LogicSensorState.Failure }],
                Actions =
                [
                    Board(BoardMessageKind.Alert, "{host}: {count} sensors down", "{sensor} failed at {time} — code {code}. {message}", all: true),
                    new() { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Responsibility, Id = Blank, Fallbacks = true },
                        Priority = LogicPushoverPriority.High, Title = "{host}: {count} sensors down", Text = "{sensor}: code {code} at {time}. {message}\n{link}" },
                ],
                EndActions = [Resolved],
            }),
        new("u7", "A combined sensor",
            "When both of two uplinks are failing: an event 400 on a Simple sensor (Internet), which notification rules, boards and the dashboard "
            + "take from there. When it's over: an event 200 on it. Switch on pass through for other logics to react to it.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(2, null, LogicCodeKind.Failure),
                Conditions = [new() { Kind = LogicConditionKind.HowMany, AtLeast = 2, State = LogicSensorState.Failure }],
                Actions =
                [
                    new() { Kind = LogicActionKind.SensorEvent, SensorId = Blank, Code = 400, Text = "{logic}: {count} uplinks are failing ({sensor} since {time})." },
                ],
                EndActions =
                [
                    new() { Kind = LogicActionKind.SensorEvent, SensorId = Blank, Code = 200, Text = "{logic}: {sensor} is {state} again." },
                ],
            }),
        new("u8", "A procedure starts",
            "When a sensor sends a certain code (472: the UPS is on battery): a maintenance box on a board, and a run of a checklist for the day's "
            + "responsible. When it's over: the box is withdrawn.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(1, "472"),
                Actions =
                [
                    Board(BoardMessageKind.Maintenance, "Power outage: follow the checklist", "{host}: {sensor} — code {code} since {time}."),
                    new() { Kind = LogicActionKind.ChecklistRun, ChecklistId = Blank, Who = DayResponsible, DueMinutes = 30 },
                ],
            }),
        new("u14", "Escalate while nobody reacts",
            "When a sensor fails: a high-priority Pushover to the day's responsible; still failing (not acknowledged) after 15 minutes, the next "
            + "in the chain, and so on every 15 minutes. Acknowledging the sensor says \"I have it\". When it's over: resolved, to all who were told.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = Sensors(1, null, LogicCodeKind.Failure),
                Actions =
                [
                    new() { Kind = LogicActionKind.Pushover, Who = DayResponsible, Priority = LogicPushoverPriority.High, EscalateEveryMinutes = 15,
                        Title = "{host}: {sensor} — {state}", Text = "Code {code} since {time}. Acknowledge the sensor when you have it. {message}\n{link}" },
                ],
                EndActions = [Resolved],
            }),
        new("u15", "The team hears it in the lounge",
            "When a sensor of importance High fails in working hours: a warning notice in the lounge, which everyone signed in reads; the voices "
            + "leave it alone. When it's over: a line under it.",
            LogicMode.WhileItLasts, new LogicDefinition
            {
                Trigger = new LogicTrigger { Scope = new LogicScope { Everything = true, ImportanceAtLeast = Importance.High }, CodeKind = LogicCodeKind.Failure },
                Conditions = [new() { Kind = LogicConditionKind.Time, When = LogicTimeWhen.WorkingHours }],
                Actions =
                [
                    new() { Kind = LogicActionKind.LoungeMessage, BoardKind = BoardMessageKind.Warning, Title = "{host}: {sensor}",
                        Text = "{state} since {time} — code {code}. {message}" },
                ],
                EndActions = [new() { Kind = LogicActionKind.LoungeLine, Text = "{state} again after {duration}." }],
            }),
    ];
}
