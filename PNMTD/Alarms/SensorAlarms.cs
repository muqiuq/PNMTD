using Microsoft.EntityFrameworkCore;
using PNMTD.Agents;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Alarms;

/// <summary>The kinds of alarm (docs/fix-run1-plan.md §5.2, §6.2), as <see cref="SensorAlarmEntity.Kind"/> stores them.</summary>
public static class SensorAlarmKinds
{
    /// <summary>A burst of failed logins, a lockout, on Linux a <i>not in sudoers</i>: by source, account or the event.</summary>
    public const string FailedLogins = "failed-logins";

    /// <summary>A critical entry of the event log or the journal: by provider and id.</summary>
    public const string CriticalEntry = "critical-entry";

    /// <summary>An SSH key added that isn't registered as active: by fingerprint.</summary>
    public const string KeyAdded = "key-added";

    /// <summary>A login raised by the login warnings (§5.4, §6.2): by outcome, account and source.</summary>
    public const string Login = "login";
}

/// <summary>
/// What a condition writer adds to the condition it writes (docs/fix-run1-plan.md §5.6): <see cref="Prefix"/>, the text the message
/// starts with (an acknowledgement: "Acknowledged by Anna Muster (amuster): …"), and <see cref="Source"/>, the event's source instead of
/// the type's own. <see cref="OnlyIfProblem"/>: nothing is written while the sensor is OK, for the condition that follows a note
/// event (254, 253) so a bad state stays bad.
/// </summary>
public sealed record ConditionWrite(string? Prefix = null, string? Source = null, bool OnlyIfProblem = false);

/// <summary>
/// The hook that writes a sensor's condition right away (docs/fix-run1-plan.md §5.2), keyed by sensor type: after an alarm is raised,
/// acknowledged or ended, so notifications don't wait for the next heartbeat or poll. Servers (WINDOWS, LINUX) have
/// <see cref="Agents.ServerConditions"/>; a MikroTik router's poll plugs in its own. It writes through
/// <see cref="Services.Events.SensorEventWriter"/>, inside the caller's transaction, and nothing for a disabled sensor or one whose
/// heartbeat check took over (460).
/// </summary>
public interface ISensorConditionWriter
{
    IReadOnlyCollection<SensorType> Types { get; }

    Task WriteAsync(PnmtdDbContext db, Guid sensorId, ConditionWrite? write, CancellationToken ct);
}

/// <summary>An occurrence (§5.2): its kind and key, the level and code it raises with, its words, and how many it counts (a login record's count).</summary>
public sealed record AlarmRaise(string Kind, string Key, AlarmLevel Level, int Code, string Message, int Count = 1);

/// <summary>
/// The alarm store (docs/fix-run1-plan.md §5.2, §5.6), generic per sensor: raise or refresh by kind and key, end a kind's alarms,
/// acknowledge one or all, the open ones and the recently ended, and the condition written at once through the type's
/// <see cref="ISensorConditionWriter"/>. The static methods work in the caller's context and transaction (they lock the sensor as
/// the event writer does), so a raise and the event it causes commit together.
/// </summary>
public sealed class SensorAlarmService(IEnumerable<ISensorConditionWriter> writers)
{
    private readonly Dictionary<SensorType, ISensorConditionWriter> byType = writers.SelectMany(w => w.Types.Select(t => (t, w))).ToDictionary(p => p.t, p => p.w);

    /// <summary>Whether the type has a condition writer (servers; routers once their poll plugs in).</summary>
    public bool Writes(SensorType type) => byType.ContainsKey(type);

    /// <summary>Writes the sensor's condition now (§5.2); nothing for a type without a writer. Inside the caller's transaction.</summary>
    public async Task WriteConditionAsync(PnmtdDbContext db, Guid sensorId, ConditionWrite? write, CancellationToken ct)
    {
        var type = await db.Sensors.Where(s => s.Id == sensorId).Select(s => (SensorType?)s.Type).SingleOrDefaultAsync(ct);
        if (type is { } t && byType.TryGetValue(t, out var writer))
        {
            await writer.WriteAsync(db, sensorId, write, ct);
        }
    }

    /// <summary>One writer per sensor at a time: the event writer's transaction-scoped lock (reentrant in the same transaction).</summary>
    public static Task LockAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [BitConverter.ToInt64(sensorId.ToByteArray(), 0)], ct);

    /// <summary>
    /// Raises an alarm, or refreshes the open one of the same kind and key (§5.2): a repeat adds to the count, moves the last time and
    /// takes the newest words, level and code. After an acknowledgement the next occurrence raises a new one. Not saved: the caller
    /// saves with what caused it.
    /// </summary>
    public static async Task<(SensorAlarmEntity Alarm, bool Raised)> RaiseAsync(PnmtdDbContext db, Guid sensorId, AlarmRaise raise, CancellationToken ct)
    {
        if (raise.Level == AlarmLevel.Off)
        {
            throw new ArgumentException("An alarm is raised as a warning or a failure.", nameof(raise));
        }
        await LockAsync(db, sensorId, ct);
        var key = Cuts.Cut(raise.Key, 300);
        var now = Clock.UtcNow;
        var open = (await OpenAsync(db, sensorId, ct)).FirstOrDefault(a => a.Kind == raise.Kind && a.Key == key);
        var message = Cuts.Cut(raise.Message, 1000);
        if (open is not null)
        {
            open.Count += Math.Max(1, raise.Count);
            open.LastSeenAt = now;
            open.Message = message;
            open.Level = raise.Level;
            open.Code = raise.Code;
            return (open, false);
        }
        var alarm = new SensorAlarmEntity
        {
            Id = Guid.NewGuid(),
            SensorId = sensorId,
            Kind = raise.Kind,
            Key = key,
            Level = raise.Level,
            Code = raise.Code,
            Message = message,
            RaisedAt = now,
            LastSeenAt = now,
            Count = Math.Max(1, raise.Count),
        };
        db.SensorAlarms.Add(alarm);
        return (alarm, true);
    }

    /// <summary>The open alarms, newest first (by their last occurrence), with what this context raised or ended and hasn't saved yet.</summary>
    public static async Task<List<SensorAlarmEntity>> OpenAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct)
    {
        var rows = await db.SensorAlarms.Where(a => a.SensorId == sensorId && a.EndedAt == null).ToListAsync(ct);
        return rows.Concat(db.SensorAlarms.Local.Where(a => a.SensorId == sensorId)).Distinct()
            .Where(a => a.EndedAt is null && db.Entry(a).State != EntityState.Deleted)
            .OrderByDescending(a => a.LastSeenAt).ThenByDescending(a => a.RaisedAt).ToList();
    }

    /// <summary>How many alarms are open, without loading them.</summary>
    public static Task<int> OpenCountAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct) =>
        db.SensorAlarms.CountAsync(a => a.SensorId == sensorId && a.EndedAt == null, ct);

    /// <summary>The alarms that ended, newest first (§5.6: the last 50).</summary>
    public static Task<List<SensorAlarmEntity>> EndedAsync(PnmtdDbContext db, Guid sensorId, int take, CancellationToken ct) =>
        db.SensorAlarms.AsNoTracking().Where(a => a.SensorId == sensorId && a.EndedAt != null)
            .OrderByDescending(a => a.EndedAt).ThenByDescending(a => a.LastSeenAt).Take(take).ToListAsync(ct);

    /// <summary>Ends the open alarms of a kind (§5.2: its condition switched off, <see cref="SensorAlarmEntity.SettingOff"/>). Not saved.</summary>
    public static async Task<List<SensorAlarmEntity>> EndAsync(PnmtdDbContext db, Guid sensorId, string kind, string endedBy, CancellationToken ct)
    {
        await LockAsync(db, sensorId, ct);
        var now = Clock.UtcNow;
        var ended = (await OpenAsync(db, sensorId, ct)).Where(a => a.Kind == kind).ToList();
        foreach (var alarm in ended)
        {
            alarm.EndedAt = now;
            alarm.EndedBy = endedBy;
        }
        return ended;
    }

    /// <summary>A kind's open alarms take a new level and code (its condition went from Warning to Failure, or back). Not saved.</summary>
    public static async Task<int> RelevelAsync(PnmtdDbContext db, Guid sensorId, string kind, AlarmLevel level, int code, CancellationToken ct)
    {
        await LockAsync(db, sensorId, ct);
        var changed = (await OpenAsync(db, sensorId, ct)).Where(a => a.Kind == kind && (a.Level != level || a.Code != code)).ToList();
        foreach (var alarm in changed)
        {
            alarm.Level = level;
            alarm.Code = code;
        }
        return changed.Count;
    }

    /// <summary>
    /// Acknowledges one open alarm, or all (<paramref name="alarmId"/> null), in the person's name (§5.6): they end, with who and the
    /// note. Returns the ended ones, newest first; none when there was nothing open. Not saved.
    /// </summary>
    public static async Task<List<SensorAlarmEntity>> AcknowledgeAsync(PnmtdDbContext db, Guid sensorId, Guid? alarmId, Guid? userId, string who, string? note,
        CancellationToken ct)
    {
        await LockAsync(db, sensorId, ct);
        var now = Clock.UtcNow;
        var ended = (await OpenAsync(db, sensorId, ct)).Where(a => alarmId is not { } one || a.Id == one).ToList();
        foreach (var alarm in ended)
        {
            alarm.EndedAt = now;
            alarm.EndedBy = SensorAlarmEntity.Acknowledged;
            alarm.AcknowledgedById = userId;
            alarm.AcknowledgedByName = Cuts.Cut(who, 300);
            alarm.Note = Cuts.CutOrNull(note, 500);
        }
        return ended;
    }

    /// <summary>
    /// The condition's message for open alarms (§5.2): the newest's words, plus "(and 2 more open)" when there are more. Stable while
    /// nothing new happens, so the event writer's dedupe keeps one row instead of one per heartbeat.
    /// </summary>
    public static string Message(IReadOnlyCollection<SensorAlarmEntity> open, SensorAlarmEntity shown) =>
        open.Count > 1 ? $"{shown.Message} (and {open.Count - 1} more open)" : shown.Message;

    /// <summary>The acknowledgement's words (§5.6): "Acknowledged by Anna Muster (amuster): 3 failed logins for root …; note: …".</summary>
    public static string AcknowledgedText(string who, IReadOnlyList<SensorAlarmEntity> ended, string? note)
    {
        var what = ended.Count == 1 ? ended[0].Message : $"{ended.Count} alarms, the newest: {ended[0].Message}";
        return Cuts.Cut($"Acknowledged by {who}: {what}{(string.IsNullOrWhiteSpace(note) ? "" : "; note: " + note.Trim())}", 1500);
    }

    /// <summary>Ended alarms older than <paramref name="days"/> go (§5.2: 180 days, like the logins). Open ones stay, however old.</summary>
    public static Task<int> RetentionAsync(PnmtdDbContext db, int days, DateTime now, CancellationToken ct) =>
        db.SensorAlarms.Where(a => a.EndedAt != null && a.EndedAt < now.AddDays(-Math.Max(7, days))).ExecuteDeleteAsync(ct);
}
