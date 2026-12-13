using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Auth.Passkeys;

/// <summary>What a challenge was issued for: a sign-in, the day's confirmation, or adding a passkey.</summary>
public enum PasskeyPurpose { Login, Daily, Register }

/// <summary>
/// The challenge of a ceremony under way (docs/more-features-2-plan.md §3.3): in the <c>pnmt.webauthn</c> cookie under Data Protection,
/// for 5 minutes, and used at most once (the used ones are remembered until they would have expired).
/// </summary>
public sealed class PasskeyChallenges(IDataProtectionProvider provider, IMemoryCache cache)
{
    public const string CookieName = "pnmt.webauthn";

    public const string CookiePath = "/api/v1";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly IDataProtector protector = provider.CreateProtector("PNMTD.WebAuthn.v1");

    public sealed record Challenge(PasskeyPurpose Purpose, byte[] Value, Guid? UserId);

    public (byte[] Challenge, string Cookie) Issue(PasskeyPurpose purpose, Guid? userId)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var cookie = protector.Protect(string.Join('|', purpose.ToString(), Base64Url.Encode(challenge), userId?.ToString("N") ?? "",
            Clock.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture)));
        return (challenge, cookie);
    }

    /// <summary>The challenge for <paramref name="purpose"/>, once; null when missing, forged, expired, used or for another purpose.</summary>
    public Challenge? Take(string? cookie, PasskeyPurpose purpose)
    {
        if (string.IsNullOrEmpty(cookie))
        {
            return null;
        }
        string payload;
        try
        {
            payload = protector.Unprotect(cookie);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
        var parts = payload.Split('|');
        if (parts.Length != 4 || parts[0] != purpose.ToString() || Base64Url.Decode(parts[1]) is not { Length: 32 } value
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks))
        {
            return null;
        }
        var age = Clock.UtcNow - new DateTime(ticks, DateTimeKind.Utc);
        if (age < TimeSpan.Zero || age > Lifetime)
        {
            return null;
        }
        var key = "webauthn-used:" + parts[1];
        lock (cache)
        {
            if (cache.TryGetValue(key, out _))
            {
                return null;
            }
            cache.Set(key, true, Lifetime + TimeSpan.FromMinutes(1));
        }
        Guid? userId = parts[2].Length == 0 ? null : Guid.TryParseExact(parts[2], "N", out var id) ? id : null;
        return new Challenge(purpose, value, userId);
    }

    public CookieOptions Cookie(HttpRequest request, bool expire = false) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = request.IsHttps,
        Path = CookiePath,
        MaxAge = expire ? null : Lifetime,
    };
}

/// <summary>
/// Passkeys and security keys (docs/more-features-2-plan.md §3.4): the options for the browser, adding, renaming, removing and
/// resetting them, and finding the one a sign-in's assertion names. YubiKeys work as §3.6 says: ES256 and EdDSA, discoverable only
/// when the key has room, and without a PIN as a second step only.
/// </summary>
public sealed class PasskeyService(PnmtdDbContext db, UserAccounts accounts, PasskeySettings settings, PasskeyChallenges challenges,
    IDataProtectionProvider protection, SessionCache sessions)
{
    public const int TimeoutMs = 300_000;

    /// <summary>The user handle (WebAuthn §5.4.3): the user's ID, 16 bytes; no name or address.</summary>
    public static byte[] UserHandle(Guid userId) => userId.ToByteArray();

    public static async Task<UserFactors> FactorsAsync(PnmtdDbContext db, UserEntity user, CancellationToken ct = default)
    {
        var keys = await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == user.Id)
            .GroupBy(p => 1).Select(g => new { Any = true, Verifying = g.Any(p => p.IsUserVerifying) }).SingleOrDefaultAsync(ct);
        return new UserFactors(user.IsTotpEnabled, keys?.Any == true, keys?.Verifying == true);
    }

    public Task<UserFactors> FactorsAsync(UserEntity user, CancellationToken ct = default) => FactorsAsync(db, user, ct);

    public (string RpId, IReadOnlyList<string> Origins) RelyingParty(HttpRequest request) =>
        settings.For(request) ?? throw ApiException.Conflict("passkeys_unavailable",
            "Passkeys need PNMT's address: PublicBaseUrl (https) or Auth__Passkeys__RpId.");

    // --- the list and its changes -----------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<PasskeyItem>> ListAsync(Guid userId, CancellationToken ct = default) =>
        (await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == userId).OrderBy(p => p.CreatedAt).ToListAsync(ct)).Select(Item).ToList();

    public static PasskeyItem Item(UserPasskeyEntity p) => new(p.Id, p.Name, p.CreatedAt, p.LastUsedAt, p.IsBackupEligible, p.IsBackedUp,
        p.IsDiscoverable, p.IsUserVerifying, p.Transports);

    /// <summary>The options for <c>navigator.credentials.create()</c> (§3.4), and the challenge's cookie. 409 passkey_limit.</summary>
    public async Task<(PasskeyCreationOptions Options, string Cookie)> CreationOptionsAsync(Guid userId, HttpRequest request, CancellationToken ct = default)
    {
        var (rpId, _) = RelyingParty(request);
        var user = await accounts.GetAsync(userId, ct);
        var existing = await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == userId).ToListAsync(ct);
        if (existing.Count >= settings.MaxPasskeys)
        {
            throw ApiException.Conflict("passkey_limit", $"You have {existing.Count} passkeys, the most allowed (Auth__MaxPasskeys). Remove one first.");
        }
        var (challenge, cookie) = challenges.Issue(PasskeyPurpose.Register, userId);
        var options = new PasskeyCreationOptions(
            new PasskeyRp(rpId, settings.RpName),
            new PasskeyUser(Base64Url.Encode(UserHandle(userId)), user.Username, user.DisplayName),
            Base64Url.Encode(challenge),
            CoseAlgorithms.Supported.Select(a => new PasskeyParam("public-key", a)).ToList(),
            TimeoutMs,
            existing.Select(Descriptor).ToList(),
            new PasskeySelection("preferred", false, "preferred"),
            "none",
            new PasskeyExtensions(true));
        return (options, cookie);
    }

    /// <summary>Verifies the new credential (WebAuthn §7.1) and stores it. The caller rotates the stamp and renews the session.</summary>
    public async Task<UserPasskeyEntity> AddAsync(Guid userId, PasskeyAddRequest request, string? cookie, HttpRequest http, AuditContext audit,
        CancellationToken ct = default)
    {
        var (rpId, origins) = RelyingParty(http);
        var user = await accounts.GetAsync(userId, ct);
        var name = (request.Name ?? "").Trim();
        new ApiValidator().Check(name.Length <= 100, "name", "At most 100 characters.").ThrowIfInvalid();
        if (challenges.Take(cookie, PasskeyPurpose.Register) is not { } challenge || challenge.UserId != userId)
        {
            throw ApiException.Conflict("passkey_expired", "Adding the passkey took too long, or was started elsewhere. Start again.");
        }
        var credential = request.Credential;
        var clientData = Base64Url.Decode(credential?.Response?.ClientDataJson);
        var attestation = Base64Url.Decode(credential?.Response?.AttestationObject);
        if (credential?.Type != "public-key" || clientData is null || attestation is null)
        {
            throw ApiException.Invalid("credential", "Not a passkey's answer.");
        }
        VerifiedRegistration verified;
        try
        {
            verified = WebAuthnVerifier.VerifyRegistration(new WebAuthnExpectation(rpId, origins, challenge.Value, false), clientData, attestation,
                CoseAlgorithms.Supported);
        }
        catch (WebAuthnException ex)
        {
            accounts.Log(AuditEvents.PasskeyFailed, user, audit, "adding refused: " + ex.Message);
            await accounts.SaveAsync(ct);
            throw ApiException.Invalid("credential", "The passkey could not be verified. Try again, or use another one.");
        }
        if (Base64Url.Decode(credential.RawId ?? credential.Id) is { } rawId && !rawId.AsSpan().SequenceEqual(verified.CredentialId))
        {
            throw ApiException.Invalid("credential", "The passkey's ID doesn't match what it signed.");
        }
        var count = await db.UserPasskeys.CountAsync(p => p.UserId == userId, ct);
        if (count >= settings.MaxPasskeys)
        {
            throw ApiException.Conflict("passkey_limit", $"You have {count} passkeys, the most allowed (Auth__MaxPasskeys). Remove one first.");
        }
        if (await db.UserPasskeys.AnyAsync(p => p.CredentialId == verified.CredentialId, ct))
        {
            throw ApiException.Conflict("passkey_known", "This passkey is registered already.");
        }
        var passkey = new UserPasskeyEntity
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CredentialId = verified.CredentialId,
            PublicKey = verified.PublicKey,
            Algorithm = verified.Algorithm,
            SignCount = verified.SignCount,
            Transports = (credential.Response!.Transports ?? []).Where(t => t is { Length: > 0 and <= 20 }).Distinct().Take(8).ToArray(),
            AaGuid = verified.AaGuid,
            Name = name.Length > 0 ? name : $"Passkey {count + 1}",
            IsBackupEligible = verified.BackupEligible,
            IsBackedUp = verified.BackedUp,
            IsDiscoverable = credential.ClientExtensionResults?.CredProps?.Rk,
            IsUserVerifying = verified.UserVerified,
            CreatedAt = Clock.UtcNow,
        };
        db.UserPasskeys.Add(passkey);
        user.SecurityStamp = UserAccounts.NewStamp();
        accounts.Log(AuditEvents.PasskeyAdded, user, audit, $"\"{passkey.Name}\"" + (passkey.IsUserVerifying ? "" : ", a second step only (no PIN or biometrics)"));
        await accounts.SaveAsync(ct);
        sessions.Forget(userId);
        return passkey;
    }

    public async Task<PasskeyItem> RenameAsync(Guid userId, Guid id, string? name, AuditContext audit, CancellationToken ct = default)
    {
        var passkey = await db.UserPasskeys.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct) ?? throw ApiException.NotFound("Passkey");
        var trimmed = (name ?? "").Trim();
        new ApiValidator().Check(trimmed.Length is >= 1 and <= 100, "name", "1 to 100 characters.").ThrowIfInvalid();
        if (passkey.Name != trimmed)
        {
            var user = await accounts.GetAsync(userId, ct);
            accounts.Log(AuditEvents.PasskeyRenamed, user, audit, $"\"{passkey.Name}\" → \"{trimmed}\"");
            passkey.Name = trimmed;
            await accounts.SaveAsync(ct);
        }
        return Item(passkey);
    }

    /// <summary>
    /// Removes one of the user's own passkeys: not the last one a rule requires (409 passkey_required). Every other session ends, as
    /// when 2FA is turned off.
    /// </summary>
    public async Task RemoveAsync(Guid userId, Guid id, AuditContext audit, CancellationToken ct = default)
    {
        var passkey = await db.UserPasskeys.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct) ?? throw ApiException.NotFound("Passkey");
        var user = await accounts.GetAsync(userId, ct);
        var others = await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == userId && p.Id != id).Select(p => p.IsUserVerifying).ToListAsync(ct);
        if (!SignInPolicy.MayRemove(settings, user.IsAdmin, new UserFactors(user.IsTotpEnabled, others.Count > 0, others.Any(v => v))))
        {
            throw ApiException.Conflict("passkey_required", settings.Mode == SignInFactors.PasskeyAndOtp
                ? "You sign in with a passkey: add another one (with a PIN or biometrics) before removing this one."
                : "A passkey is required for your account (Auth__PasskeyPolicy): add another one before removing this one.");
        }
        db.UserPasskeys.Remove(passkey);
        user.SecurityStamp = UserAccounts.NewStamp();
        accounts.Log(AuditEvents.PasskeyRemoved, user, audit, $"\"{passkey.Name}\"");
        await accounts.SaveAsync(ct);
        sessions.Forget(userId);
    }

    /// <summary>"Reset passkeys", for an admin or <c>pnmtd users reset-passkeys</c>: all of them go, sessions end, a lockout is lifted.</summary>
    public static async Task<int> ResetAsync(PnmtdDbContext db, UserAccounts accounts, SessionCache? sessions, Guid userId, AuditContext audit,
        CancellationToken ct = default)
    {
        var user = await accounts.GetAsync(userId, ct);
        var passkeys = await db.UserPasskeys.Where(p => p.UserId == userId).ToListAsync(ct);
        db.UserPasskeys.RemoveRange(passkeys);
        user.SecurityStamp = UserAccounts.NewStamp();
        UserAccounts.Unlock(user);
        accounts.Log(AuditEvents.PasskeysReset, user, audit, passkeys.Count switch
        {
            0 => "there were none",
            1 => "1 passkey",
            var n => $"{n} passkeys",
        });
        await accounts.SaveAsync(ct);
        sessions?.Forget(userId);
        return passkeys.Count;
    }

    // --- signing in ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The options for <c>navigator.credentials.get()</c>: for <paramref name="userId"/> (a sign-in's second step, the day's
    /// confirmation) their passkeys; for a typed <paramref name="username"/> theirs, or a stand-in for an unknown name; otherwise none,
    /// for a discoverable passkey.
    /// </summary>
    public async Task<(PasskeyRequestOptions Options, string Cookie)> RequestOptionsAsync(PasskeyPurpose purpose, Guid? userId, string? username,
        bool requireUserVerification, HttpRequest request, CancellationToken ct = default)
    {
        var (rpId, _) = RelyingParty(request);
        List<PasskeyDescriptor> allow = [];
        if (userId is { } id)
        {
            allow = (await db.UserPasskeys.AsNoTracking().Where(p => p.UserId == id).OrderBy(p => p.CreatedAt).ToListAsync(ct)).Select(Descriptor).ToList();
        }
        else if (!string.IsNullOrWhiteSpace(username))
        {
            var normalized = UserAccounts.Normalize(username);
            var keys = await db.UserPasskeys.AsNoTracking().Where(p => p.User.NormalizedUsername == normalized && p.User.IsActive)
                .Where(p => !requireUserVerification || p.IsUserVerifying).OrderBy(p => p.CreatedAt).ToListAsync(ct);
            allow = keys.Count > 0 ? keys.Select(Descriptor).ToList() : [await StandInAsync(normalized, ct)];
        }
        var (challenge, cookie) = challenges.Issue(purpose, userId);
        return (new PasskeyRequestOptions(Base64Url.Encode(challenge), TimeoutMs, rpId, allow, requireUserVerification ? "required" : "preferred"), cookie);
    }

    /// <summary>The passkey an assertion names, with its user; null for an unknown credential.</summary>
    public async Task<UserPasskeyEntity?> FindAsync(PasskeyCredential? credential, CancellationToken ct = default)
    {
        var id = Base64Url.Decode(credential?.RawId ?? credential?.Id);
        if (id is not { Length: > 0 and <= 1023 })
        {
            return null;
        }
        return await db.UserPasskeys.Include(p => p.User).SingleOrDefaultAsync(p => p.CredentialId == id, ct);
    }

    /// <summary>
    /// Verifies <paramref name="credential"/> (WebAuthn §7.2) for <paramref name="passkey"/>. On success the counter, the backup state
    /// and the last use are set (saved by the caller). Throws <see cref="WebAuthnException"/> with the reason for the audit log.
    /// </summary>
    public VerifiedAssertion Verify(UserPasskeyEntity passkey, PasskeyCredential credential, PasskeyChallenges.Challenge challenge,
        bool requireUserVerification, HttpRequest request)
    {
        var (rpId, origins) = RelyingParty(request);
        var response = credential.Response;
        var clientData = Base64Url.Decode(response?.ClientDataJson);
        var authData = Base64Url.Decode(response?.AuthenticatorData);
        var signature = Base64Url.Decode(response?.Signature);
        if (credential.Type != "public-key" || clientData is null || authData is null || signature is null)
        {
            throw new WebAuthnException("not an assertion");
        }
        if (Base64Url.Decode(response!.UserHandle) is { Length: > 0 } handle && !handle.AsSpan().SequenceEqual(UserHandle(passkey.UserId)))
        {
            throw new WebAuthnException("the user handle is not the passkey's user");
        }
        var verified = WebAuthnVerifier.VerifyAssertion(new WebAuthnExpectation(rpId, origins, challenge.Value, requireUserVerification), clientData,
            authData, signature, passkey.PublicKey, passkey.SignCount);
        passkey.SignCount = verified.SignCount;
        passkey.IsBackedUp = verified.BackedUp;
        passkey.LastUsedAt = Clock.UtcNow;
        if (verified.UserVerified && !passkey.IsUserVerifying)
        {
            // A PIN set on the key since: it may now sign in on its own.
            passkey.IsUserVerifying = true;
        }
        return verified;
    }

    private static PasskeyDescriptor Descriptor(UserPasskeyEntity p) => new("public-key", Base64Url.Encode(p.CredentialId), p.Transports);

    /// <summary>
    /// The stand-in credential for a name without passkeys: the same for the same name on every request and restart, so the answer
    /// doesn't tell who has passkeys (§3.3). HMAC-SHA256 under the installation's key, made on first use.
    /// </summary>
    private async Task<PasskeyDescriptor> StandInAsync(string normalized, CancellationToken ct)
    {
        var key = await StandInKeyAsync(ct);
        var id = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(normalized));
        return new PasskeyDescriptor("public-key", Base64Url.Encode(id), ["usb", "nfc", "internal", "hybrid"]);
    }

    private static byte[]? standInKey;

    private async Task<byte[]> StandInKeyAsync(CancellationToken ct)
    {
        if (standInKey is { } known)
        {
            return known;
        }
        var protector = protection.CreateProtector("PNMTD.Passkeys.StandIn.v1");
        var row = await db.AuthSettings.SingleOrDefaultAsync(s => s.Id == 1, ct);
        if (row?.PasskeyStandInKeyProtected is { } stored)
        {
            try
            {
                return standInKey = Convert.FromBase64String(protector.Unprotect(stored));
            }
            catch (CryptographicException)
            {
                // The key ring changed: a new key, so the stand-ins change once.
            }
        }
        var fresh = RandomNumberGenerator.GetBytes(32);
        if (row is null)
        {
            row = new AuthSettingsEntity { Id = 1 };
            db.AuthSettings.Add(row);
        }
        row.PasskeyStandInKeyProtected = protector.Protect(Convert.ToBase64String(fresh));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request made it at the same moment: use theirs.
            db.ChangeTracker.Clear();
            var theirs = await db.AuthSettings.AsNoTracking().SingleAsync(s => s.Id == 1, ct);
            return standInKey = Convert.FromBase64String(protector.Unprotect(theirs.PasskeyStandInKeyProtected!));
        }
        return standInKey = fresh;
    }
}
