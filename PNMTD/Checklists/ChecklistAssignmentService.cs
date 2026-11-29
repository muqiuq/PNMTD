using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Checklists;

/// <summary>
/// A checklist's assignments (docs/checklists-plan.md §6, §12): listed with their next occurrence, who it goes to, their last run and
/// their sensor; made, changed and removed with <i>Edit</i>, each then made and kept at once by the scheduler (its runs that haven't
/// opened follow it, its sensor too). An occurrence skipped by hand; the settings (§8.1).
/// </summary>
public sealed class ChecklistAssignmentService(PnmtdDbContext db, ChecklistScheduler scheduler, AvailabilityPlan plan, IConfiguration configuration)
{
    public const int MaxPerChecklist = 20;

    /// <summary>The days ahead an assignment's next occurrence is looked for.</summary>
    public const int NextDays = 62;

    public async Task<IReadOnlyList<ChecklistAssignmentItem>> ListAsync(Guid checklistId, CancellationToken ct)
    {
        var checklist = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(c => c.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        var assignments = await db.ChecklistAssignments.AsNoTracking().Where(a => a.ChecklistId == checklistId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Name)
            .ToListAsync(ct);
        return await ItemsAsync(checklist, assignments, ct);
    }

    public async Task<ChecklistAssignmentItem> GetAsync(Guid checklistId, Guid id, CancellationToken ct) =>
        (await ListAsync(checklistId, ct)).SingleOrDefault(a => a.Id == id) ?? throw ApiException.NotFound("Assignment");

    public async Task<ChecklistAssignmentItem> CreateAsync(Guid checklistId, ChecklistAssignmentRequest request, CancellationToken ct)
    {
        var checklist = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(c => c.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        AuditLog.Target(Target(checklist));
        if (await db.ChecklistAssignments.CountAsync(a => a.ChecklistId == checklistId, ct) >= MaxPerChecklist)
        {
            throw ApiException.Conflict("too_many_assignments", $"A checklist has at most {MaxPerChecklist} assignments.");
        }
        var settings = await SettingsAsync(ct);
        var now = Clock.UtcNow;
        var a = new ChecklistAssignmentEntity { Id = Guid.NewGuid(), ChecklistId = checklistId, CreatedAt = now, UpdatedAt = now };
        await ApplyAsync(a, request, settings.Settings, ct);
        db.ChecklistAssignments.Add(a);
        AuditLog.Summary($"{checklist.Name}: assignment {a.Name} created: {await DescribeAsync(a, ct)}");
        await db.SaveChangesAsync(ct);
        await scheduler.SyncAsync(a.Id, ct);
        return await GetAsync(checklistId, a.Id, ct);
    }

    /// <summary>The whole form; the runs that haven't opened follow it, open and finished ones stay as they were (§6.3).</summary>
    public async Task<ChecklistAssignmentItem> UpdateAsync(Guid checklistId, Guid id, ChecklistAssignmentRequest request, CancellationToken ct)
    {
        var checklist = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(c => c.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        var a = await db.ChecklistAssignments.SingleOrDefaultAsync(x => x.Id == id && x.ChecklistId == checklistId, ct) ?? throw ApiException.NotFound("Assignment");
        AuditLog.Target(Target(checklist));
        var settings = await SettingsAsync(ct);
        var before = a.Name;
        await ApplyAsync(a, request, settings.Settings, ct);
        a.UpdatedAt = Clock.UtcNow;
        AuditLog.Summary($"{checklist.Name}: assignment {before}{(before == a.Name ? "" : $" → {a.Name}")} changed: {await DescribeAsync(a, ct)}");
        await db.SaveChangesAsync(ct);
        await scheduler.SyncAsync(a.Id, ct);
        return await GetAsync(checklistId, a.Id, ct);
    }

    /// <summary>Removed with its sensor and its runs that haven't opened; its other runs stay, as runs when needed (§6.3).</summary>
    public async Task DeleteAsync(Guid checklistId, Guid id, CancellationToken ct)
    {
        var checklist = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(c => c.Id == checklistId, ct) ?? throw ApiException.NotFound("Checklist");
        var a = await db.ChecklistAssignments.SingleOrDefaultAsync(x => x.Id == id && x.ChecklistId == checklistId, ct) ?? throw ApiException.NotFound("Assignment");
        AuditLog.Target(Target(checklist));
        var runs = await db.ChecklistRuns.CountAsync(r => r.AssignmentId == id && r.State != ChecklistRunState.Waiting, ct);
        AuditLog.Summary($"{checklist.Name}: assignment {a.Name} removed; its {runs} run{(runs == 1 ? "" : "s")} stay");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ChecklistRuns.Where(r => r.AssignmentId == id && r.State == ChecklistRunState.Waiting).ExecuteDeleteAsync(ct);
        await db.ChecklistAssignments.Where(x => x.ContinuesFromId == id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ContinuesFromId, (Guid?)null), ct);
        var sensorId = a.SensorId;
        db.ChecklistAssignments.Remove(a);
        await db.SaveChangesAsync(ct);
        if (sensorId is { } sid)
        {
            await db.Sensors.Where(s => s.Id == sid && s.Type == SensorType.CHECKLIST).ExecuteDeleteAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// An occurrence skipped by hand (§5.3, §12), today or later: its run, waiting or open, or made skipped; a finished one can't be.
    /// </summary>
    public async Task<ChecklistAssignmentItem> SkipAsync(Guid id, ChecklistSkipRequest request, CancellationToken ct)
    {
        var a = await db.ChecklistAssignments.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Assignment");
        var checklist = await db.Checklists.AsNoTracking().SingleAsync(c => c.Id == a.ChecklistId, ct);
        AuditLog.Target(Target(checklist));
        var reason = Text.Trimmed(request.Reason);
        new ApiValidator()
            .Check(reason is { Length: >= 1 and <= 500 }, "reason", "Why, in 1 to 500 characters.")
            .Check(request.Occurrence >= Clock.Today, "occurrence", "Today or a day ahead.")
            .Check(request.Occurrence <= Clock.Today.AddDays(400), "occurrence", "At most 400 days ahead.")
            .ThrowIfInvalid();
        var snapshot = await plan.DayAsync(request.Occurrence, ct);
        var occurrence = ChecklistTimes.On(ChecklistSchedule.Parse(a.Schedule), request.Occurrence, snapshot.Calendar, a.DueAfterMinutes, a.AlsoOnClosedDays,
            d => snapshot.HolidayOn(d)?.Name);
        if (occurrence is null)
        {
            throw ApiException.Invalid("occurrence", $"{a.Name} has no occurrence on {Clock.FormatDay(request.Occurrence)}.");
        }
        if (occurrence.Closed)
        {
            throw ApiException.Conflict("closed_day", $"{Clock.FormatDay(request.Occurrence)} is closed: its occurrence is skipped anyway.");
        }
        var now = Clock.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var run = await db.ChecklistRuns.SingleOrDefaultAsync(r => r.AssignmentId == id && r.OccurrenceKey == occurrence.Key, ct);
        if (run is not null && run.State is not (ChecklistRunState.Waiting or ChecklistRunState.Open or ChecklistRunState.InProgress))
        {
            throw ApiException.Conflict("run_finished", $"The run of {Clock.FormatDay(request.Occurrence)} is {ChecklistRuns.Words(run.State)} already.");
        }
        if (run is null)
        {
            if (checklist.CurrentRevisionId is not { } revision)
            {
                throw ApiException.Conflict("no_revision", "The checklist has no items yet.");
            }
            run = new ChecklistRunEntity
            {
                Id = Guid.NewGuid(), ChecklistId = a.ChecklistId, RevisionId = revision, AssignmentId = id, OccurrenceDate = occurrence.Date,
                OccurrenceKey = occurrence.Key, OpensAt = occurrence.OpensAt, DueAt = occurrence.DueAt, WindowEndsAt = occurrence.WindowEndsAt, CreatedAt = now,
            };
            db.ChecklistRuns.Add(run);
        }
        run.State = ChecklistRunState.Skipped;
        run.Reason = reason;
        run.UpdatedAt = now;
        AuditLog.Summary($"{checklist.Name} · {a.Name}: the occurrence of {Clock.FormatDay(request.Occurrence)} skipped: \"{reason}\"");
        await scheduler.ObserveSkippedAsync(db, run, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await GetAsync(a.ChecklistId, id, ct);
    }

    // --- the settings (§8.1) -------------------------------------------------------------------------------------------------

    public async Task<ChecklistSettingsItem> SettingsAsync(CancellationToken ct)
    {
        var settings = ChecklistSettings.Parse(await db.ChecklistSettings.AsNoTracking().Select(s => s.Settings).FirstOrDefaultAsync(ct));
        var hostName = settings.SensorHostId is { } h ? await db.Hosts.AsNoTracking().Where(x => x.Id == h).Select(x => x.Name).FirstOrDefaultAsync(ct) : null;
        return new ChecklistSettingsItem(settings, hostName, Services.Events.SystemSensors.HostName, ChecklistKeeping.KeepRunsYears(configuration));
    }

    public async Task<ChecklistSettingsItem> SaveSettingsAsync(ChecklistSettings request, CancellationToken ct)
    {
        var v = new ApiValidator();
        Minutes(v, "dueAfterMinutes", request.DueAfterMinutes, 1440);
        Minutes(v, "remindBeforeMinutes", request.RemindBeforeMinutes, 720);
        Minutes(v, "escalateAfterMinutes", request.EscalateAfterMinutes, 720);
        v.Check(Enum.IsDefined(request.AlertLevel), "alertLevel", "Off, Warning or Failure.");
        if (request.SensorHostId is { } host)
        {
            v.Check(await db.Hosts.AnyAsync(h => h.Id == host, ct), "sensorHostId", "No such host.");
        }
        v.ThrowIfInvalid();
        var row = await db.ChecklistSettings.FirstOrDefaultAsync(ct);
        if (row is null)
        {
            row = new ChecklistSettingsEntity { Id = 1 };
            db.ChecklistSettings.Add(row);
        }
        row.Settings = request.ToJson();
        row.UpdatedAt = Clock.UtcNow;
        AuditLog.Summary($"Checklists' settings: due in {MinutesText(request.DueAfterMinutes, "at the end of the working day")}, reminder "
            + $"{MinutesText(request.RemindBeforeMinutes, "none")}, escalation {MinutesText(request.EscalateAfterMinutes, "none")}, sensor {request.AlertLevel}");
        await db.SaveChangesAsync(ct);
        // The sensors without a host of their own move with the default (§7.2).
        await scheduler.RoundAsync(ct);
        return await SettingsAsync(ct);
    }

    private static string MinutesText(int? minutes, string none) => minutes is { } m ? $"{m} min" : none;

    /// <summary>What the editor picks from (§6.1, §7.2).</summary>
    public async Task<ChecklistAssignmentOptions> OptionsAsync(CancellationToken ct)
    {
        var people = await db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.DisplayName).Select(u => new Ref(u.Id, u.DisplayName)).ToListAsync(ct);
        var groups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).Select(g => new Ref(g.Id, g.Name)).ToListAsync(ct);
        var responsibilities = await db.Responsibilities.AsNoTracking().OrderBy(r => r.Name).Select(r => new Ref(r.Id, r.Name)).ToListAsync(ct);
        var hosts = await db.Hosts.AsNoTracking().OrderBy(h => h.Name).Select(h => new Ref(h.Id, h.Name)).Take(5000).ToListAsync(ct);
        var assignments = await db.ChecklistAssignments.AsNoTracking().Join(db.Checklists, a => a.ChecklistId, c => c.Id, (a, c) => new { a.Id, a.Name, Checklist = c.Name })
            .OrderBy(x => x.Checklist).ThenBy(x => x.Name).Select(x => new Ref(x.Id, x.Checklist + " · " + x.Name)).ToListAsync(ct);
        var settings = await SettingsAsync(ct);
        return new ChecklistAssignmentOptions(people, groups, responsibilities, hosts, assignments, settings.Settings, settings.DefaultHostName);
    }

    // --- the form ------------------------------------------------------------------------------------------------------------

    private async Task ApplyAsync(ChecklistAssignmentEntity a, ChecklistAssignmentRequest request, ChecklistSettings defaults, CancellationToken ct)
    {
        var v = new ApiValidator();
        var name = Text.Trimmed(request.Name);
        v.Check(name is { Length: >= 1 and <= 60 }, "name", "A name of 1 to 60 characters: Morning, Evening.");
        if (name is not null)
        {
            var lower = name.ToLowerInvariant();
            v.Check(!await db.ChecklistAssignments.AnyAsync(x => x.ChecklistId == a.ChecklistId && x.Id != a.Id && x.Name.ToLower() == lower, ct), "name",
                "The checklist has an assignment of this name.");
        }
        v.Check(Enum.IsDefined(request.Assignee), "assignee", "The day's responsible, a responsibility, a person, a group, or anyone.");
        switch (request.Assignee)
        {
            case ChecklistAssignee.DayResponsible or ChecklistAssignee.Anyone:
                v.Check(request.AssigneeId is null, "assigneeId", "Nobody to choose for this kind.");
                break;
            case ChecklistAssignee.Responsibility:
                v.Check(request.AssigneeId is { } r && await db.Responsibilities.AnyAsync(x => x.Id == r, ct), "assigneeId", "No such responsibility.");
                break;
            case ChecklistAssignee.Person:
                v.Check(request.AssigneeId is { } p && await db.Users.AnyAsync(x => x.Id == p && x.IsActive, ct), "assigneeId", "No such active user.");
                break;
            case ChecklistAssignee.Group:
                v.Check(request.AssigneeId is { } g && await db.Groups.AnyAsync(x => x.Id == g, ct), "assigneeId", "No such group.");
                break;
        }
        ChecklistTimes.Validate(request.Schedule, v);
        v.Check(request.StandInUserId is null || request.StandInGroupId is null, "standIn", "A person or a group, not both.");
        if (request.StandInUserId is { } su)
        {
            v.Check(await db.Users.AnyAsync(x => x.Id == su && x.IsActive, ct), "standIn", "No such active user.");
        }
        if (request.StandInGroupId is { } sg)
        {
            v.Check(await db.Groups.AnyAsync(x => x.Id == sg, ct), "standIn", "No such group.");
        }
        v.Check(request.Assignee != ChecklistAssignee.Anyone || (request.StandInUserId is null && request.StandInGroupId is null), "standIn",
            "Anyone with Checklists: Run fills it: there is nobody to stand in for.");
        Minutes(v, "dueAfterMinutes", request.DueAfterMinutes, 1440);
        Minutes(v, "remindBeforeMinutes", request.RemindBeforeMinutes, 720);
        Minutes(v, "escalateAfterMinutes", request.EscalateAfterMinutes, 720);
        if (request.ContinuesFromId is { } from)
        {
            v.Check(from != a.Id && await db.ChecklistAssignments.AnyAsync(x => x.Id == from, ct), "continuesFromId", "Another assignment.");
        }
        v.Check(request.AlertLevel is null || Enum.IsDefined(request.AlertLevel.Value), "alertLevel", "Off, Warning or Failure.");
        if (request.SensorHostId is { } host)
        {
            v.Check(await db.Hosts.AnyAsync(h => h.Id == host, ct), "sensorHostId", "No such host.");
        }
        v.ThrowIfInvalid();
        var whenNeeded = request.Schedule.Kind == ChecklistScheduleKind.WhenNeeded;
        a.Name = name!;
        a.Enabled = request.Enabled;
        a.Assignee = request.Assignee;
        a.AssigneeId = request.AssigneeId;
        a.StandInUserId = request.StandInUserId;
        a.StandInGroupId = request.StandInGroupId;
        a.Schedule = Normalized(request.Schedule).ToJson();
        a.DueAfterMinutes = request.DueAtDayEnd ? null : request.DueAfterMinutes ?? defaults.DueAfterMinutes;
        a.RemindBeforeMinutes = request.NoReminder ? null : request.RemindBeforeMinutes ?? defaults.RemindBeforeMinutes;
        a.EscalateAfterMinutes = request.NoEscalation ? null : request.EscalateAfterMinutes ?? defaults.EscalateAfterMinutes;
        a.AlsoOnClosedDays = request.AlsoOnClosedDays;
        a.ContinuesFromId = request.ContinuesFromId;
        // docs/checklists-plan.md §16, question 10: on by default for scheduled assignments, at the settings' level.
        a.AlertLevel = request.AlertLevel ?? (whenNeeded ? ChecklistAlertLevel.Off : defaults.AlertLevel == ChecklistAlertLevel.Off ? ChecklistAlertLevel.Warning
            : defaults.AlertLevel);
        a.SensorHostId = request.SensorHostId;
    }

    /// <summary>Only what the kind uses is stored.</summary>
    private static ChecklistSchedule Normalized(ChecklistSchedule s) => s.Kind switch
    {
        ChecklistScheduleKind.WorkdayStart or ChecklistScheduleKind.WorkdayEnd => new(s.Kind, s.OffsetMinutes),
        ChecklistScheduleKind.AtTime => new(s.Kind, 0, s.Time, s.Weekdays!.OrderBy(d => ((int)d + 6) % 7).ToList()),
        ChecklistScheduleKind.Weekly => new(s.Kind, 0, s.Time, [s.Weekdays![0]]),
        ChecklistScheduleKind.Monthly => new(s.Kind, 0, s.Time, null, s.DayOfMonth ?? 1),
        _ => ChecklistSchedule.WhenNeeded,
    };

    private static void Minutes(ApiValidator v, string field, int? value, int max) =>
        v.Check(value is null || (value >= 1 && value <= max), field, $"1 to {max} minutes, or none.");

    private async Task<string> DescribeAsync(ChecklistAssignmentEntity a, CancellationToken ct)
    {
        var who = a.Assignee switch
        {
            ChecklistAssignee.DayResponsible => "the day's responsible",
            ChecklistAssignee.Anyone => "anyone",
            ChecklistAssignee.Responsibility => "the responsibility " + await db.Responsibilities.Where(r => r.Id == a.AssigneeId).Select(r => r.Name).FirstOrDefaultAsync(ct),
            ChecklistAssignee.Person => await db.Users.Where(u => u.Id == a.AssigneeId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct),
            _ => "the group " + await db.Groups.Where(g => g.Id == a.AssigneeId).Select(g => g.Name).FirstOrDefaultAsync(ct),
        };
        var schedule = ChecklistTimes.Text(ChecklistSchedule.Parse(a.Schedule));
        return $"{who}, {schedule}, due {(a.DueAfterMinutes is { } d ? $"in {d} min" : "at the end of the working day")}"
            + (a.Enabled ? "" : ", disabled") + (a.AlsoOnClosedDays ? ", also on closed days" : "") + $", sensor {a.AlertLevel}";
    }

    public static AuditTarget Target(ChecklistEntity checklist) => AuditTarget.Of(AuditTargets.Checklist, checklist.Id, checklist.Name);

    // --- the list's items ----------------------------------------------------------------------------------------------------

    private async Task<IReadOnlyList<ChecklistAssignmentItem>> ItemsAsync(ChecklistEntity checklist, List<ChecklistAssignmentEntity> assignments, CancellationToken ct)
    {
        if (assignments.Count == 0)
        {
            return [];
        }
        var now = Clock.UtcNow;
        var today = Clock.Today;
        var ids = assignments.Select(a => a.Id).ToList();
        var settings = await plan.SettingsAsync(ct);
        var people = await ChecklistAssignees.LoadAsync(db, assignments, settings, ct);
        var snapshot = await plan.ReadAsync(today, today.AddDays(NextDays), ct, people.Members);
        var userIds = assignments.SelectMany(a => new[] { a.StandInUserId, a.Assignee == ChecklistAssignee.Person ? a.AssigneeId : null }).OfType<Guid>().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var groupIds = assignments.SelectMany(a => new[] { a.StandInGroupId, a.Assignee == ChecklistAssignee.Group ? a.AssigneeId : null }).OfType<Guid>().ToList();
        var groups = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var responsibilityIds = assignments.Where(a => a.Assignee == ChecklistAssignee.Responsibility && a.AssigneeId != null).Select(a => a.AssigneeId!.Value).ToList();
        var responsibilities = await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var fromIds = assignments.Where(a => a.ContinuesFromId != null).Select(a => a.ContinuesFromId!.Value).ToList();
        var froms = await db.ChecklistAssignments.AsNoTracking().Where(a => fromIds.Contains(a.Id))
            .Join(db.Checklists, a => a.ChecklistId, c => c.Id, (a, c) => new { a.Id, Name = c.Name + " · " + a.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var sensorIds = assignments.Where(a => a.SensorId != null).Select(a => a.SensorId!.Value).ToList();
        var sensorRows = await db.Sensors.AsNoTracking().Where(s => sensorIds.Contains(s.Id)).Select(s => new { s.Id, s.ParentId, Host = s.Parent.Name, s.Name })
            .ToListAsync(ct);
        var lastEvents = await db.Events.AsNoTracking().Where(e => sensorIds.Contains(e.SensorId)).GroupBy(e => e.SensorId)
            .Select(g => g.OrderByDescending(e => e.Created).Select(e => new { e.SensorId, e.Code, e.Message, e.Created }).First()).ToListAsync(ct);
        var ahead = await db.ChecklistRuns.AsNoTracking().Where(r => r.AssignmentId != null && ids.Contains(r.AssignmentId.Value) && r.OccurrenceDate >= today)
            .Select(r => new { r.AssignmentId, r.OccurrenceKey, r.State }).ToListAsync(ct);
        var last = (await db.ChecklistRuns.AsNoTracking()
                .Where(r => r.AssignmentId != null && ids.Contains(r.AssignmentId.Value) && r.State != ChecklistRunState.Waiting && r.OpensAt <= now)
                .GroupBy(r => r.AssignmentId).Select(g => g.OrderByDescending(r => r.OpensAt).First()).ToListAsync(ct))
            .ToDictionary(r => r.AssignmentId!.Value);
        var items = new List<ChecklistAssignmentItem>();
        foreach (var a in assignments)
        {
            var schedule = ChecklistSchedule.Parse(a.Schedule);
            var assigneeName = a.Assignee switch
            {
                ChecklistAssignee.DayResponsible => "The day's responsible",
                ChecklistAssignee.Anyone => "Anyone with Checklists: Run",
                ChecklistAssignee.Responsibility => a.AssigneeId is { } r ? responsibilities.GetValueOrDefault(r) : null,
                ChecklistAssignee.Person => a.AssigneeId is { } p ? users.GetValueOrDefault(p) : null,
                _ => a.AssigneeId is { } g ? groups.GetValueOrDefault(g) : null,
            };
            var standIn = a.StandInUserId is { } su ? new ChecklistStandIn(su, null, users.GetValueOrDefault(su))
                : a.StandInGroupId is { } sg ? new ChecklistStandIn(null, sg, groups.GetValueOrDefault(sg)) : null;
            ChecklistOccurrence? next = null;
            if (ChecklistScheduler.Active(a, new Dictionary<Guid, ChecklistEntity> { [checklist.Id] = checklist }))
            {
                var finished = ahead.Where(r => r.AssignmentId == a.Id && r.State is not (ChecklistRunState.Waiting or ChecklistRunState.Open or ChecklistRunState.InProgress))
                    .Select(r => r.OccurrenceKey).ToHashSet();
                var notBefore = a.UpdatedAt > a.CreatedAt ? a.UpdatedAt : a.CreatedAt;
                for (var day = today; day <= today.AddDays(NextDays); day = day.AddDays(1))
                {
                    if (ChecklistTimes.On(schedule, day, snapshot.Calendar, a.DueAfterMinutes, a.AlsoOnClosedDays) is { Closed: false } o
                        && o.WindowEndsAt > now && o.DueAt > notBefore && !finished.Contains(o.Key))
                    {
                        next = o;
                        break;
                    }
                }
            }
            var who = next is { } n ? people.Who(people.Chain(a, n.Date, snapshot), a.Assignee) : null;
            var sensorRow = a.SensorId is { } sid ? sensorRows.FirstOrDefault(s => s.Id == sid) : null;
            var lastEvent = sensorRow is null ? null : lastEvents.FirstOrDefault(e => e.SensorId == sensorRow.Id);
            var lastRun = last.GetValueOrDefault(a.Id);
            items.Add(new ChecklistAssignmentItem(a.Id, a.ChecklistId, checklist.Name, a.Name, a.Enabled, new ChecklistAssigneeRef(a.Assignee, a.AssigneeId, assigneeName),
                standIn, schedule, ChecklistTimes.Text(schedule), a.DueAfterMinutes, a.RemindBeforeMinutes, a.EscalateAfterMinutes, a.AlsoOnClosedDays,
                a.ContinuesFromId is { } f ? new Ref(f, froms.GetValueOrDefault(f) ?? "?") : null, a.AlertLevel, a.SensorHostId,
                sensorRow is null ? null : new ChecklistSensorBrief(sensorRow.Id, sensorRow.ParentId, sensorRow.Host, sensorRow.Name, lastEvent?.Code, lastEvent?.Message,
                    lastEvent is null ? null : Clock.AsUtc(lastEvent.Created)),
                next is null ? null : new ChecklistOccurrenceItem(next.Date, next.OpensAt, next.DueAt, next.WindowEndsAt), who,
                lastRun is null ? null : new ChecklistRunBrief(lastRun.Id, lastRun.OccurrenceDate, lastRun.State, lastRun.Late, lastRun.CompletedAt,
                    lastRun.CompletedByName, lastRun.AssigneeName),
                a.CreatedAt, a.UpdatedAt));
        }
        return items;
    }
}
