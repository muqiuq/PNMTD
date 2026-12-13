using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Security;
using PNMTD.Models.Db;

namespace PNMTD.Auth;

/// <summary>
/// NextFactor: the sign-in goes on (<see cref="LoginOutcome.Step"/> says with what). PasskeyRequired: the password was right, but alone it
/// signs this user in nowhere (docs/more-features-2-plan.md §3.2). InvalidPasskey: an assertion that didn't verify.
/// </summary>
public enum LoginStatus { Success, InvalidCredentials, LockedOut, TotpRequired, InvalidCode, LoginExpired, NextFactor, PasskeyRequired, InvalidPasskey }

/// <summary>A sign-in step's outcome; <see cref="Factors"/> are those passed so far.</summary>
public sealed record LoginOutcome(LoginStatus Status, UserEntity? User = null, TimeSpan? RetryAfter = null,
    Passkeys.SignInFactor Factors = Passkeys.SignInFactor.None, Passkeys.SignInStep? Step = null);

/// <summary>
/// Auth:TotpPolicy (§4.6). Optional: the SPA suggests 2FA after a sign-in without it. The Required
/// policies answer every call but setting it up with 403 totp_setup_required until it is on.
/// </summary>
public enum TotpPolicy { Optional, RequiredForAdmins, Required }

/// <summary>
/// Sign-in (docs/webui-migration-plan.md §4.5, §4.7). The reasons for a failure go to the audit log
/// only; the client always hears invalid_credentials.
/// <list type="bullet">
/// <item>An unknown name is verified against a dummy hash, so it takes as long as a wrong password.</item>
/// <item>Each step adds a factor (the password, the code, a passkey) to the sign-in's ticket; <c>Auth__SignInFactors</c> says when they
///   are enough (docs/more-features-2-plan.md §3.2, <see cref="Passkeys.SignInPolicy"/>).</item>
/// <item>Lockout: 5 failures in a row, wrong passwords and wrong codes alike, lock the account for 5
///   minutes, then 10, 20, 40 and at most 60. Only a complete sign-in clears the count, so the right
///   password does not buy more guesses at the code. An admin's unlock, a password or 2FA reset clear it too.</item>
/// <item>A hash with fewer iterations than today's (the WebApp's 10,000) is replaced at the next success.</item>
/// </list>
/// </summary>
public sealed class AuthService(PnmtdDbContext db, UserAccounts accounts, TotpSecrets secrets, Passkeys.PasskeySettings? passkeySettings = null)
{
    private readonly Passkeys.PasskeySettings settings = passkeySettings ?? new Passkeys.PasskeySettings(new ConfigurationBuilder().Build());

    public const int FailuresBeforeLockout = 5;

    public static TimeSpan LockoutFor(int previousLockouts) =>
        TimeSpan.FromMinutes(Math.Min(60, 5 << Math.Min(previousLockouts, 4)));

    public Task<LoginOutcome> LoginAsync(string? username, string? password, AuditContext audit, CancellationToken ct = default) =>
        LoginAsync(username, password, audit, null, ct);

    /// <summary>The password, as the first step or after a passkey (<paramref name="ticket"/>, when it is the same user's).</summary>
    public async Task<LoginOutcome> LoginAsync(string? username, string? password, AuditContext audit, SignInTicket? ticket, CancellationToken ct = default)
    {
        var typed = (username ?? "").Trim();
        var normalized = UserAccounts.Normalize(typed);
        var user = normalized.Length == 0 ? null : await db.Users.SingleOrDefaultAsync(u => u.NormalizedUsername == normalized, ct);
        var now = Clock.UtcNow;

        if (user?.LockoutEnd is { } lockedUntil && lockedUntil > now)
        {
            accounts.Log(AuditEvents.LoginFailed, user, audit, "locked out");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.LockedOut, RetryAfter: lockedUntil - now);
        }

        var passwordValid = PasswordHasher.Verify(password, user?.PasswordHash ?? PasswordHasher.DummyHash) && user is not null;
        var failure = user is null ? "unknown user"
            : !passwordValid ? "wrong password"
            : !user.IsActive ? "inactive"
            : user.TemporaryPasswordExpiresAt is { } expires && expires < now ? "temporary password expired"
            : null;
        if (failure is not null)
        {
            accounts.Log(AuditEvents.LoginFailed, user, audit, failure, typed.Length > 128 ? typed[..128] : typed);
            if (user is not null && !passwordValid)
            {
                CountFailure(user, audit, now);
            }
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidCredentials);
        }

        var detail = (string?)null;
        if (PasswordHasher.NeedsRehash(user!.PasswordHash))
        {
            user.PasswordHash = PasswordHasher.Hash(password!);
            detail = "password hash upgraded";
        }
        var factors = ticket is { } t && t.UserId == user.Id && t.Stamp == user.SecurityStamp
            ? t.Factors | Passkeys.SignInFactor.Password
            : Passkeys.SignInFactor.Password;
        return await ContinueAsync(user, factors, audit, detail, ct);
    }

    /// <summary>
    /// After a step: done (sign in, log it, clear the failures), or the factors that may follow. The audit log gets the outcome of the
    /// last step only. A password that alone leads nowhere (only a passkey signs in) is PasskeyRequired, and no failure.
    /// </summary>
    private async Task<LoginOutcome> ContinueAsync(UserEntity user, Passkeys.SignInFactor factors, AuditContext audit, string? detail, CancellationToken ct)
    {
        var step = Passkeys.SignInPolicy.Evaluate(settings.Mode, await Passkeys.PasskeyService.FactorsAsync(db, user, ct), factors);
        if (!step.Accepted)
        {
            accounts.Log(AuditEvents.LoginFailed, user, audit, factors == Passkeys.SignInFactor.Password
                ? "the password alone doesn't sign in: a passkey is needed" : "these factors don't sign in");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(factors == Passkeys.SignInFactor.Password ? LoginStatus.PasskeyRequired : LoginStatus.LoginExpired, user, Factors: factors);
        }
        if (!step.Done)
        {
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.NextFactor, user, Factors: factors, Step: step);
        }
        UserAccounts.Unlock(user);
        user.LastLoginAt = Clock.UtcNow;
        var how = Passkeys.SignInPolicy.Describe(factors);
        accounts.Log(AuditEvents.LoginSucceeded, user, audit, detail is null ? how : how is null ? detail : $"{how}, {detail}");
        await accounts.SaveAsync(ct);
        return new LoginOutcome(LoginStatus.Success, user, Factors: factors, Step: step);
    }

    /// <summary>
    /// Step 2: the code, for the user and stamp of the pnmt.2fa ticket. A wrong or reused code counts
    /// towards the lockout like a wrong password. LoginExpired: the user changed in between (a new
    /// stamp, deactivated, 2FA reset), so the sign-in starts again with the password.
    /// </summary>
    public Task<LoginOutcome> LoginTotpAsync(Guid userId, string stamp, string? code, AuditContext audit, CancellationToken ct = default) =>
        LoginTotpAsync(new SignInTicket(userId, stamp, Passkeys.SignInFactor.Password), code, audit, ct);

    public async Task<LoginOutcome> LoginTotpAsync(SignInTicket ticket, string? code, AuditContext audit, CancellationToken ct = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == ticket.UserId, ct);
        if (user is null || !user.IsActive || !user.IsTotpEnabled || user.SecurityStamp != ticket.Stamp)
        {
            return new LoginOutcome(LoginStatus.LoginExpired);
        }
        if (await CheckCodeAsync(user, code, audit, null, ct) is { } refused)
        {
            return refused;
        }
        return await ContinueAsync(user, ticket.Factors | Passkeys.SignInFactor.Otp, audit, null, ct);
    }

    /// <summary>
    /// A passkey's step (docs/more-features-2-plan.md §3.3): first (no <paramref name="ticket"/>, it must verify the user) or after the
    /// password or the code. A failed assertion counts towards the lockout like a wrong code; an unknown credential counts for nobody.
    /// </summary>
    public async Task<LoginOutcome> LoginPasskeyAsync(SignInTicket? ticket, PNMTD.Api.V1.Contracts.PasskeyCredential? credential,
        Passkeys.PasskeyChallenges.Challenge? challenge, Passkeys.PasskeyService passkeys, HttpRequest request, AuditContext audit, CancellationToken ct = default)
    {
        if (challenge is null)
        {
            return new LoginOutcome(LoginStatus.LoginExpired);
        }
        var passkey = await passkeys.FindAsync(credential, ct);
        if (passkey is null)
        {
            accounts.Log(AuditEvents.LoginFailed, null, audit, "an unknown passkey");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidPasskey);
        }
        var user = passkey.User;
        if (ticket is not null && (ticket.UserId != user.Id || ticket.Stamp != user.SecurityStamp))
        {
            return new LoginOutcome(LoginStatus.LoginExpired);
        }
        var now = Clock.UtcNow;
        if (user.LockoutEnd is { } lockedUntil && lockedUntil > now)
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, audit, "locked out");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.LockedOut, RetryAfter: lockedUntil - now);
        }
        if (!user.IsActive)
        {
            accounts.Log(AuditEvents.LoginFailed, user, audit, "inactive");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidPasskey);
        }
        var factors = ticket?.Factors ?? Passkeys.SignInFactor.None;
        try
        {
            // Without the password before it, a passkey signs in only when it verified the user (§3.2).
            passkeys.Verify(passkey, credential!, challenge, requireUserVerification: !factors.HasFlag(Passkeys.SignInFactor.Password), request);
        }
        catch (Passkeys.WebAuthnException ex)
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, audit, $"\"{passkey.Name}\": {ex.Message}");
            CountFailure(user, audit, now);
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidPasskey);
        }
        return await ContinueAsync(user, factors | Passkeys.SignInFactor.Passkey, audit, null, ct);
    }

    /// <summary>The day's confirmation with a passkey instead of the code (§3.3): one of the user's own, user verification preferred.</summary>
    public async Task<LoginOutcome> ConfirmDailyPasskeyAsync(Guid userId, PNMTD.Api.V1.Contracts.PasskeyCredential? credential,
        Passkeys.PasskeyChallenges.Challenge? challenge, Passkeys.PasskeyService passkeys, HttpRequest request, AuditContext audit, CancellationToken ct = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !user.IsActive)
        {
            return new LoginOutcome(LoginStatus.LoginExpired);
        }
        var passkey = challenge is null || challenge.UserId != userId ? null : await passkeys.FindAsync(credential, ct);
        if (passkey is null || passkey.UserId != userId)
        {
            return new LoginOutcome(LoginStatus.InvalidPasskey);
        }
        var now = Clock.UtcNow;
        if (user.LockoutEnd is { } lockedUntil && lockedUntil > now)
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, audit, "locked out (the day's confirmation)");
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.LockedOut, RetryAfter: lockedUntil - now);
        }
        try
        {
            passkeys.Verify(passkey, credential!, challenge!, requireUserVerification: false, request);
        }
        catch (Passkeys.WebAuthnException ex)
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, audit, $"\"{passkey.Name}\": {ex.Message} (the day's confirmation)");
            CountFailure(user, audit, now);
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidPasskey);
        }
        UserAccounts.Unlock(user);
        accounts.Log(AuditEvents.TotpDailyConfirmed, user, audit, "with passkey");
        await accounts.SaveAsync(ct);
        return new LoginOutcome(LoginStatus.Success, user);
    }

    /// <summary>
    /// The day's code (docs/mcp-plan.md §3.3), for a session that is signed in: the checks and the lockout of step 2.
    /// LoginExpired: the user has no 2FA any more, or is gone.
    /// </summary>
    public async Task<LoginOutcome> ConfirmDailyTotpAsync(Guid userId, string? code, AuditContext audit, CancellationToken ct = default)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null || !user.IsActive || !user.IsTotpEnabled)
        {
            return new LoginOutcome(LoginStatus.LoginExpired);
        }
        if (await CheckCodeAsync(user, code, audit, "the day's code", ct) is { } refused)
        {
            return refused;
        }
        accounts.Log(AuditEvents.TotpDailyConfirmed, user, audit, null);
        await accounts.SaveAsync(ct);
        return new LoginOutcome(LoginStatus.Success, user);
    }

    /// <summary>Null when the code is right (then it is used up, and the count of failures cleared); otherwise why not, saved.</summary>
    private async Task<LoginOutcome?> CheckCodeAsync(UserEntity user, string? code, AuditContext audit, string? what, CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var suffix = what is null ? "" : $" ({what})";
        if (user.LockoutEnd is { } lockedUntil && lockedUntil > now)
        {
            accounts.Log(AuditEvents.TotpFailed, user, audit, "locked out" + suffix);
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.LockedOut, RetryAfter: lockedUntil - now);
        }
        var secret = secrets.Unprotect(user.TotpSecretProtected);
        long step = 0;
        var check = secret is null ? TotpCheck.Invalid : TotpService.Check(secret, code, now, user.TotpLastUsedStep, out step);
        if (check != TotpCheck.Valid)
        {
            accounts.Log(AuditEvents.TotpFailed, user, audit,
                (secret is null ? "secret unreadable (Data Protection keys lost?)" : check == TotpCheck.Reused ? "code already used" : "wrong code") + suffix);
            CountFailure(user, audit, now);
            await accounts.SaveAsync(ct);
            return new LoginOutcome(LoginStatus.InvalidCode);
        }
        user.TotpLastUsedStep = step;
        UserAccounts.Unlock(user);
        return null;
    }

    private void CountFailure(UserEntity user, AuditContext audit, DateTime now)
    {
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= FailuresBeforeLockout)
        {
            var duration = LockoutFor(user.LockoutCount);
            user.LockoutEnd = now + duration;
            user.LockoutCount++;
            user.FailedLoginCount = 0;
            accounts.Log(AuditEvents.LockedOut, user, audit, $"{duration.TotalMinutes:0} minutes");
        }
    }

    /// <summary>The flags the SPA acts on after sign-in and on every reload (§4.5).</summary>
    public static (bool MustChangePassword, bool TotpSetupRequired, bool TotpSetupSuggested) Flags(UserEntity user, TotpPolicy policy)
    {
        var required = !user.IsTotpEnabled && TotpRequired(policy, user.IsAdmin);
        return (user.MustChangePassword, required, !user.IsTotpEnabled && !required);
    }

    /// <summary>
    /// The flags with passkeys (docs/more-features-2-plan.md §3.2): a passkey to add first, and no 2FA suggestion for someone who has a
    /// passkey as their second step.
    /// </summary>
    public static async Task<PNMTD.Api.V1.Contracts.SessionFlags> FlagsAsync(PnmtdDbContext db, UserEntity user, TotpPolicy policy,
        Passkeys.PasskeySettings settings, CancellationToken ct = default)
    {
        var (mustChange, totpRequired, totpSuggested) = Flags(user, policy);
        var factors = await Passkeys.PasskeyService.FactorsAsync(db, user, ct);
        return new PNMTD.Api.V1.Contracts.SessionFlags(mustChange, totpRequired, totpSuggested && !factors.HasPasskey,
            Passkeys.SignInPolicy.PasskeySetupRequired(settings, user.IsAdmin, factors));
    }

    /// <summary>RequiredForAdmins means the admin flag; groups don't change it (docs/audit-redmine-zabbix-plan.md §5.2).</summary>
    public static bool TotpRequired(TotpPolicy policy, bool isAdmin) =>
        policy == TotpPolicy.Required || (policy == TotpPolicy.RequiredForAdmins && isAdmin);

    public static TotpPolicy Policy(IConfiguration configuration) =>
        Enum.TryParse<TotpPolicy>(configuration["Auth:TotpPolicy"], ignoreCase: true, out var policy) ? policy : TotpPolicy.Optional;
}

/// <summary>
/// What a session is checked against on every request (§4.7): the user's stamp and active state, cached for up to a
/// minute, and what it may do: the admin flag and the levels of its groups (docs/audit-redmine-zabbix-plan.md §5.4). The 2FA state decides whether a required setup is still pending. This server forgets an entry the moment it changes the user,
/// so its own changes end sessions at once; a `pnmtd users …` command (another process) takes up to
/// the minute.
/// </summary>
public sealed class SessionCache(IMemoryCache cache)
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(1);

    public sealed record Entry(string Stamp, bool IsActive, bool IsTotpEnabled, Rights.UserRights Rights, bool HasPasskey = false,
        bool HasVerifyingPasskey = false);

    /// <summary>The user's entry from the database: the flag, and the highest level their groups give per area.</summary>
    public static async Task<Entry?> LoadAsync(PnmtdDbContext db, Guid id)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new
            {
                u.SecurityStamp, u.IsActive, u.IsTotpEnabled, u.IsAdmin,
                HasPasskey = u.Passkeys.Any(), HasVerifyingPasskey = u.Passkeys.Any(p => p.IsUserVerifying),
            }).SingleOrDefaultAsync();
        if (user is null)
        {
            return null;
        }
        var levels = await db.UserGroups.AsNoTracking().Where(m => m.UserId == id)
            .SelectMany(m => m.Group.Rights).Select(r => new { r.Area, r.Level }).ToListAsync();
        return new Entry(user.SecurityStamp, user.IsActive, user.IsTotpEnabled,
            new Rights.UserRights(user.IsAdmin, Rights.UserRights.Combine(levels.Select(l => (l.Area, l.Level)))), user.HasPasskey, user.HasVerifyingPasskey);
    }

    public async Task<Entry?> GetAsync(Guid userId, Func<Task<Entry?>> load) =>
        await cache.GetOrCreateAsync(Key(userId), e =>
        {
            e.AbsoluteExpirationRelativeToNow = CacheFor;
            return load();
        });

    public void Forget(Guid userId) => cache.Remove(Key(userId));

    private static string Key(Guid userId) => $"session:{userId}";

    /// <summary>
    /// The cookie handler's OnValidatePrincipal: a session whose user changed is signed out. A session
    /// that Auth:TotpPolicy requires 2FA of, while the user has none, gets the
    /// <see cref="SessionClaims.TotpSetupPending"/> claim for this request.
    /// </summary>
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var userId = principal?.UserId();
        var stamp = principal?.FindFirstValue(SessionClaims.SecurityStamp);
        Entry? entry = null;
        if (userId is { } id && stamp is not null)
        {
            var services = context.HttpContext.RequestServices;
            entry = await services.GetRequiredService<SessionCache>().GetAsync(id, () => LoadAsync(services.GetRequiredService<PnmtdDbContext>(), id));
        }
        if (entry is null || !entry.IsActive || entry.Stamp != stamp)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        var identity = (ClaimsIdentity)principal!.Identity!;
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptionsMonitor<AuthOptions>>().CurrentValue;
        var now = Clock.UtcNow;
        var signedIn = SessionRules.Time(principal, SessionClaims.SignedIn);
        var totpAt = SessionRules.Time(principal, SessionClaims.TotpAt);
        if (signedIn is null)
        {
            // A session from before 1.6 (docs/mcp-plan.md §3.3): signed in, with the code, as of now. Nobody is signed
            // out by the update; the first daily code is due at the next reset.
            signedIn = now;
            identity.AddClaim(SessionRules.TimeClaim(SessionClaims.SignedIn, now));
            if (entry.IsTotpEnabled && totpAt is null)
            {
                totpAt = now;
                identity.AddClaim(SessionRules.TimeClaim(SessionClaims.TotpAt, now));
            }
            context.ShouldRenew = true;
        }
        if (SessionRules.LoginEnds(signedIn.Value, options) is { } ends && ends <= now)
        {
            context.HttpContext.Items[SessionRules.LoginExpiredItem] = true;
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }
        foreach (var claim in identity.Claims.Where(c => c.Type is SessionClaims.TotpSetupPending or SessionClaims.TotpDue or SessionClaims.Admin
            or SessionClaims.Right or ClaimTypes.Role or SessionClaims.PasskeySetupPending).ToList())
        {
            identity.RemoveClaim(claim);
        }
        identity.AddClaims(entry.Rights.Claims());
        var policy = AuthService.Policy(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>());
        if (!entry.IsTotpEnabled && AuthService.TotpRequired(policy, entry.Rights.IsAdmin))
        {
            identity.AddClaim(new Claim(SessionClaims.TotpSetupPending, "true"));
        }
        var passkeySettings = context.HttpContext.RequestServices.GetRequiredService<Passkeys.PasskeySettings>();
        if (Passkeys.SignInPolicy.PasskeySetupRequired(passkeySettings, entry.Rights.IsAdmin,
            new Passkeys.UserFactors(entry.IsTotpEnabled, entry.HasPasskey, entry.HasVerifyingPasskey)))
        {
            identity.AddClaim(new Claim(SessionClaims.PasskeySetupPending, "true"));
        }
        // The day's confirmation (docs/mcp-plan.md §3.3): the code or a passkey (docs/more-features-2-plan.md §3.3), for a session that
        // signed in with one of them. A session of 2FA without the time (from before 1.6) is due at once.
        if (options.TotpDays > 0 && ((entry.IsTotpEnabled && totpAt is null)
            || ((entry.IsTotpEnabled || entry.HasPasskey) && totpAt is { } at && SessionRules.TotpDue(at, options) <= now)))
        {
            identity.AddClaim(new Claim(SessionClaims.TotpDue, "true"));
        }
    }
}
