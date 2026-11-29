using System.Text.Json;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Models.Db;
using static PNMTD.Tools.ToolArgs;

namespace PNMTD.Tools.Read;

/// <summary>
/// Checklists for MCP and Cookie (docs/checklists-plan.md §9), reading only, with <i>Checklists: View</i>: the checklists, one in full, today's
/// runs, the runs, one run, and the shift log. So Cookie can answer "was yesterday's evening check done, and what did it say?". No tool
/// answers a run for anyone (§16, question 7): what people wrote in runs comes wrapped as untrusted text.
/// </summary>
public static class ChecklistReadTools
{
    /// <summary>What the words mean, in each description.</summary>
    internal const string Meaning = "Checklists are routines set up once and done often, such as the morning check by the availability plan's "
        + "responsible of the day. Each time one is done is a run, which keeps who ticked what and when, the problems and a handover note for "
        + "whoever is next. An assignment says who does a checklist and when (Morning, Evening); an occurrence is one due date of it.";

    private static readonly string[] States = Enum.GetNames<ChecklistRunState>();

    public static readonly IReadOnlyList<ToolSpec> All =
    [
        new("checklists_list", "Checklists",
            $"{Meaning} The checklists by name with their summary, sections and items counted, owner, assignments, links counted and the last "
            + "finished run's state. Given a host, a location or a knowledge base page, those linked to it (a page also as an item's help page). Paged.",
            Schema([
                Text("query", "Words in the name or the summary"),
                Bool("archived", "true: archived ones too"),
                Id("hostId", "Only those linked to this host", required: false),
                Id("locationId", "Only those linked to this location", required: false),
                Int("pageNumber", "Only those linked to this knowledge base page (its number), or naming it as an item's help page"),
                .. PageArgs,
            ]),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).ListAsync(a, c, ct)) { ForCookie = true },
        new("checklist_get", "A checklist",
            $"{Meaning} One checklist in full: its description, its sections and items in order (each with its key, text, kind Check, Value with a "
            + "unit and range, or Text, whether it is required, its help and help page), its links (pages, hosts, locations, responsibilities) and "
            + "its assignments (who, the schedule, the deadlines, the sensor, the next and the last run). Pages marked sensitive are never named.",
            Schema(Id("id", "The checklist's id", required: false), Text("name", "Its name, when the id isn't known")),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).GetAsync(a, c, ct)) { ForCookie = true },
        new("checklists_today", "Today's checklist runs",
            $"{Meaning} Today's occurrences: each run due today with its checklist and assignment, its state (Waiting, Open, InProgress, Done, "
            + "DoneWithProblems, Missed, Skipped, Cancelled), whether it was late, who it is for, who started and finished it and when, and its "
            + "problems counted; and the day's responsible from the availability plan. Paged.",
            Schema([
                Id("checklistId", "Only this checklist's", required: false),
                Id("assignmentId", "Only this assignment's", required: false),
                .. PageArgs,
            ]),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).TodayAsync(a, c, ct)) { ForCookie = true },
        new("checklist_runs_list", "Checklist runs",
            $"{Meaning} The runs, the newest first, as the Runs tab lists them: checklist, assignment, the occurrence's date, state, late, who, "
            + "started, finished, problems counted, whether a handover note was left. Filters by checklist, assignment, person (theirs, or started, "
            + "ticked or finished by them), states, with problems, and dates (yyyy-MM-dd, the occurrence's date or the day it started). Paged.",
            Schema([
                Id("checklistId", "Only this checklist's runs", required: false),
                Id("assignmentId", "Only this assignment's runs", required: false),
                Id("personId", "Only runs for this user, or started, ticked or finished by them", required: false),
                Choices("states", "Only runs in these states", States),
                Bool("problems", "true: only runs with a problem"),
                Text("from", "From this date, yyyy-MM-dd"),
                Text("to", "To this date, yyyy-MM-dd"),
                .. PageArgs,
            ]),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).RunsListAsync(a, c, ct)) { ForCookie = true },
        new("checklist_run_get", "A checklist run",
            $"{Meaning} One run in full: its checklist and assignment, the occurrence, state and times, who it was for and who answered, each item "
            + "of the run's revision with its outcome (Done, NotApplicable, Problem or none), value, one-line comment, who and when, the progress, "
            + "the handover note and the note.",
            Schema(Id("runId", "The run's id")),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).RunAsync(a, c, ct)) { ForCookie = true },
        new("checklist_log", "The shift log",
            $"{Meaning} The shift log for dates, a day per item, the newest first: the day's responsible from the availability plan, the day's runs "
            + $"in time order with who, the times, the state and the problems (the item and its comment), and the handover notes in full. At most "
            + $"{ChecklistToolService.MaxLogDays} days at once (yyyy-MM-dd; today when left out). Paged by days, 7 when no limit is given.",
            Schema([
                Text("from", "The first day, yyyy-MM-dd (the same as to when left out)"),
                Text("to", "The last day, yyyy-MM-dd (today when left out)"),
                Id("checklistId", "Only this checklist's runs", required: false),
                Id("personId", "Only runs for this user, or started, ticked or finished by them", required: false),
                .. PageArgs,
            ]),
            Area.Checklists, Level.View, ToolKind.Read, (a, c, db, ct) => Service(c, db).LogAsync(a, c, ct)) { ForCookie = true },
    ];

    /// <summary>The service on the call's own database context: the MCP request's, or Cookie's scope's.</summary>
    internal static ChecklistToolService Service(ToolContext ctx, PnmtdDbContext db) => ActivatorUtilities.CreateInstance<ChecklistToolService>(ctx.Services, db);
}
