using System.Text.Json.Serialization;

namespace PNMTD.Api.V1.Contracts;

// Passkeys and security keys (docs/more-features-2-plan.md §3). The options and credentials have WebAuthn's JSON forms
// (PublicKeyCredentialCreationOptionsJSON, RegistrationResponseJSON, …): byte strings as base64url, the SPA turns them into buffers.

/// <summary><c>GET /auth/methods</c>: what the login page offers before anything is typed.</summary>
/// <param name="PasskeysAvailable">Passkeys work on this address (an RP ID configured, or localhost).</param>
/// <param name="PasskeyFirst">A passkey can sign in first, before or instead of the password (PasskeyAndOtp, …OrPasskeyOnly).</param>
public sealed record AuthMethods(bool PasskeysAvailable, bool PasskeyFirst);

public sealed record PasskeyRp(string Id, string Name);

public sealed record PasskeyUser(string Id, string Name, string DisplayName);

public sealed record PasskeyParam(string Type, int Alg);

public sealed record PasskeyDescriptor(string Type, string Id, IReadOnlyList<string> Transports);

public sealed record PasskeySelection(string ResidentKey, bool RequireResidentKey, string UserVerification);

public sealed record PasskeyExtensions(bool CredProps);

/// <summary>For <c>navigator.credentials.create()</c>: what PNMT asks of a new passkey (§3.4, §3.6).</summary>
public sealed record PasskeyCreationOptions(PasskeyRp Rp, PasskeyUser User, string Challenge, IReadOnlyList<PasskeyParam> PubKeyCredParams,
    int Timeout, IReadOnlyList<PasskeyDescriptor> ExcludeCredentials, PasskeySelection AuthenticatorSelection, string Attestation,
    PasskeyExtensions Extensions);

/// <summary>For <c>navigator.credentials.get()</c>: an empty <see cref="AllowCredentials"/> lets the browser offer discoverable passkeys.</summary>
public sealed record PasskeyRequestOptions(string Challenge, int Timeout, string RpId, IReadOnlyList<PasskeyDescriptor> AllowCredentials,
    string UserVerification);

/// <summary>A credential as the browser answers (<c>PublicKeyCredential.toJSON()</c>): a new one, or a sign-in's assertion.</summary>
public sealed class PasskeyCredential
{
    public string? Id { get; init; }

    public string? RawId { get; init; }

    public string? Type { get; init; }

    public PasskeyCredentialResponse? Response { get; init; }

    public PasskeyClientExtensionResults? ClientExtensionResults { get; init; }

    public string? AuthenticatorAttachment { get; init; }
}

public sealed class PasskeyCredentialResponse
{
    [JsonPropertyName("clientDataJSON")]
    public string? ClientDataJson { get; init; }

    /// <summary>Adding: the attestation object.</summary>
    public string? AttestationObject { get; init; }

    /// <summary>Adding: how the browser reaches the authenticator (usb, nfc, ble, internal, hybrid).</summary>
    public List<string>? Transports { get; init; }

    /// <summary>Signing in: the authenticator data, the signature and the user handle.</summary>
    public string? AuthenticatorData { get; init; }

    public string? Signature { get; init; }

    public string? UserHandle { get; init; }
}

public sealed class PasskeyClientExtensionResults
{
    public PasskeyCredProps? CredProps { get; init; }
}

/// <summary>The credProps extension (WebAuthn §10.4): whether the passkey is discoverable.</summary>
public sealed class PasskeyCredProps
{
    public bool? Rk { get; init; }
}

/// <summary><c>POST /auth/login/passkey/options</c>: a name lets security keys without a discoverable passkey sign in first too.</summary>
public sealed class PasskeyLoginOptionsRequest
{
    public string? Username { get; init; }
}

/// <summary><c>POST /auth/login/passkey</c>, <c>/auth/passkey/daily</c>: the browser's assertion.</summary>
public sealed class PasskeyAssertionRequest
{
    public PasskeyCredential? Credential { get; init; }
}

/// <summary>
/// Adding or removing a passkey asks who it is (§3.4) unless the session signed in within 10 minutes: the password, or in
/// PasskeyAndOtp the code.
/// </summary>
public sealed class PasskeyStepUpRequest
{
    public string? Password { get; init; }

    public string? Code { get; init; }
}

/// <summary><c>POST /account/passkeys</c>: the new credential and a name for it (default "Passkey n").</summary>
public sealed class PasskeyAddRequest
{
    public string? Name { get; init; }

    public PasskeyCredential? Credential { get; init; }
}

public sealed class PasskeyRenameRequest
{
    public string? Name { get; init; }
}

/// <summary>One of the user's passkeys. <see cref="IsUserVerifying"/> false: a second step only (a security key without a PIN).</summary>
public sealed record PasskeyItem(Guid Id, string Name, DateTime CreatedAt, DateTime? LastUsedAt, bool IsBackupEligible, bool IsBackedUp,
    bool? IsDiscoverable, bool IsUserVerifying, IReadOnlyList<string> Transports);

/// <summary>
/// <c>GET /account/passkeys</c>: the user's passkeys and the rules. <see cref="FreshUntil"/>: until then adding or removing one needs no
/// password; <see cref="StepUpWith"/>: what it asks for after that (password, or code).
/// </summary>
public sealed record PasskeyList(IReadOnlyList<PasskeyItem> Items, int Max, bool Available, string Mode, bool Required, DateTime? FreshUntil,
    string StepUpWith);
