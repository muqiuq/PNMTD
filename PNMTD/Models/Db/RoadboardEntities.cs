using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using PNMTD.Api.V1.Contracts;

namespace PNMTD.Models.Db;

// The roadboard (docs/roadboard-plan.md §13): PNMT on the phone, at /pnmt-road/. One configuration (one row), the devices people connect
// with a one-time link, the links, and the status line (one row).

/// <summary>The roadboard's configuration (§6): one JSON document, one row, validated on save.</summary>
[Table("roadboard_config")]
[Audited]
public class RoadboardConfigEntity
{
    public const int SingletonId = 1;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; } = SingletonId;

    /// <summary>§6. The audit entry carries a summary of its changes instead (§15.2).</summary>
    [Column(TypeName = "jsonb")]
    [AuditIgnore]
    public string Document { get; set; } = "{}";

    /// <summary>Raised by each save: a save from an older one is an edit conflict.</summary>
    [AuditIgnore]
    public int Revision { get; set; }

    [AuditIgnore]
    public DateTime UpdatedAt { get; set; }

    [AuditIgnore]
    public Guid? UpdatedBy { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? UpdatedByName { get; set; }
}

/// <summary>
/// A connected device (§5.4, §5.5, §5.7): one browser or installed app of one person, found by its cookie's hash, with its lock.
/// </summary>
[Table("roadboard_devices")]
[Audited]
public class RoadboardDeviceEntity
{
    public const int MaxName = 40;

    [Key]
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(MaxName)]
    public string Name { get; set; } = "";

    /// <summary>The device cookie's SHA-256, lower-case hex: what a request is looked up by.</summary>
    [MaxLength(64)]
    [AuditIgnore]
    public string SecretHash { get; set; } = "";

    [AuditIgnore]
    public DateTime ConnectedAt { get; set; }

    [MaxLength(64)]
    [AuditIgnore]
    public string? ConnectedFromAddress { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? ConnectedAgent { get; set; }

    /// <summary>The device that made the link this one connected with (§5.3); removing it removes this one too.</summary>
    [AuditIgnore]
    public Guid? ConnectedByDeviceId { get; set; }

    [AuditIgnore]
    public DateTime? LastSeenAt { get; set; }

    [MaxLength(64)]
    [AuditIgnore]
    public string? LastSeenAddress { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? LastSeenAgent { get; set; }

    /// <summary>When the cookie was last sent again (once a day, §5.4).</summary>
    [AuditIgnore]
    public DateTime? CookieRenewedAt { get; set; }

    public RoadLockKind LockKind { get; set; }

    /// <summary>The PIN, as a password hash (§5.7).</summary>
    [AuditIgnore]
    public string? LockPinHash { get; set; }

    /// <summary>The biometric credential (WebAuthn): its id, its COSE public key and counter. Not a passkey: it signs in nowhere.</summary>
    [AuditIgnore]
    public byte[]? LockCredentialId { get; set; }

    [AuditIgnore]
    public byte[]? LockPublicKey { get; set; }

    [AuditIgnore]
    public long LockSignCount { get; set; }

    /// <summary>Minutes after the last request the unlock ends (0: at once, when the app goes to the background).</summary>
    public int LockAfterMinutes { get; set; } = 5;

    /// <summary>Wrong PINs in a row; ten remove the device.</summary>
    [AuditIgnore]
    public int LockFailures { get; set; }

    [AuditIgnore]
    public DateTime? LockBlockedUntil { get; set; }

    /// <summary>The unlock cookie's SHA-256 and its end; the end slides with each request.</summary>
    [MaxLength(64)]
    [AuditIgnore]
    public string? UnlockHash { get; set; }

    [AuditIgnore]
    public DateTime? UnlockUntil { get; set; }

    /// <summary>The challenge for biometrics: one use, valid 24 hours, so the app can unlock without a connection (§5.7).</summary>
    [MaxLength(64)]
    [AuditIgnore]
    public string? LockChallenge { get; set; }

    [AuditIgnore]
    public DateTime? LockChallengeUntil { get; set; }
}

/// <summary>A one-time link (§5.2): found by its code's hash, never kept in clear.</summary>
[Table("roadboard_links")]
[NotAudited("the events are audited: made, used, withdrawn, refused")]
public class RoadboardLinkEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(64)]
    public string CodeHash { get; set; } = "";

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public Guid? CreatedByDeviceId { get; set; }

    public DateTime? UsedAt { get; set; }

    public Guid? UsedByDeviceId { get; set; }

    public DateTime? WithdrawnAt { get; set; }
}

/// <summary>The status line (§8): one row; no text means empty.</summary>
[Table("roadboard_status")]
[Audited]
public class RoadboardStatusEntity
{
    public const int SingletonId = 1;

    public const int MaxText = 300;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; } = SingletonId;

    [MaxLength(MaxText)]
    public string? Text { get; set; }

    public BoardMessageKind Kind { get; set; } = BoardMessageKind.Information;

    public DateTime? Until { get; set; }

    public RoadStatusSource Source { get; set; }

    [AuditIgnore]
    public DateTime? SetAt { get; set; }

    [AuditIgnore]
    public Guid? SetBy { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? SetByName { get; set; }

    [AuditIgnore]
    public long? DecisionId { get; set; }

    [AuditIgnore]
    public Guid? CaseId { get; set; }

    [AuditIgnore]
    public Guid? ApprovedById { get; set; }

    [MaxLength(200)]
    [AuditIgnore]
    public string? ApprovedByName { get; set; }
}
