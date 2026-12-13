using PNMTD.Auth.Rights;
namespace PNMTD.Api.V1.Contracts;

/// <summary><c>POST /auth/login</c>.</summary>
public sealed class LoginRequest
{
    public string? Username { get; init; }

    public string? Password { get; init; }
}

/// <summary><c>POST /auth/login/totp</c>: the code from the authenticator app (6 digits, spaces allowed).</summary>
public sealed class TotpCodeRequest
{
    public string? Code { get; init; }
}

/// <summary>
/// After a login step: <c>next</c> is <c>done</c> (signed in, <see cref="User"/> and <see cref="Flags"/> set), <c>totp</c> (the code is
/// next, within 5 minutes, at <c>/auth/login/totp</c>), <c>passkey</c> (a passkey, at <c>/auth/login/passkey</c>), <c>password</c>, or
/// <c>choose</c>: one of <see cref="Options"/> (docs/more-features-2-plan.md §3.3). <see cref="Options"/> is set for <c>choose</c> only.
/// </summary>
public sealed record LoginResponse(string Next, CurrentUser? User, SessionFlags? Flags, IReadOnlyList<string>? Options = null);

/// <summary>
/// <c>GET /auth/me</c>: who is signed in, and what they may do: the admin flag, or the level per area their groups give
/// (docs/audit-redmine-zabbix-plan.md §5.4). It also issues the XSRF-TOKEN cookie for unsafe calls.
/// </summary>
public sealed record CurrentUser(Guid Id, string Username, string DisplayName, bool IsAdmin, IReadOnlyDictionary<Area, Level> Rights,
    bool IsTotpEnabled, string? DesignId, int PasskeyCount = 0);

/// <summary><c>PUT /account/design</c> (docs/user-designs-plan.md §5): a design's id, or <c>default</c> or null for Default.</summary>
public sealed record AccountDesignRequest(string? DesignId);

/// <summary>The design saved: its id, null for Default.</summary>
public sealed record AccountDesignItem(string? DesignId);

/// <summary>
/// What the SPA must do before anything else: change the password (every other call is 403
/// must_change_password until then), set up 2FA because the policy requires it, or offer to, or add a passkey
/// (403 passkey_setup_required, docs/more-features-2-plan.md §3.2).
/// </summary>
public sealed record SessionFlags(bool MustChangePassword, bool TotpSetupRequired, bool TotpSetupSuggested, bool PasskeySetupRequired = false);

/// <summary>
/// The session's own clock (docs/mcp-plan.md §3.3). <see cref="TotpDue"/>: the day's code is due, every other call is
/// 403 totp_due until it is entered at <c>/auth/totp/daily</c>. <see cref="SignedInUntil"/>: when the password is asked
/// for again, null when <c>Auth__LoginDays</c> is 0.
/// </summary>
public sealed record SessionTimes(bool TotpDue, DateTime? SignedInUntil);

public sealed record MeResponse(CurrentUser User, SessionFlags Flags, SessionTimes Session);

/// <summary><c>POST /account/password</c>: the current password and a new one (10 to 256 characters).</summary>
public sealed class ChangePasswordRequest
{
    public string? CurrentPassword { get; init; }

    public string? NewPassword { get; init; }
}

/// <summary>
/// <c>POST /account/totp/setup</c>: a new secret for the authenticator app, as a QR code
/// (<see cref="OtpauthUri"/>) or typed (<see cref="Secret"/>, Base32). It turns 2FA on only when
/// <c>/account/totp/confirm</c> gets a code from it before <see cref="ExpiresAt"/>.
/// </summary>
public sealed record TotpSetup(string Secret, string OtpauthUri, DateTime ExpiresAt);

/// <summary><c>POST /account/totp/disable</c>: the password and a current code.</summary>
public sealed class TotpDisableRequest
{
    public string? Password { get; init; }

    public string? Code { get; init; }
}

/// <summary>
/// A user as admins see it. LockedUntil is set while a lockout lasts. <see cref="SshKeys"/>: the keys registered for the user in the
/// key manager (docs/linux-sensor-plan.md §6.4).
/// </summary>
public sealed record UserItem(
    Guid Id,
    string Username,
    string DisplayName,
    bool IsAdmin,
    IReadOnlyList<Ref> Groups,
    bool IsActive,
    bool IsTotpEnabled,
    bool MustChangePassword,
    DateTime? TemporaryPasswordExpiresAt,
    DateTime? LockedUntil,
    int FailedLoginCount,
    DateTime CreatedAt,
    DateTime? LastLoginAt,
    DateTime? PasswordChangedAt,
    int SshKeys = 0,
    DateTime? LastSeenAt = null,
    int PasskeyCount = 0);

/// <summary><c>POST /users</c>: the new user gets a temporary password, which the response shows once.</summary>
public sealed class CreateUserRequest
{
    public string? Username { get; init; }

    public string? DisplayName { get; init; }

    public bool IsAdmin { get; init; }

    public List<Guid>? GroupIds { get; init; }
}

/// <summary><c>PUT /users/{id}</c>. The username stays.</summary>
public sealed class UpdateUserRequest
{
    public string? DisplayName { get; init; }

    /// <summary>Unchanged when missing.</summary>
    public bool? IsAdmin { get; init; }

    public bool IsActive { get; init; } = true;

    /// <summary>Unchanged when missing.</summary>
    public List<Guid>? GroupIds { get; init; }
}

/// <summary>A temporary password: shown once, valid until <see cref="ExpiresAt"/>, changed at the next sign-in.</summary>
public sealed record TemporaryPassword(string Password, DateTime ExpiresAt);

public sealed record CreatedUser(UserItem User, TemporaryPassword TemporaryPassword);



/// <summary><c>GET /users</c>: newest sign-in, admins, and members of a group.</summary>
public sealed class UserQuery : PageQuery
{
    public Guid? GroupId { get; set; }
}
