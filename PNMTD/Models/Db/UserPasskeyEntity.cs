using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PNMTD.Models.Db;

/// <summary>
/// A passkey or security key of a user (docs/more-features-2-plan.md §3.5): a WebAuthn credential with its public key, at most
/// <c>Auth__MaxPasskeys</c> per user. Adding, renaming, removing and resetting are audit events of their own (PasskeyAdded, …),
/// so the row itself is not: each sign-in moves its counter.
/// </summary>
[Table("user_passkeys")]
[NotAudited("passkeys: PasskeyAdded, PasskeyRenamed, PasskeyRemoved and PasskeysReset are logged by PasskeyService; a sign-in moves the counter")]
public class UserPasskeyEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public UserEntity User { get; set; } = null!;

    /// <summary>The credential ID the authenticator chose (at most 1023 bytes, WebAuthn §5.8.3), unique.</summary>
    [MaxLength(1023)]
    public byte[] CredentialId { get; set; } = [];

    /// <summary>The public key as the authenticator gave it: a COSE_Key (RFC 9052), ES256, EdDSA or RS256.</summary>
    public byte[] PublicKey { get; set; } = [];

    /// <summary>The COSE algorithm: -7 ES256, -8 EdDSA, -257 RS256.</summary>
    public int Algorithm { get; set; }

    /// <summary>The signature counter of the last use; 0 for authenticators that keep none (most synced passkeys).</summary>
    public long SignCount { get; set; }

    /// <summary>How the browser reaches it (usb, nfc, ble, internal, hybrid), sent back so it offers the right one.</summary>
    public string[] Transports { get; set; } = [];

    /// <summary>The authenticator's model (AAGUID); zero for most security keys under attestation "none".</summary>
    public Guid AaGuid { get; set; }

    [MaxLength(100)]
    public string Name { get; set; } = "";

    /// <summary>Whether it can be synced (the BE flag), and whether it is (BS, updated at each use).</summary>
    public bool IsBackupEligible { get; set; }

    public bool IsBackedUp { get; set; }

    /// <summary>Discoverable (a resident key): from the credProps extension; null when the browser didn't say.</summary>
    public bool? IsDiscoverable { get; set; }

    /// <summary>
    /// Whether it verified the user (PIN, biometrics) when it was added. Only such a key may sign in on its own, as a first factor;
    /// one without (a YubiKey without a PIN, a U2F key) is a second step after the password.
    /// </summary>
    public bool IsUserVerifying { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? LastUsedAt { get; set; }
}

/// <summary>
/// The sign-in's own secrets (docs/more-features-2-plan.md §3.3), one row: the key for the stand-in credential IDs a passkey sign-in
/// by name answers for an unknown user, so the answer doesn't tell who exists or has passkeys. Under Data Protection.
/// </summary>
[Table("auth_settings")]
[NotAudited("a generated key, never shown")]
public class AuthSettingsEntity
{
    [Key]
    public int Id { get; set; }

    public string? PasskeyStandInKeyProtected { get; set; }
}
