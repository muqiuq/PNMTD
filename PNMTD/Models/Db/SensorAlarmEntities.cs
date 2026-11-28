using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace PNMTD.Models.Db;

/// <summary>A condition's level (docs/fix-run1-plan.md §5.3): off, or raised as a warning (the 9xx twin) or a failure. An alarm is never Off.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AlarmLevel>))]
public enum AlarmLevel { Off, Warning, Failure }

/// <summary>
/// An open or ended alarm of a sensor (docs/fix-run1-plan.md §5.2): a one-off problem that keeps the sensor bad until a person
/// acknowledges it. Servers' bursts of failed logins, critical entries, unregistered keys and logins; routers' logins later (§6.2). One
/// open alarm per kind and key (a repeat adds to <see cref="Count"/>); it never clears by itself, only an acknowledgement or its
/// condition switched off ends it (<see cref="EndedBy"/>). Ended ones are kept 180 days.
/// </summary>
[Table("sensor_alarms")]
[NotAudited("a sensor's alarms are operational state; acknowledging one is an audit entry of its own")]
public class SensorAlarmEntity
{
    /// <summary><see cref="EndedBy"/>: a person acknowledged it (§5.6).</summary>
    public const string Acknowledged = "acknowledged";

    /// <summary><see cref="EndedBy"/>: its condition was switched off (§5.2).</summary>
    public const string SettingOff = "setting-off";

    [Key]
    public Guid Id { get; set; }

    public Guid SensorId { get; set; }

    /// <summary><c>failed-logins</c>, <c>critical-entry</c>, <c>key-added</c>, <c>login</c> (<see cref="Alarms.SensorAlarmKinds"/>).</summary>
    [MaxLength(40)]
    public string Kind { get; set; } = "";

    /// <summary>What makes two occurrences one alarm: the source and account, the entry's provider and id, the key's fingerprint.</summary>
    [MaxLength(300)]
    public string Key { get; set; } = "";

    public AlarmLevel Level { get; set; }

    /// <summary>The failure code, or its warning twin (§3.4).</summary>
    public int Code { get; set; }

    /// <summary>The newest occurrence's words.</summary>
    [MaxLength(1000)]
    public string Message { get; set; } = "";

    public DateTime RaisedAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public int Count { get; set; } = 1;

    public DateTime? EndedAt { get; set; }

    /// <summary><see cref="Acknowledged"/> or <see cref="SettingOff"/>.</summary>
    [MaxLength(20)]
    public string? EndedBy { get; set; }

    public Guid? AcknowledgedById { get; set; }

    /// <summary>"Anna Muster (amuster)", as the event names the person.</summary>
    [MaxLength(300)]
    public string? AcknowledgedByName { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }
}

/// <summary>
/// A platform's settings for servers that join (docs/fix-run1-plan.md §5.7): the conditions and login warnings
/// (<see cref="Alarms.ServerAlarmSettings"/>, jsonb) and, for Linux, the OS update switches. A join copies them; afterwards a server's
/// own settings are independent of them. One row per platform, filled by the migration FixRun1ServerAlarms.
/// </summary>
[Table("agent_setting_defaults")]
[Audited]
public class AgentSettingDefaultsEntity
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public Lib.Agent.AgentPlatform Platform { get; set; }

    [Column(TypeName = "jsonb")]
    public string AlarmSettings { get; set; } = "{}";

    /// <summary>Linux only, as <see cref="AgentEntity.OsUpdatesEnabled"/>.</summary>
    public bool OsUpdatesEnabled { get; set; } = true;

    public bool HighRiskEvents { get; set; } = true;

    public bool UpdateFailedEvents { get; set; } = true;

    [AuditIgnore]
    public DateTime? ChangedAt { get; set; }

    [AuditIgnore]
    [MaxLength(200)]
    public string? ChangedByName { get; set; }
}
