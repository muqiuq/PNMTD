using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Checklists;

/// <summary>What an assignment's sensor says (§7.2): its code, the key it is written once for, and the message.</summary>
public sealed record ChecklistSensorState(int Code, string Key, string Message);

/// <summary>
/// An assignment's sensor (docs/checklists-plan.md §7.2), <see cref="SensorType.CHECKLIST"/>, made and kept by the assignment as a
/// licence's is by its assignment: on the host it chose, else the host <i>PNMT</i> of the system sensors; nobody creates or changes it by
/// hand and no app reports to it. It exists while the assignment is enabled, scheduled, of a checklist that isn't archived, with a level
/// other than Off. Its event is written once per state (<see cref="ChecklistAssignmentEntity.SensorKey"/>), so an acknowledgement, which
/// writes <see cref="PNMTStatusCodes.CHECKLIST_DONE"/> with the person's name, stays until the next state.
/// </summary>
public sealed class ChecklistSensors(SystemSensors systemSensors)
{
    public const string Source = "Checklists";

    /// <summary>Whether the assignment has a sensor (§7.2).</summary>
    public static bool Wanted(ChecklistAssignmentEntity a, ChecklistEntity checklist) =>
        a.Enabled && checklist.ArchivedAt is null && a.AlertLevel != ChecklistAlertLevel.Off
        && ChecklistSchedule.Parse(a.Schedule).Kind != ChecklistScheduleKind.WhenNeeded;

    public static string Name(string checklist, string assignment)
    {
        var name = $"Checklist: {checklist} · {assignment}";
        return name.Length <= 200 ? name : name[..199] + "…";
    }

    /// <summary>The host of PNMT's system sensors (§7.2), made with the first system sensor when there is none yet.</summary>
    public async Task<Guid> DefaultHostAsync(PnmtdDbContext db, CancellationToken ct)
    {
        if (await HostAsync(db, ct) is { } found)
        {
            return found;
        }
        await systemSensors.IdAsync(SystemSensorKeys.Files, ct);
        return await HostAsync(db, ct) ?? throw new InvalidOperationException("The host PNMT is missing.");
    }

    private static async Task<Guid?> HostAsync(PnmtdDbContext db, CancellationToken ct) =>
        await db.Sensors.AsNoTracking().Where(s => s.Type == SensorType.SYSTEM).Select(s => (Guid?)s.ParentId).FirstOrDefaultAsync(ct)
        ?? await db.Hosts.AsNoTracking().Where(h => h.Name == SystemSensors.HostName).Select(h => (Guid?)h.Id).FirstOrDefaultAsync(ct);

    public static SensorEntity New(Guid hostId, string name, DateTime now)
    {
        var sensor = new SensorEntity
        {
            Id = Guid.NewGuid(), ParentId = hostId, Type = SensorType.CHECKLIST, Name = name, Enabled = true, Interval = 0, GracePeriod = 0, Created = now,
            // docs/checklists-plan.md §7.2: a missed check or a problem is closed with a note; the acknowledgement is a CHECKLIST_DONE.
            Acknowledgeable = true, AcknowledgeCode = PNMTStatusCodes.CHECKLIST_DONE, AcknowledgeMessage = SensorEntity.DefaultAcknowledgeMessage,
        };
        sensor.SetNewSecretToken();
        return sensor;
    }

    /// <summary>
    /// The sensors of these assignments as they should be (§7.2): made where one is wanted and missing, removed where none is, renamed
    /// and moved with the assignment, and the CHECKLIST sensors no assignment keeps any more (its checklist deleted) removed. Saves.
    /// </summary>
    public async Task KeepAsync(PnmtdDbContext db, IReadOnlyCollection<ChecklistAssignmentEntity> assignments, IReadOnlyDictionary<Guid, ChecklistEntity> checklists,
        bool orphans, CancellationToken ct)
    {
        var settings = ChecklistSettings.Parse(await db.ChecklistSettings.AsNoTracking().Select(s => s.Settings).FirstOrDefaultAsync(ct));
        Guid? defaultHost = null;
        var ids = assignments.Where(a => a.SensorId != null).Select(a => a.SensorId!.Value).ToList();
        var sensors = await db.Sensors.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var remove = new List<Guid>();
        var now = Clock.UtcNow;
        foreach (var a in assignments)
        {
            if (!checklists.TryGetValue(a.ChecklistId, out var checklist))
            {
                continue;
            }
            var sensor = a.SensorId is { } sid ? sensors.GetValueOrDefault(sid) : null;
            if (!Wanted(a, checklist))
            {
                if (sensor is not null)
                {
                    remove.Add(sensor.Id);
                }
                if (a.SensorId is not null || a.SensorKey is not null)
                {
                    a.SensorId = null;
                    a.SensorKey = null;
                }
                continue;
            }
            var host = a.SensorHostId ?? settings.SensorHostId;
            if (host is { } h && !await db.Hosts.AnyAsync(x => x.Id == h, ct))
            {
                host = null;
            }
            host ??= defaultHost ??= await DefaultHostAsync(db, ct);
            var name = Name(checklist.Name, a.Name);
            if (sensor is null)
            {
                sensor = New(host.Value, name, now);
                db.Sensors.Add(sensor);
                a.SensorId = sensor.Id;
                a.SensorKey = null;
                continue;
            }
            if (sensor.Name != name)
            {
                sensor.Name = name;
            }
            if (sensor.ParentId != host.Value)
            {
                sensor.ParentId = host.Value;
            }
        }
        await db.SaveChangesAsync(ct);
        if (orphans)
        {
            var kept = db.ChecklistAssignments.Where(a => a.SensorId != null).Select(a => a.SensorId);
            remove.AddRange(await db.Sensors.Where(s => s.Type == SensorType.CHECKLIST && !kept.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct));
        }
        if (remove.Count > 0)
        {
            await db.Sensors.Where(s => remove.Contains(s.Id) && s.Type == SensorType.CHECKLIST).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>
    /// The sensor's state from the assignment's runs (§7.2), the newest occurrence first: the open run past its deadline is overdue; the
    /// last run done (on time or completed late, §16 question 12), done with problems or missed says so; an open run not yet due, or one
    /// reopened to put a tick right (§5.2), leaves the one before it standing; nothing due yet is done. Waiting, skipped and cancelled runs
    /// don't count.
    /// </summary>
    public static ChecklistSensorState State(ChecklistAlertLevel level, string label, IEnumerable<ChecklistRunEntity> runs, DateTime now)
    {
        var failure = level == ChecklistAlertLevel.Failure;
        foreach (var run in runs.Where(r => r.State is not (ChecklistRunState.Waiting or ChecklistRunState.Skipped or ChecklistRunState.Cancelled)
                     && (r.OpensAt ?? r.CreatedAt) <= now)
                     .OrderByDescending(r => r.OpensAt ?? r.CreatedAt))
        {
            var day = run.OccurrenceDate is { } d ? Clock.FormatDay(d) : Clock.FormatDay(DateOnly.FromDateTime(Clock.ToLocal(run.CreatedAt)));
            var who = run.AssigneeName is { Length: > 0 } a ? $" ({a})" : "";
            switch (run.State)
            {
                case ChecklistRunState.Open or ChecklistRunState.InProgress when run.ReopenedAt is null && run.DueAt is { } due && now >= due:
                    var overdue = failure ? PNMTStatusCodes.CHECKLIST_OVERDUE : PNMTStatusCodes.CHECKLIST_OVERDUE_WARNING;
                    return new(overdue, $"{overdue}:{run.Id}", $"{label}: overdue since {Time(due)} on {day}{who}");
                case ChecklistRunState.Open or ChecklistRunState.InProgress:
                    continue;
                case ChecklistRunState.Done:
                    return new(PNMTStatusCodes.CHECKLIST_DONE, $"{PNMTStatusCodes.CHECKLIST_DONE}:{run.Id}",
                        $"{label}: {(run.Late ? "completed late" : "done")}{By(run)} on {day}");
                case ChecklistRunState.DoneWithProblems:
                    var problem = failure ? PNMTStatusCodes.CHECKLIST_PROBLEM : PNMTStatusCodes.CHECKLIST_PROBLEM_WARNING;
                    return new(problem, $"{problem}:{run.Id}", $"{label}: done with problems{By(run)} on {day}");
                case ChecklistRunState.Missed:
                    var missed = failure ? PNMTStatusCodes.CHECKLIST_MISSED : PNMTStatusCodes.CHECKLIST_MISSED_WARNING;
                    return new(missed, $"{missed}:{run.Id}", $"{label}: missed on {day}{who}");
            }
        }
        return new(PNMTStatusCodes.CHECKLIST_DONE, $"{PNMTStatusCodes.CHECKLIST_DONE}:none", $"{label}: nothing due yet");
    }

    private static string By(ChecklistRunEntity run) =>
        (run.CompletedByName is { Length: > 0 } name ? $" by {name}" : "") + (run.CompletedAt is { } at ? $" at {Time(at)}" : "");

    private static string Time(DateTime utc) => Clock.ToLocal(utc).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The sensor's event when its state changed (§7.2), in the caller's transaction (<see cref="SensorEventWriter"/> locks the sensor).
    /// <paramref name="runs"/> are the assignment's recent runs, the one that changed as it is now.
    /// </summary>
    public static async Task<bool> WriteAsync(PnmtdDbContext db, ChecklistAssignmentEntity a, string checklistName, IEnumerable<ChecklistRunEntity> runs,
        DateTime now, CancellationToken ct)
    {
        if (a.SensorId is not { } sensorId)
        {
            return false;
        }
        var state = State(a.AlertLevel, $"{checklistName} · {a.Name}", runs, now);
        if (state.Key == a.SensorKey)
        {
            return false;
        }
        await SensorEventWriter.WriteAsync(db, sensorId, state.Code, Cut(state.Message, 1000), Source, ct);
        a.SensorKey = state.Key;
        return true;
    }

    /// <summary>An assignment's runs the sensor reads: the newest by occurrence, enough for a monthly schedule's last one.</summary>
    public static async Task<List<ChecklistRunEntity>> RecentRunsAsync(PnmtdDbContext db, Guid assignmentId, CancellationToken ct) =>
        await db.ChecklistRuns.Where(r => r.AssignmentId == assignmentId && r.State != ChecklistRunState.Waiting)
            .OrderByDescending(r => r.OccurrenceDate).ThenByDescending(r => r.OpensAt).Take(12).ToListAsync(ct);

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>
/// Writes the assignment's sensor at once when one of its runs changes (docs/checklists-plan.md §7.2): started, completed, reopened,
/// cancelled, skipped, missed, deleted. In the caller's transaction, which <see cref="SensorEventWriter"/>'s lock needs; saves nothing itself.
/// </summary>
public sealed class ChecklistSensorObserver : IChecklistRunObserver
{
    public async Task RunChangedAsync(PnmtdDbContext db, ChecklistRunEntity run, CancellationToken ct)
    {
        if (run.AssignmentId is not { } id)
        {
            return;
        }
        var assignment = await db.ChecklistAssignments.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (assignment?.SensorId is null)
        {
            return;
        }
        var name = await db.Checklists.AsNoTracking().Where(c => c.Id == assignment.ChecklistId).Select(c => c.Name).FirstOrDefaultAsync(ct) ?? "Checklist";
        // The database has the run as it was: the changed one as it is now, by its id; one being deleted no more.
        var recent = (await ChecklistSensors.RecentRunsAsync(db, id, ct)).Where(r => r.Id != run.Id);
        var runs = (db.Entry(run).State == EntityState.Deleted ? recent : recent.Append(run)).ToList();
        await ChecklistSensors.WriteAsync(db, assignment, name, runs, Clock.UtcNow, ct);
    }
}
