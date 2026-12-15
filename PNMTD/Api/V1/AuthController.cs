using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Passkeys;
using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1;

/// <summary>Sign-in and sign-out (docs/webui-migration-plan.md §4.5, §4.9).</summary>
[Route("api/v1/auth")]
[Authorize]
public sealed class AuthController(AuthService auth, UserAccounts accounts, TotpSecrets secrets, PnmtdDbContext db,
    IConfiguration configuration, Microsoft.Extensions.Options.IOptionsMonitor<AuthOptions> authOptions, PasskeyService passkeys,
    PasskeySettings passkeySettings, PasskeyChallenges challenges) : V1ControllerBase
{
    /// <summary>
    /// Anonymous: what the login page offers before anything is typed (docs/more-features-2-plan.md §3.7): whether passkeys work on this
    /// address, and whether one may sign in first.
    /// </summary>
    [HttpGet("methods")]
    [AllowAnonymous]
    public AuthMethods Methods()
    {
        var available = passkeySettings.AvailableFor(Request);
        return new AuthMethods(available, available && passkeySettings.PasskeyFirst);
    }

    /// <summary>
    /// The password. 200 <c>{ next: "done" }</c> with the session cookie, or what comes next (<c>totp</c>, <c>passkey</c>, <c>choose</c>)
    /// with the pnmt.2fa cookie (docs/more-features-2-plan.md §3.3); 401 invalid_credentials (also for an unknown user, an inactive one or
    /// an expired temporary password); 401 passkey_required when the password alone signs this account in nowhere; 429 locked_out with
    /// Retry-After. After a passkey (the pnmt.2fa cookie), it is the same sign-in's next step.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [SkipCsrf]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("logged by AuthService: LoginSucceeded, LoginFailed, LockedOut")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var ticket = secrets.ReadTicket(Request.Cookies[AuthSetup.TwoFactorCookieName]);
        var outcome = await auth.LoginAsync(request.Username, request.Password, AuditContext.From(HttpContext), ticket, ct);
        return await AfterStepAsync(outcome, keepTicketOnFailure: true);
    }

    /// <summary>
    /// A step's answer: signed in (the ticket goes), the next step (a new ticket with the factors so far), or refused. A wrong code or
    /// passkey keeps the ticket, so the user can try again within the 5 minutes.
    /// </summary>
    private async Task<LoginResponse> AfterStepAsync(LoginOutcome outcome, bool keepTicketOnFailure)
    {
        switch (outcome.Status)
        {
            case LoginStatus.Success:
                Response.Cookies.Delete(AuthSetup.TwoFactorCookieName, TwoFactorCookie(maxAge: null));
                return await SignInAsync(outcome.User!, outcome.Factors);
            case LoginStatus.NextFactor:
                Response.Cookies.Append(AuthSetup.TwoFactorCookieName, secrets.IssueTicket(outcome.User!, outcome.Factors),
                    TwoFactorCookie(TwoFactorService.LoginStepLifetime));
                var step = outcome.Step!;
                return new LoginResponse(step.NextName, null, null, step.NextName == "choose" ? step.Options : null);
            default:
                if (!keepTicketOnFailure && outcome.Status is not (LoginStatus.InvalidCode or LoginStatus.InvalidPasskey))
                {
                    Response.Cookies.Delete(AuthSetup.TwoFactorCookieName, TwoFactorCookie(maxAge: null));
                }
                throw Refused(outcome);
        }
    }

    /// <summary>
    /// Step 2, within 5 minutes of step 1 (the pnmt.2fa cookie). 200 <c>{ next: "done" }</c> with the
    /// session cookie; 401 invalid_code (wrong, or used already), which counts towards the lockout;
    /// 401 login_expired (no step 1, too late, or the account changed): sign in again from the password.
    /// </summary>
    [HttpPost("login/totp")]
    [AllowAnonymous]
    [SkipCsrf]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("logged by AuthService: LoginSucceeded, TotpFailed, LockedOut")]
    public async Task<ActionResult<LoginResponse>> LoginTotp(TotpCodeRequest request, CancellationToken ct)
    {
        var outcome = secrets.ReadTicket(Request.Cookies[AuthSetup.TwoFactorCookieName]) is { } ticket
            ? await auth.LoginTotpAsync(ticket, request.Code, AuditContext.From(HttpContext), ct)
            : new LoginOutcome(LoginStatus.LoginExpired);
        return await AfterStepAsync(outcome, keepTicketOnFailure: false);
    }

    /// <summary>
    /// A passkey's challenge (docs/more-features-2-plan.md §3.3), in the pnmt.webauthn cookie. After the password (the pnmt.2fa cookie):
    /// the user's passkeys. First: those of <c>username</c> when given (security keys without a discoverable passkey), else none, so the
    /// browser offers a discoverable one; a first passkey must verify the user. 409 passkeys_unavailable without an RP ID.
    /// </summary>
    [HttpPost("login/passkey/options")]
    [AllowAnonymous]
    [SkipCsrf]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("a challenge; the sign-in's outcome is logged by AuthService")]
    public async Task<ActionResult<PasskeyRequestOptions>> LoginPasskeyOptions(PasskeyLoginOptionsRequest request, CancellationToken ct)
    {
        var ticket = secrets.ReadTicket(Request.Cookies[AuthSetup.TwoFactorCookieName]);
        var afterPassword = ticket?.Factors.HasFlag(SignInFactor.Password) == true;
        var (options, cookie) = await passkeys.RequestOptionsAsync(PasskeyPurpose.Login, ticket?.UserId, ticket is null ? request.Username : null,
            requireUserVerification: !afterPassword, Request, ct);
        Response.Cookies.Append(PasskeyChallenges.CookieName, cookie, challenges.Cookie(Request));
        return options;
    }

    /// <summary>
    /// The passkey's answer: as <c>/auth/login</c>, done or what comes next. 401 invalid_passkey (counts towards the lockout for a known
    /// passkey), 401 login_expired (no challenge, too late, or another user's ticket), 429 locked_out.
    /// </summary>
    [HttpPost("login/passkey")]
    [AllowAnonymous]
    [SkipCsrf]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("logged by AuthService: LoginSucceeded, LoginFailed, PasskeyFailed, LockedOut")]
    public async Task<ActionResult<LoginResponse>> LoginPasskey(PasskeyAssertionRequest request, CancellationToken ct)
    {
        var ticket = secrets.ReadTicket(Request.Cookies[AuthSetup.TwoFactorCookieName]);
        var challenge = challenges.Take(Request.Cookies[PasskeyChallenges.CookieName], PasskeyPurpose.Login);
        Response.Cookies.Delete(PasskeyChallenges.CookieName, challenges.Cookie(Request, expire: true));
        if (challenge?.UserId is { } bound && bound != ticket?.UserId)
        {
            challenge = null;
        }
        var outcome = await auth.LoginPasskeyAsync(ticket, request.Credential, challenge, passkeys, Request, AuditContext.From(HttpContext), ct);
        return await AfterStepAsync(outcome, keepTicketOnFailure: ticket is not null);
    }

    /// <summary>The day's confirmation with a passkey (§3.3): the challenge for the signed-in user's passkeys.</summary>
    [HttpPost("passkey/daily/options")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("a challenge; the confirmation is logged by AuthService")]
    public async Task<ActionResult<PasskeyRequestOptions>> DailyPasskeyOptions(CancellationToken ct)
    {
        var id = User.UserId() ?? throw new ApiException(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Not signed in.");
        var (options, cookie) = await passkeys.RequestOptionsAsync(PasskeyPurpose.Daily, id, null, requireUserVerification: false, Request, ct);
        if (options.AllowCredentials.Count == 0)
        {
            throw ApiException.Conflict("passkey_none", "This account has no passkey.");
        }
        Response.Cookies.Append(PasskeyChallenges.CookieName, cookie, challenges.Cookie(Request));
        return options;
    }

    /// <summary>The day's confirmation with a passkey: 204, and the session goes on; 401 invalid_passkey, which counts towards the lockout.</summary>
    [HttpPost("passkey/daily")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("logged by AuthService: TotpDailyConfirmed, PasskeyFailed, LockedOut")]
    public async Task<IActionResult> ConfirmDailyPasskey(PasskeyAssertionRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw new ApiException(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Not signed in.");
        var challenge = challenges.Take(Request.Cookies[PasskeyChallenges.CookieName], PasskeyPurpose.Daily);
        Response.Cookies.Delete(PasskeyChallenges.CookieName, challenges.Cookie(Request, expire: true));
        if (challenge is null)
        {
            throw ApiException.Conflict("passkey_expired", "The confirmation took too long, or was started elsewhere. Start again.");
        }
        var outcome = await auth.ConfirmDailyPasskeyAsync(id, request.Credential, challenge, passkeys, Request, AuditContext.From(HttpContext), ct);
        if (outcome.Status != LoginStatus.Success)
        {
            throw Refused(outcome);
        }
        await RenewWithConfirmationAsync(outcome.User!);
        return NoContent();
    }

    private async Task RenewWithConfirmationAsync(UserEntity user)
    {
        if (User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var principal = SessionClaims.Create(user, SessionRules.Time(User, SessionClaims.SignedIn), Clock.UtcNow);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
                new AuthenticationProperties { IsPersistent = true, IssuedUtc = Clock.UtcNow });
        }
    }

    /// <summary>
    /// The day's 2FA code (docs/mcp-plan.md §3.3), while <c>/auth/me</c> says <c>totpDue</c>. 204, and the session goes on
    /// with the code entered now; 401 invalid_code (wrong, or used already), which counts towards the lockout; 429 locked_out;
    /// 409 totp_not_enabled when the account has no 2FA.
    /// </summary>
    [HttpPost("totp/daily")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("logged by AuthService: TotpDailyConfirmed, TotpFailed, LockedOut")]
    public async Task<IActionResult> ConfirmDailyTotp(TotpCodeRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw new ApiException(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Not signed in.");
        var outcome = await auth.ConfirmDailyTotpAsync(id, request.Code, AuditContext.From(HttpContext), ct);
        if (outcome.Status == LoginStatus.LoginExpired)
        {
            throw new ApiException(StatusCodes.Status409Conflict, "totp_not_enabled", "This account has no two-factor authentication.");
        }
        if (outcome.Status != LoginStatus.Success)
        {
            throw Refused(outcome);
        }
        await RenewWithConfirmationAsync(outcome.User!);
        return NoContent();
    }

    private ApiException Refused(LoginOutcome outcome)
    {
        switch (outcome.Status)
        {
            case LoginStatus.LockedOut:
                Response.Headers.RetryAfter = ((int)Math.Ceiling(outcome.RetryAfter!.Value.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return new ApiException(StatusCodes.Status429TooManyRequests, "locked_out", "Too many failed sign-ins. Try again later.");
            case LoginStatus.InvalidCode:
                return new ApiException(StatusCodes.Status401Unauthorized, "invalid_code", "Wrong code, or one that was used already.");
            case LoginStatus.InvalidPasskey:
                return new ApiException(StatusCodes.Status401Unauthorized, "invalid_passkey", "The passkey was not accepted.");
            case LoginStatus.PasskeyRequired:
                return new ApiException(StatusCodes.Status401Unauthorized, "passkey_required", "This account signs in with a passkey.");
            case LoginStatus.LoginExpired:
                return new ApiException(StatusCodes.Status401Unauthorized, "login_expired", "The sign-in has expired. Enter your password again.");
            default:
                return new ApiException(StatusCodes.Status401Unauthorized, "invalid_credentials", "Wrong username or password.");
        }
    }

    /// <summary>The ticket itself expires after 5 minutes too; Max-Age only spares sending a dead one.</summary>
    private CookieOptions TwoFactorCookie(TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = Request.IsHttps,
        Path = AuthSetup.TwoFactorCookiePath,
        MaxAge = maxAge,
    };

    [HttpPost("logout")]
    [Audit(AuditEvents.Logout)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (User.UserId() is { } id && await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) is { } user)
        {
            accounts.Log(AuditEvents.Logout, user, AuditContext.From(HttpContext), null);
            await accounts.SaveAsync(ct);
        }
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        Response.Cookies.Delete(AuthSetup.CsrfCookieName, new CookieOptions { Path = "/" });
        return NoContent();
    }

    /// <summary>Anonymous: 401 when signed out. Signed in: the user and flags, and a fresh XSRF-TOKEN cookie.</summary>
    [HttpGet("me")]
    [AllowAnonymous]
    public async Task<ActionResult<MeResponse>> Me(CancellationToken ct)
    {
        var user = User.UserId() is { } id ? await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct) : null;
        if (user is null)
        {
            throw new ApiException(StatusCodes.Status401Unauthorized, ApiErrorCodes.Unauthorized, "Not signed in.");
        }
        CsrfTokens.Issue(HttpContext);
        var until = SessionRules.Time(User, SessionClaims.SignedIn) is { } signedIn ? SessionRules.LoginEnds(signedIn, authOptions.CurrentValue) : null;
        return new MeResponse(await CurrentAsync(user, User.Rights(), ct), await FlagsAsync(user, ct),
            new SessionTimes(User.HasClaim(SessionClaims.TotpDue, "true"), until));
    }

    /// <summary>
    /// A complete sign-in, now; with the code or a passkey the day's confirmation starts now too (docs/mcp-plan.md §3.3,
    /// docs/more-features-2-plan.md §3.3).
    /// </summary>
    private async Task<LoginResponse> SignInAsync(UserEntity user, SignInFactor factors)
    {
        var now = Clock.UtcNow;
        var withSecondFactor = (factors & (SignInFactor.Otp | SignInFactor.Passkey)) != 0;
        var principal = SessionClaims.Create(user, now, withSecondFactor ? now : null);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
            new AuthenticationProperties { IsPersistent = true, IssuedUtc = now });
        // The request tokens are bound to the user: issued for the new session, not the anonymous one.
        HttpContext.User = principal;
        CsrfTokens.Issue(HttpContext);
        var rights = (await SessionCache.LoadAsync(db, user.Id))?.Rights ?? UserRights.None;
        return new LoginResponse("done", await CurrentAsync(user, rights, HttpContext.RequestAborted), await FlagsAsync(user, HttpContext.RequestAborted));
    }

    private Task<SessionFlags> FlagsAsync(UserEntity user, CancellationToken ct) =>
        AuthService.FlagsAsync(db, user, AuthService.Policy(configuration), passkeySettings, ct);

    private async Task<CurrentUser> CurrentAsync(UserEntity user, UserRights rights, CancellationToken ct) =>
        ToCurrentUser(user, rights) with { PasskeyCount = await db.UserPasskeys.CountAsync(p => p.UserId == user.Id, ct) };

    internal static CurrentUser ToCurrentUser(UserEntity user, UserRights rights) =>
        new(user.Id, user.Username, user.DisplayName, user.IsAdmin, rights.Levels, user.IsTotpEnabled, user.DesignId);
}

/// <summary>The signed-in user's own account (§4.9).</summary>
[Route("api/v1/account")]
[Authorize]
public sealed class AccountController(UserAccounts accounts, TwoFactorService twoFactor, PasskeyService passkeys, PasskeySettings passkeySettings,
    PasskeyChallenges challenges, TotpSecrets secrets) : V1ControllerBase
{
    /// <summary>How long after a sign-in or confirmation adding or removing a passkey needs no password (docs/more-features-2-plan.md §3.4).</summary>
    public static readonly TimeSpan StepUpWindow = TimeSpan.FromMinutes(10);

    /// <summary>One's own passkeys and the rules for them (§3.4): the limit, whether they work here, whether one is required.</summary>
    [HttpGet("passkeys")]
    public async Task<PasskeyList> Passkeys(CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        var user = await accounts.GetAsync(id, ct);
        var items = await passkeys.ListAsync(id, ct);
        var factors = await passkeys.FactorsAsync(user, ct);
        var required = passkeySettings.Available && (passkeySettings.Mode == SignInFactors.PasskeyAndOtp
            || AuthService.TotpRequired(passkeySettings.Policy, user.IsAdmin));
        return new PasskeyList(items, passkeySettings.MaxPasskeys, passkeySettings.AvailableFor(Request), passkeySettings.Mode.ToString(), required,
            FreshUntil(), StepUpWith(user));
    }

    /// <summary>
    /// The options for a new passkey (§3.4, §3.6) and its challenge (the pnmt.webauthn cookie). Within 10 minutes of the sign-in or the
    /// day's confirmation, or with the password (or the code), so a stolen session can't add its own. 409 passkey_limit,
    /// passkeys_unavailable.
    /// </summary>
    [HttpPost("passkeys/options")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [NotAudited("a challenge; adding the passkey is PasskeyAdded")]
    public async Task<ActionResult<PasskeyCreationOptions>> PasskeyOptions(PasskeyStepUpRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await StepUpAsync(id, request, ct);
        var (options, cookie) = await passkeys.CreationOptionsAsync(id, Request, ct);
        Response.Cookies.Append(PasskeyChallenges.CookieName, cookie, challenges.Cookie(Request));
        return options;
    }

    /// <summary>
    /// The new passkey, verified and stored. Every other session of the user ends (as when 2FA is turned on); this one continues with the
    /// day's confirmation done. 400 credential, 409 passkey_expired, passkey_limit, passkey_known.
    /// </summary>
    [HttpPost("passkeys")]
    [Audit(AuditEvents.PasskeyAdded, AuditEvents.PasskeyFailed)]
    public async Task<ActionResult<PasskeyItem>> AddPasskey(PasskeyAddRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        var cookie = Request.Cookies[PasskeyChallenges.CookieName];
        Response.Cookies.Delete(PasskeyChallenges.CookieName, challenges.Cookie(Request, expire: true));
        var passkey = await passkeys.AddAsync(id, request, cookie, Request, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct, totp: true);
        return PasskeyService.Item(passkey);
    }

    [HttpPut("passkeys/{passkeyId:guid}")]
    [Audit(AuditEvents.PasskeyRenamed)]
    public async Task<PasskeyItem> RenamePasskey(Guid passkeyId, PasskeyRenameRequest request, CancellationToken ct) =>
        await passkeys.RenameAsync(User.UserId() ?? throw ApiException.NotFound("User"), passkeyId, request.Name, AuditContext.From(HttpContext), ct);

    /// <summary>
    /// Removes one of one's passkeys, with the same check as adding one. Every other session ends. 409 passkey_required for the last one a
    /// rule requires.
    /// </summary>
    [HttpPost("passkeys/{passkeyId:guid}/remove")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [Audit(AuditEvents.PasskeyRemoved)]
    public async Task<IActionResult> RemovePasskey(Guid passkeyId, PasskeyStepUpRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await StepUpAsync(id, request, ct);
        await passkeys.RemoveAsync(id, passkeyId, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct);
        return NoContent();
    }

    /// <summary>Until when the session counts as just signed in: 10 minutes after the sign-in or the day's confirmation.</summary>
    private DateTime? FreshUntil()
    {
        var signedIn = SessionRules.Time(User, SessionClaims.SignedIn);
        var confirmed = SessionRules.Time(User, SessionClaims.TotpAt);
        var latest = signedIn > confirmed || confirmed is null ? signedIn : confirmed;
        return latest + StepUpWindow;
    }

    /// <summary>What the step-up asks for: the code where the password isn't a sign-in factor and the user has 2FA, else the password.</summary>
    private string StepUpWith(UserEntity user) =>
        passkeySettings.Mode == SignInFactors.PasskeyAndOtp && user.IsTotpEnabled ? "code" : "password";

    /// <summary>
    /// The check before a passkey is added or removed (§3.4): a fresh session, or the password, or a current code. A wrong one is logged
    /// (PasskeyFailed) and answers 400 on the field it asked for.
    /// </summary>
    private async Task StepUpAsync(Guid id, PasskeyStepUpRequest? request, CancellationToken ct)
    {
        if (FreshUntil() is { } fresh && fresh > Clock.UtcNow)
        {
            return;
        }
        var user = await accounts.GetAsync(id, ct);
        if (!string.IsNullOrEmpty(request?.Password) && PNMTD.Lib.Security.PasswordHasher.Verify(request.Password, user.PasswordHash))
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(request?.Code) && user.IsTotpEnabled && secrets.Unprotect(user.TotpSecretProtected) is { } secret
            && PNMTD.Lib.Security.TotpService.Check(secret, request.Code, Clock.UtcNow, user.TotpLastUsedStep, out var step) == PNMTD.Lib.Security.TotpCheck.Valid)
        {
            user.TotpLastUsedStep = step;
            await accounts.SaveAsync(ct);
            return;
        }
        var field = StepUpWith(user);
        if (!string.IsNullOrEmpty(request?.Password) || !string.IsNullOrWhiteSpace(request?.Code))
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, AuditContext.From(HttpContext), "confirming who it is before a passkey change: wrong " + field);
            await accounts.SaveAsync(ct);
        }
        throw ApiException.Invalid(field, field == "code"
            ? "Enter a current code from your authenticator app to confirm it's you."
            : "Enter your password to confirm it's you.");
    }

    // --- the roadboard's devices (docs/roadboard-plan.md §12.2) ----------------------------------------------------------------------

    /// <summary>One's own roadboard devices, the open link (without its code), the limit, and whether one can use the roadboard.</summary>
    [HttpGet("roadboard")]
    public async Task<RoadAccount> RoadboardAccount([FromServices] PNMTD.Roadboard.RoadboardDevices devices, CancellationToken ct) =>
        await devices.AccountAsync(User.UserId() ?? throw ApiException.NotFound("User"), User.Rights(), null, ct);

    /// <summary>
    /// A one-time link to connect a device (§5.2), shown once. Within 10 minutes of the sign-in or the day's confirmation, or with the
    /// password (or the code), as for a passkey: a link makes a credential that lasts for months. 409 too_many_devices.
    /// </summary>
    [HttpPost("roadboard/link")]
    [EnableRateLimiting(AuthSetup.LoginRateLimit)]
    [Audit(AuditEvents.RoadboardLinkCreated)]
    public async Task<RoadLinkCreated> RoadboardLink(PasskeyStepUpRequest request, [FromServices] PNMTD.Roadboard.RoadboardDevices devices, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await StepUpAsync(id, request, ct);
        return await devices.CreateLinkAsync(id, User.Rights(), null, ct);
    }

    [HttpDelete("roadboard/link")]
    [Audit(AuditEvents.RoadboardLinkWithdrawn)]
    public async Task<IActionResult> WithdrawRoadboardLink([FromServices] PNMTD.Roadboard.RoadboardDevices devices, CancellationToken ct)
    {
        await devices.WithdrawLinkAsync(User.UserId() ?? throw ApiException.NotFound("User"), ct);
        return NoContent();
    }

    [HttpPut("roadboard/devices/{deviceId:guid}")]
    [Audit(AuditEvents.RoadboardDeviceRenamed)]
    public async Task<RoadDeviceItem> RenameRoadboardDevice(Guid deviceId, RoadRenameRequest request, [FromServices] PNMTD.Roadboard.RoadboardDevices devices,
        CancellationToken ct) =>
        await devices.RenameAsync(deviceId, User.UserId() ?? throw ApiException.NotFound("User"), request.Name, null, ct);

    /// <summary>One's own device: at once; the app on it logs out and deletes its data at its next contact (§5.5).</summary>
    [HttpDelete("roadboard/devices/{deviceId:guid}")]
    [Audit(AuditEvents.RoadboardDeviceRemoved)]
    public async Task<IActionResult> RemoveRoadboardDevice(Guid deviceId, [FromServices] PNMTD.Roadboard.RoadboardDevices devices, CancellationToken ct)
    {
        await devices.RemoveAsync(deviceId, User.UserId() ?? throw ApiException.NotFound("User"), PNMTD.Roadboard.RoadRemoval.ByOwner, ct);
        return NoContent();
    }

    /// <summary>One's own groups and effective rights (docs/audit-redmine-zabbix-plan.md §5.5).</summary>
    [HttpGet("access")]
    public async Task<AccessItem> Access([FromServices] GroupService groups, CancellationToken ct) => await groups.AccessAsync(User.UserId()!.Value, ct);

    /// <summary>Ends the user's other sessions; this one continues with a fresh cookie.</summary>
    [HttpPost("password")]
    [Audit(AuditEvents.PasswordChanged)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await accounts.ChangePasswordAsync(id, request.CurrentPassword, request.NewPassword, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct, password: true);
        return NoContent();
    }

    /// <summary>"Sign out all sessions": every other session of this user ends; this one continues.</summary>
    [HttpPost("sessions/revoke")]
    [Audit(AuditEvents.SessionsRevoked)]
    public async Task<IActionResult> RevokeSessions(CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await accounts.RevokeSessionsAsync(id, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct);
        return NoContent();
    }

    /// <summary>
    /// Step 1 of setting up 2FA: a new secret, pending for 15 minutes (it replaces an earlier pending
    /// one). 409 totp_already_enabled.
    /// </summary>
    [HttpPost("totp/setup")]
    [Audit(AuditEvents.TotpSetupStarted)]
    public async Task<ActionResult<TotpSetup>> SetupTotp(CancellationToken ct) =>
        await twoFactor.SetupAsync(User.UserId() ?? throw ApiException.NotFound("User"), ct);

    /// <summary>
    /// Step 2: a code from the new secret turns 2FA on. Every other session of the user ends; this
    /// one continues. 400 for a wrong code, 409 totp_setup_expired: start again.
    /// </summary>
    [HttpPost("totp/confirm")]
    [Audit(AuditEvents.TotpEnabled)]
    public async Task<IActionResult> ConfirmTotp(TotpCodeRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await twoFactor.ConfirmAsync(id, request.Code, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct, totp: true);
        return NoContent();
    }

    /// <summary>
    /// Turns 2FA off: needs the password and a current code (400 names the wrong one). Every other
    /// session ends. 409 totp_required while Auth:TotpPolicy requires it, totp_not_enabled.
    /// </summary>
    [HttpPost("totp/disable")]
    [Audit(AuditEvents.TotpDisabled, AuditEvents.TotpFailed)]
    public async Task<IActionResult> DisableTotp(TotpDisableRequest request, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        await twoFactor.DisableAsync(id, request.Password, request.Code, AuditContext.From(HttpContext), ct);
        await RenewSessionAsync(id, ct, password: true, totp: true);
        return NoContent();
    }

    /// <summary>One's own contact details (docs/cookie-plan.md §8.1), and how the availability plan shows one.</summary>
    [HttpGet("contact")]
    public async Task<AccountContactItem> Contact(CancellationToken ct)
    {
        var u = await accounts.GetAsync(User.UserId() ?? throw ApiException.NotFound("User"), ct);
        return new AccountContactItem(u.Email, u.PushoverKey, u.RedmineName, u.InPlan, u.ShortCode, u.Color, u.RedmineUserId);
    }

    /// <summary>One's own e-mail address and Pushover key. The Redmine user is set by admins.</summary>
    [HttpPut("contact")]
    [Audit(AuditEvents.ContactChanged)]
    public async Task<AccountContactItem> SaveContact(AccountContactRequest request, [FromServices] PnmtdDbContext db, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        var v = new ApiValidator();
        People.ValidateContact(v, request.Email, request.PushoverKey);
        v.ThrowIfInvalid();
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("User");
        u.Email = People.Clean(request.Email, 254);
        u.PushoverKey = People.Clean(request.PushoverKey, 30);
        await db.SaveChangesAsync(ct);
        return new AccountContactItem(u.Email, u.PushoverKey, u.RedmineName, u.InPlan, u.ShortCode, u.Color, u.RedmineUserId);
    }

    /// <summary>
    /// One's own design of the admin UI (docs/user-designs-plan.md §5): one of the designs, or <c>default</c> (or null) for Default. Only
    /// the own row; sessions go on.
    /// </summary>
    [HttpPut("design")]
    [Audit(AuditEvents.DesignChanged)]
    public async Task<AccountDesignItem> SaveDesign(AccountDesignRequest request, [FromServices] PnmtdDbContext db, CancellationToken ct)
    {
        var id = User.UserId() ?? throw ApiException.NotFound("User");
        var v = new ApiValidator();
        var design = UserDesigns.Normalize(request.DesignId, out var known);
        v.Check(known, "designId", "Not one of the designs.");
        v.ThrowIfInvalid();
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("User");
        u.DesignId = design;
        await db.SaveChangesAsync(ct);
        return new AccountDesignItem(u.DesignId);
    }

    /// <summary><i>Send a test</i>: a message to one's own address or key, by e-mail or Pushover.</summary>
    [HttpPost("contact/test")]
    [Audit(AuditEvents.ContactTested)]
    public async Task<ContactTestResult> TestContact(ContactTestRequest request, [FromServices] PNMTD.Notifications.NotificationService notifications,
        [FromServices] IConfiguration configuration, CancellationToken ct)
    {
        var u = await accounts.GetAsync(User.UserId() ?? throw ApiException.NotFound("User"), ct);
        var result = await People.TestAsync(notifications, u, request.Channel, configuration.GetValue("Development:DoNotSendNotifications", false), ct);
        PNMTD.Audit.AuditLog.Summary($"A test {(string.Equals(request.Channel, "pushover", StringComparison.OrdinalIgnoreCase) ? "Pushover" : "e-mail")}: " +
            (result.Ok ? "sent" : "failed"));
        return new ContactTestResult(result.Ok, result.Detail);
    }

    /// <summary>
    /// The session goes on with a fresh cookie (a new stamp). It keeps when the password and the code were entered, unless
    /// this request entered them (docs/mcp-plan.md §3.3).
    /// </summary>
    private async Task RenewSessionAsync(Guid id, CancellationToken ct, bool password = false, bool totp = false)
    {
        // Cookie sessions only: the tests' sign-in has no cookie to renew.
        if (User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme)
        {
            var user = await accounts.GetAsync(id, ct);
            var now = Clock.UtcNow;
            var signedIn = password ? now : SessionRules.Time(User, SessionClaims.SignedIn) ?? now;
            var totpAt = totp ? now : SessionRules.Time(User, SessionClaims.TotpAt);
            await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                SessionClaims.Create(user, signedIn, user.IsTotpEnabled ? totpAt : null),
                new AuthenticationProperties { IsPersistent = true, IssuedUtc = now });
        }
    }
}

/// <summary>User administration (§4.9, §4.10). The last active admin cannot be deleted, demoted or deactivated.</summary>
[Route("api/v1/users")]
[RequireAdmin]
public sealed class UsersController(UserAccounts accounts, PnmtdDbContext db) : V1ControllerBase
{
    private static readonly string[] SortFields = ["username", "admin", "lastlogin", "created"];

    /// <summary>Sort: username (default), admin, lastLogin, created. Search: username and display name. A group: its members.</summary>
    [HttpGet]
    public async Task<ActionResult<Paged<UserItem>>> List([FromQuery] UserQuery query, CancellationToken ct)
    {
        var (field, descending) = Services.Domain.Paging.Sort(query.Sort, "username", SortFields);
        var users = db.Users.AsNoTracking().Include(u => u.Groups).ThenInclude(m => m.Group).AsQueryable();
        if (query.GroupId is { } groupId)
        {
            users = users.Where(u => u.Groups.Any(m => m.GroupId == groupId));
        }
        if (Services.Domain.Text.Pattern(query.Search) is { } pattern)
        {
            users = users.Where(u => EF.Functions.ILike(u.Username, pattern, @"\") || EF.Functions.ILike(u.DisplayName, pattern, @"\"));
        }
        users = (field, descending) switch
        {
            ("admin", false) => users.OrderBy(u => u.IsAdmin).ThenBy(u => u.NormalizedUsername),
            ("admin", true) => users.OrderByDescending(u => u.IsAdmin).ThenBy(u => u.NormalizedUsername),
            ("lastlogin", false) => users.OrderBy(u => u.LastLoginAt).ThenBy(u => u.NormalizedUsername),
            ("lastlogin", true) => users.OrderByDescending(u => u.LastLoginAt).ThenBy(u => u.NormalizedUsername),
            ("created", false) => users.OrderBy(u => u.CreatedAt),
            ("created", true) => users.OrderByDescending(u => u.CreatedAt),
            (_, true) => users.OrderByDescending(u => u.NormalizedUsername),
            _ => users.OrderBy(u => u.NormalizedUsername),
        };
        var page = await Services.Domain.Paging.PageAsync(users, query, ct);
        var ids = page.Items.Select(u => u.Id).ToList();
        var keys = await db.SshKeys.AsNoTracking().Where(k => k.UserId != null && ids.Contains(k.UserId.Value)).GroupBy(k => k.UserId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var passkeys = await db.UserPasskeys.AsNoTracking().Where(p => ids.Contains(p.UserId)).GroupBy(p => p.UserId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return new Paged<UserItem>(page.Items.Select(u => ToItem(u) with
        {
            SshKeys = keys.GetValueOrDefault(u.Id), PasskeyCount = passkeys.GetValueOrDefault(u.Id),
        }).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<UserItem>> Get(Guid id, CancellationToken ct) => await WithKeysAsync(id, ct);

    /// <summary>A user's effective rights, with the group each level comes from (§5.5).</summary>
    [HttpGet("{id:guid}/access")]
    public async Task<AccessItem> Access(Guid id, [FromServices] GroupService groups, CancellationToken ct) => await groups.AccessAsync(id, ct);

    /// <summary>The user with their groups and number of SSH keys (docs/linux-sensor-plan.md §6.4).</summary>
    private async Task<UserItem> WithKeysAsync(Guid id, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Include(u => u.Groups).ThenInclude(m => m.Group).SingleOrDefaultAsync(u => u.Id == id, ct)
            ?? throw ApiException.NotFound("User");
        return ToItem(user) with
        {
            SshKeys = await db.SshKeys.CountAsync(k => k.UserId == user.Id, ct),
            PasskeyCount = await db.UserPasskeys.CountAsync(p => p.UserId == user.Id, ct),
        };
    }

    [HttpPost]
    [Audit(AuditEvents.UserCreated)]
    public async Task<ActionResult<CreatedUser>> Create(CreateUserRequest request, CancellationToken ct)
    {
        var (user, temporary) = await accounts.CreateAsync(request.Username, request.DisplayName, request.IsAdmin, request.GroupIds, null,
            AuditContext.From(HttpContext), ct);
        return CreatedAtAction(nameof(Get), new { id = user.Id },
            new CreatedUser(await WithKeysAsync(user.Id, ct), new TemporaryPassword(temporary!, user.TemporaryPasswordExpiresAt!.Value)));
    }

    [HttpPut("{id:guid}")]
    [Audit(AuditEvents.UserUpdated, AuditEvents.UserAdminChanged, AuditEvents.UserGroupsChanged)]
    public async Task<ActionResult<UserItem>> Update(Guid id, UpdateUserRequest request, CancellationToken ct) =>
        await WithKeysAsync((await accounts.UpdateAsync(id, request.DisplayName, request.IsAdmin, request.IsActive, request.GroupIds,
            AuditContext.From(HttpContext), ct)).Id, ct);

    [HttpDelete("{id:guid}")]
    [Audit(AuditEvents.UserDeleted)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await accounts.DeleteAsync(id, AuditContext.From(HttpContext), ct);
        return NoContent();
    }

    /// <summary>A temporary password (shown once); the user's sessions end and a lockout is lifted.</summary>
    [HttpPost("{id:guid}/reset-password")]
    [Audit(AuditEvents.PasswordReset)]
    public async Task<ActionResult<TemporaryPassword>> ResetPassword(Guid id, CancellationToken ct)
    {
        var password = await accounts.ResetPasswordAsync(id, null, AuditContext.From(HttpContext), ct);
        var user = await accounts.GetAsync(id, ct);
        return new TemporaryPassword(password!, user.TemporaryPasswordExpiresAt!.Value);
    }

    /// <summary>"Reset passkeys" (docs/more-features-2-plan.md §3.4): all of the user's passkeys removed, sessions ended, a lockout lifted.</summary>
    [HttpPost("{id:guid}/reset-passkeys")]
    [Audit(AuditEvents.PasskeysReset)]
    public async Task<IActionResult> ResetPasskeys(Guid id, [FromServices] SessionCache sessions, CancellationToken ct)
    {
        await PasskeyService.ResetAsync(db, accounts, sessions, id, AuditContext.From(HttpContext), ct);
        return NoContent();
    }

    /// <summary>"Reset 2FA" for a user who lost the authenticator: 2FA off, sessions ended, a lockout lifted.</summary>
    [HttpPost("{id:guid}/reset-totp")]
    [Audit(AuditEvents.TotpReset)]
    public async Task<IActionResult> ResetTotp(Guid id, CancellationToken ct)
    {
        await accounts.ResetTotpAsync(id, AuditContext.From(HttpContext), ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/unlock")]
    [Audit(AuditEvents.UserUnlocked)]
    public async Task<IActionResult> Unlock(Guid id, CancellationToken ct)
    {
        await accounts.UnlockAsync(id, AuditContext.From(HttpContext), ct);
        return NoContent();
    }

    /// <summary>The person's contact details and their place in the availability plan (docs/cookie-plan.md §8.1).</summary>
    [HttpGet("{id:guid}/profile")]
    public async Task<PersonProfile> Profile(Guid id, CancellationToken ct) => People.Of(await accounts.GetAsync(id, ct));

    [HttpPut("{id:guid}/profile")]
    [Audit(AuditEvents.UserUpdated)]
    public async Task<PersonProfile> SaveProfile(Guid id, UserProfileRequest request, CancellationToken ct)
    {
        var u = await db.Users.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("User");
        var v = new ApiValidator();
        People.ValidateContact(v, request.Email, request.PushoverKey);
        v.Check((request.RedmineName ?? "").Trim().Length <= 200, "redmineName", "At most 200 characters.");
        u.Email = People.Clean(request.Email, 254);
        u.PushoverKey = People.Clean(request.PushoverKey, 30);
        var redmineName = People.Clean(request.RedmineName, 200);
        if (redmineName != u.RedmineName)
        {
            // A typed name is no link (docs/cookie-redmine-tab-plan.md §4.1): links are picked on Admin → Cookie → Redmine.
            u.RedmineUserId = null;
        }
        u.RedmineName = redmineName;
        // The access watch (docs/cookie-access-plan.md §5.3): left as they are when the request doesn't name them.
        if (request.ServerAccounts is not null)
        {
            u.ServerAccounts = People.CleanAccounts(v, request.ServerAccounts);
        }
        await People.ApplyPlanAsync(db, u, request.InPlan, request.ShortCode, request.Color, request.DefaultWeek, request.PlanOrder, v, ct, request.ResponsibleShare);
        await db.SaveChangesAsync(ct);
        return People.Of(u);
    }

    internal static UserItem ToItem(UserEntity u) => new(u.Id, u.Username, u.DisplayName, u.IsAdmin,
        u.Groups.Where(m => m.Group is not null).Select(m => new Ref(m.GroupId, m.Group.Name)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList(),
        u.IsActive, u.IsTotpEnabled,
        u.MustChangePassword, u.TemporaryPasswordExpiresAt, u.LockoutEnd is { } end && end > Clock.UtcNow ? end : null,
        u.FailedLoginCount, u.CreatedAt, u.LastLoginAt, u.PasswordChangedAt, LastSeenAt: u.LastSeenAt);
}
