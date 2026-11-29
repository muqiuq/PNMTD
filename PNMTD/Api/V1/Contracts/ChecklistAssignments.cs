using System.Text.Json;
using System.Text.Json.Serialization;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Checklists' assignments, the day's runs and the shift log (docs/checklists-plan.md §6, §7, §8.1, §8.3, §8.4, §12). The checklists,
// their revisions and the run page are in Checklists.cs.

/// <summary>When an assignment's runs open (docs/checklists-plan.md §6.2).</summary>
public enum ChecklistScheduleKind { WorkdayStart, WorkdayEnd, AtTime, Weekly, Monthly, WhenNeeded }

/// <summary>
/// An assignment's schedule (§6.2), stored as jsonb on the assignment. <see cref="OffsetMinutes"/>: after the working day's start, or
/// before its end (60 by default). <see cref="Time"/>: <c>HH:mm</c>, local, for AtTime, Weekly and Monthly. <see cref="Weekdays"/>: the
/// days of AtTime, the one day of Weekly. <see cref="DayOfMonth"/>: 1–28, -1 the last day, 0 the first working day.
/// </summary>
public sealed record ChecklistSchedule(ChecklistScheduleKind Kind, int OffsetMinutes = 0, string? Time = null, IReadOnlyList<DayOfWeek>? Weekdays = null,
    int? DayOfMonth = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly ChecklistSchedule WhenNeeded = new(ChecklistScheduleKind.WhenNeeded);

    /// <summary>The stored JSON; anything unreadable is <i>when needed</i>, so a broken row never makes runs.</summary>
    public static ChecklistSchedule Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return WhenNeeded;
        }
        try
        {
            return JsonSerializer.Deserialize<ChecklistSchedule>(json, Json) ?? WhenNeeded;
        }
        catch (JsonException)
        {
            return WhenNeeded;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>
/// The checklists' settings (§8.1): the defaults of new assignments and the sensor's default host, stored as the one row of
/// <c>checklist_settings</c> (the migration's JSON).
/// </summary>
public sealed record ChecklistSettings(int? DueAfterMinutes = 60, int? RemindBeforeMinutes = 15, int? EscalateAfterMinutes = 30,
    ChecklistAlertLevel AlertLevel = ChecklistAlertLevel.Warning, Guid? SensorHostId = null)
{
    public static ChecklistSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new ChecklistSettings();
        }
        try
        {
            return JsonSerializer.Deserialize<ChecklistSettings>(json, ChecklistSchedule.Json) ?? new ChecklistSettings();
        }
        catch (JsonException)
        {
            return new ChecklistSettings();
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions(ChecklistSchedule.Json)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    });
}

/// <summary>The settings tab (§8.1): the settings, the sensor host's name, and how long runs are kept (<c>Checklists__KeepRunsYears</c>, 0 for good).</summary>
public sealed record ChecklistSettingsItem(ChecklistSettings Settings, string? SensorHostName, string DefaultHostName, int KeepRunsYears);

/// <summary>Who fills an assignment's runs (§6.1): the kind, and the responsibility, person or group by kind.</summary>
public sealed record ChecklistAssigneeRef(ChecklistAssignee Kind, Guid? Id, string? Name);

/// <summary>The stand-in when the chain has nobody (§6.1): a user or a group.</summary>
public sealed record ChecklistStandIn(Guid? UserId, Guid? GroupId, string? Name);

/// <summary>An occurrence (§6.3): its local date, when it opens, its deadline and the end of its window; closed days are skipped.</summary>
public sealed record ChecklistOccurrenceItem(DateOnly Date, DateTime OpensAt, DateTime DueAt, DateTime WindowEndsAt);

/// <summary>Who a run goes to (§6.1): the people, and as what (responsible, fallback, deputy, member, stand-in), or nobody.</summary>
public sealed record ChecklistWhoItem(string? Name, string As, IReadOnlyList<Ref> People);

/// <summary>A run in brief, for an assignment's last run and the day marks.</summary>
public sealed record ChecklistRunBrief(Guid Id, DateOnly? Date, ChecklistRunState State, bool Late, DateTime? CompletedAt, string? CompletedByName,
    string? AssigneeName);

/// <summary>An assignment's sensor (§7.2): its host, and its state as the last event says.</summary>
public sealed record ChecklistSensorBrief(Guid Id, Guid HostId, string HostName, string Name, int? Code, string? Message, DateTime? At);

/// <summary>An assignment (§6) as its checklist's Overview shows it.</summary>
public sealed record ChecklistAssignmentItem(
    Guid Id,
    Guid ChecklistId,
    string ChecklistName,
    string Name,
    bool Enabled,
    ChecklistAssigneeRef Assignee,
    ChecklistStandIn? StandIn,
    ChecklistSchedule Schedule,
    string ScheduleText,
    int? DueAfterMinutes,
    int? RemindBeforeMinutes,
    int? EscalateAfterMinutes,
    bool AlsoOnClosedDays,
    Ref? ContinuesFrom,
    ChecklistAlertLevel AlertLevel,
    Guid? SensorHostId,
    ChecklistSensorBrief? Sensor,
    ChecklistOccurrenceItem? Next,
    ChecklistWhoItem? NextWho,
    ChecklistRunBrief? LastRun,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>
/// A new or changed assignment (§6). Left out (null): the settings' defaults for a new one; <see cref="DueAfterMinutes"/> null with
/// <see cref="DueAtDayEnd"/> is the end of the working day; a reminder or escalation of null with <see cref="NoReminder"/> or
/// <see cref="NoEscalation"/> is none. <see cref="AlertLevel"/> left out: Warning for a scheduled one, Off when needed.
/// </summary>
public sealed record ChecklistAssignmentRequest(
    string Name,
    ChecklistAssignee Assignee,
    Guid? AssigneeId,
    ChecklistSchedule Schedule,
    bool Enabled = true,
    Guid? StandInUserId = null,
    Guid? StandInGroupId = null,
    int? DueAfterMinutes = null,
    bool DueAtDayEnd = false,
    int? RemindBeforeMinutes = null,
    bool NoReminder = false,
    int? EscalateAfterMinutes = null,
    bool NoEscalation = false,
    bool AlsoOnClosedDays = false,
    Guid? ContinuesFromId = null,
    ChecklistAlertLevel? AlertLevel = null,
    Guid? SensorHostId = null);

/// <summary>An occurrence skipped by hand (§5.3, §12): its date and why.</summary>
public sealed record ChecklistSkipRequest(DateOnly Occurrence, string Reason);

/// <summary>What the assignment editor picks from (§6.1, §7.2): people, groups, responsibilities, hosts, the other assignments.</summary>
public sealed record ChecklistAssignmentOptions(IReadOnlyList<Ref> People, IReadOnlyList<Ref> Groups, IReadOnlyList<Ref> Responsibilities,
    IReadOnlyList<Ref> Hosts, IReadOnlyList<Ref> Assignments, ChecklistSettings Defaults, string DefaultHostName);

/// <summary>A run on <i>Today</i> (§8.1), on the dashboard line (§8.4) and in the shift log (§8.3).</summary>
public sealed record ChecklistDayRun(
    Guid Id,
    Guid ChecklistId,
    string ChecklistName,
    string? Color,
    Guid? AssignmentId,
    string? AssignmentName,
    DateOnly? Date,
    DateTime? OpensAt,
    DateTime? DueAt,
    DateTime? WindowEndsAt,
    ChecklistRunState State,
    bool Late,
    string? AssigneeName,
    string? AssigneeAs,
    bool Mine,
    DateTime? StartedAt,
    string? StartedByName,
    DateTime? CompletedAt,
    string? CompletedByName,
    int Filled,
    int Items,
    IReadOnlyList<ChecklistProblemItem> Problems,
    string? HandoverNote,
    string? Note,
    string? Reason);

/// <summary>An item marked a problem (§7.3): its text and its comment.</summary>
public sealed record ChecklistProblemItem(string Key, string Text, string? Comment, string? Value);

/// <summary>A checklist one may start (§8.1's <i>Start a checklist</i>).</summary>
public sealed record ChecklistStartable(Guid Id, string Name, string? Summary, string? Color);

/// <summary>
/// <i>Today</i> (§8.1): one's own runs of today; with <i>Checklists: View</i> every run of today; with <i>Run</i> the checklists one may
/// start. The handover waiting for one's next run, if any (§8.4).
/// </summary>
public sealed record ChecklistToday(DateOnly Date, string Hours, bool Closed, IReadOnlyList<ChecklistDayRun> Mine, IReadOnlyList<ChecklistDayRun>? Everyone,
    IReadOnlyList<ChecklistStartable>? Startable, ChecklistHandover? Handover, bool CanStart);

/// <summary>A day of the shift log (§8.3): the plan's responsible, the day's runs in time order, the handover notes in them.</summary>
public sealed record ChecklistLogDay(DateOnly Date, string Weekday, bool Closed, string? Holiday, string? Responsible, IReadOnlyList<ChecklistDayRun> Runs);

/// <summary>The shift log for a range of days, newest first.</summary>
public sealed record ChecklistLog(DateOnly From, DateOnly To, IReadOnlyList<ChecklistLogDay> Days);

/// <summary>The handover a run shows first (§8.3): the last completed run of its chain and its note.</summary>
public sealed record ChecklistHandover(Guid FromRunId, string ChecklistName, string? AssignmentName, DateOnly? Date, DateTime? CompletedAt,
    string? CompletedByName, string? Note, int Problems);

/// <summary>The availability plan's day marks (§8.3): the runs of day's-responsible assignments per day.</summary>
public sealed record ChecklistPlanMark(Guid RunId, string ChecklistName, string? AssignmentName, string? Color, ChecklistRunState State, bool Late,
    bool Problems, string? AssigneeName);

public sealed record ChecklistPlanDay(DateOnly Date, IReadOnlyList<ChecklistPlanMark> Marks);

/// <summary>The plan's <i>Status</i> column <i>Checklists done</i> (§8.3): per person, their day's-responsible runs against their days.</summary>
public sealed record ChecklistPlanStatusRow(Guid UserId, string Name, string? Code, int Days, int Done, int Late, int Missed, int Open);

public sealed record ChecklistPlanStatus(int Year, IReadOnlyList<ChecklistPlanStatusRow> People);
