using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Logics;
using PNMTD.Models.Db;
using static PNMTD.Tools.ToolArgs;

namespace PNMTD.Tools.Read;

/// <summary>
/// Logic for MCP and Cookie (docs/logic-plan.md §10), reading only, with <i>Logic: View</i>: the logics, one in full with whom each action
/// reaches today, and the runs. So Cookie can answer "why did Ben get a Pushover at 03:12?". No tool creates, changes, switches, tests or
/// ends a logic (§10, §18).
/// </summary>
public static class LogicReadTools
{
    /// <summary>What the words mean, in each description.</summary>
    internal const string Meaning = "A logic is one rule PNMT follows by itself when an event comes in: when (which sensors, which codes), only if "
        + "(conditions such as working hours), then (actions: a board message, a lounge notice, Pushover or e-mail to the day's responsible or a "
        + "responsibility, an event on a sensor, acknowledging, a checklist run, a Redmine ticket), and when it's over (withdraw, resolved). It "
        + "runs after the notification rules. A run is one matching event and what came of it; while it lasts, a run stays open until the sensor's "
        + "event no longer matches.";

    private static readonly string[] States = Enum.GetNames<LogicRunState>();

    public static readonly IReadOnlyList<ToolSpec> All =
    [
        new("logics_list", "Logics",
            $"{Meaning} The logics in the order they run: name, on or off, mode, the sensors and codes they react to, their actions' kinds, open "
            + "runs now, the last run, runs in 24 hours, and problems (a deleted object, a board with messages off, throttled). Given a sensor, the "
            + "logics that react to it. Paged.",
            Schema([
                Text("query", "Words in the name or the description"),
                Bool("enabled", "true: only those on; false: only those off"),
                Id("sensorId", "Only those that react to this sensor or name it", required: false),
                Bool("problems", "true: only those with a problem"),
                .. PageArgs,
            ]),
            Area.Logic, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).ListAsync(a, c, ct)) { ForCookie = true },
        new("logic_get", "A logic",
            $"{Meaning} One logic in full: its trigger (sensors, codes, change, message filter, what the notification rules did), its conditions, "
            + "wait and cooldown, each action and end action with its settings and whom it reaches (who, the fallbacks, the stand-in), and for "
            + "Pushover, e-mail and checklist runs whom it would reach today by the availability plan; the logics it reacts to and that react to "
            + "it through pass through, its problems, and who saved it last.",
            Schema(Id("id", "The logic's id", required: false), Text("name", "Its name, when the id isn't known")),
            Area.Logic, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).GetAsync(a, c, ct)) { ForCookie = true },
        new("logic_runs", "Logic runs",
            $"{Meaning} The runs, the newest first: the logic, sensor and host, the event's code and message, the state (Waiting, Open, Done, Ended, "
            + "Nobody, Failed, NotMet, Cooldown, Throttled, Loop, TooDeep, …) and why, the times, and each action's outcome with whom it reached "
            + "as what (the responsible, a fallback, a stand-in) and why. Filters by logic, sensor, states and time (from, to). Paged.",
            Schema([
                Id("logicId", "Only this logic's runs", required: false),
                Id("sensorId", "Only runs on this sensor", required: false),
                Choices("states", "Only runs in these states", States),
                Text("from", "Started at or after this time, as 2026-11-15T09:30:00+01:00"),
                Text("to", "Started before this time"),
                Bool("tests", "true: tests sent for real too"),
                .. PageArgs,
            ]),
            Area.Logic, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).RunsAsync(a, c, ct)) { ForCookie = true },
    ];

    /// <summary>The service on the call's own database context: the MCP request's, or Cookie's scope's.</summary>
    internal static LogicToolService Service(ToolContext ctx, PnmtdDbContext db) => ActivatorUtilities.CreateInstance<LogicToolService>(ctx.Services, db);
}
