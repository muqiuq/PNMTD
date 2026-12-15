using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth.Passkeys;
using PNMTD.Connectors;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Security;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Roadboard;

/// <summary>
/// The app lock (docs/roadboard-plan.md §5.7): a 4-digit PIN, or the PIN and the device's biometrics through WebAuthn. PNMT checks the
/// proof and sets an unlock cookie that ends <i>Lock after</i> minutes after the last request; a locked device's data answers 423. The
/// challenge for biometrics is handed out in advance (one use, 24 hours), so the app can unlock without a connection and prove it later.
/// Ten wrong PINs in a row remove the device.
/// </summary>
public sealed class RoadboardLock(PnmtdDbContext db, RoadboardRuntime runtime, PasskeySettings passkeys, IOptionsMonitor<RoadboardOptions> options,
    ILogger<RoadboardLock> logger)
{
    public const int WaitAfter = 5;
    public const int RemoveAfter = 10;
    public static readonly TimeSpan ChallengeFor = TimeSpan.FromHours(24);
    public static readonly int[] LockAfterChoices = [0, 1, 5, 15, 60];

    /// <summary>The 20 most common 4-digit PINs, refused (§5.7).</summary>
    public static readonly IReadOnlySet<string> CommonPins = new HashSet<string>(
        Enumerable.Range(0, 10).Select(d => new string((char)('0' + d), 4))
            .Concat(["1234", "4321", "1212", "2580", "0852", "1122", "1313", "0123", "9876", "2468"]));

    public static bool IsUnlocked(RoadboardDeviceEntity device, string? cookie) =>
        device.LockKind == RoadLockKind.Off
        || (RoadTokens.IsUnlock(cookie) && device.UnlockHash == RoadTokens.Hash(cookie!) && device.UnlockUntil is { } until && until > Clock.UtcNow);

    /// <summary>
    /// How long the unlock lasts after the last request: <i>Lock after</i>, but at least two polls, so that an app in front stays unlocked
    /// while it polls (the app itself locks at once when set to).
    /// </summary>
    public static TimeSpan Window(RoadboardDeviceEntity device, RoadConfig config) =>
        TimeSpan.FromMinutes(Math.Max(device.LockAfterMinutes, (int)Math.Ceiling(config.RefreshSeconds * 2 / 60.0)));

    /// <summary>The relying party for biometrics: Roadboard__BaseUrl's host when set, else the passkeys' (null: not available here).</summary>
    public (string RpId, IReadOnlyList<string> Origins)? RelyingParty(HttpRequest request)
    {
        if (Text.Trimmed(options.CurrentValue.BaseUrl) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            return (u.IdnHost.ToLowerInvariant(), [u.GetLeftPart(UriPartial.Authority)]);
        }
        return passkeys.For(request);
    }

    /// <summary>The lock as the app needs it, with a challenge for biometrics that is valid for the next 24 hours.</summary>
    public async Task<RoadLockInfo> InfoAsync(RoadboardAccess.Grant grant, HttpRequest request, CancellationToken ct)
    {
        var device = grant.Device;
        var rp = RelyingParty(request);
        if (rp is not null && (device.LockChallenge is null || device.LockChallengeUntil is not { } until || until < Clock.UtcNow + TimeSpan.FromHours(1)))
        {
            device.LockChallenge = Base64Url.Encode(RandomNumberGenerator.GetBytes(32));
            device.LockChallengeUntil = Clock.UtcNow + ChallengeFor;
            await db.SaveChangesAsync(ct);
        }
        return new RoadLockInfo(device.LockKind, grant.Config.Lock == RoadLockMode.Required, device.LockAfterMinutes,
            rp is null ? null : device.LockChallenge, rp is null ? null : device.LockChallengeUntil,
            device.LockCredentialId is { } id ? Base64Url.Encode(id) : null, rp?.RpId, rp is not null);
    }

    /// <summary>The options for <c>navigator.credentials.create()</c>: a platform authenticator, user verification required, this device's challenge.</summary>
    public async Task<PasskeyCreationOptions> BiometricOptionsAsync(RoadboardAccess.Grant grant, HttpRequest request, CancellationToken ct)
    {
        var rp = RelyingParty(request) ?? throw ApiException.Conflict("biometrics_unavailable",
            "Biometrics need PNMT's address: PublicBaseUrl (https) or Roadboard__BaseUrl.");
        var info = await InfoAsync(grant, request, ct);
        var handle = grant.Device.Id.ToByteArray();
        return new PasskeyCreationOptions(new PasskeyRp(rp.RpId, "PNMT Roadboard"),
            new PasskeyUser(Base64Url.Encode(handle), grant.User.Username, $"{grant.User.DisplayName} · {grant.Device.Name}"),
            info.Challenge!, CoseAlgorithms.Supported.Select(a => new PasskeyParam("public-key", a)).ToList(), 120_000, [],
            new PasskeySelection("discouraged", false, "required"), "none", new PasskeyExtensions(false));
    }

    /// <summary>
    /// Unlocks with the PIN or the biometric assertion (§5.7) and sets the unlock cookie. Wrong PINs wait from the fifth, and the tenth
    /// removes the device (answered as <c>device_unknown</c>, so the app deletes everything).
    /// </summary>
    public async Task UnlockAsync(RoadboardAccess.Grant grant, RoadUnlockRequest request, HttpContext http, CancellationToken ct)
    {
        var device = grant.Device;
        if (device.LockKind == RoadLockKind.Off)
        {
            Unlocked(device, grant.Config, http);
            await db.SaveChangesAsync(ct);
            return;
        }
        if (request.Assertion is { } assertion)
        {
            VerifyAssertion(device, assertion, http.Request);
        }
        else
        {
            await CheckPinAsync(grant, request.Pin, http, ct);
        }
        device.LockFailures = 0;
        device.LockBlockedUntil = null;
        Unlocked(device, grant.Config, http);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The PIN against the device's hash, counting wrong ones (§5.7).</summary>
    private async Task CheckPinAsync(RoadboardAccess.Grant grant, string? pin, HttpContext http, CancellationToken ct)
    {
        var device = grant.Device;
        if (device.LockBlockedUntil is { } blocked && blocked > Clock.UtcNow)
        {
            var seconds = (int)Math.Ceiling((blocked - Clock.UtcNow).TotalSeconds);
            throw new ApiException(StatusCodes.Status429TooManyRequests, "pin_wait", $"Wait {seconds} s before the next try.",
                extensions: new Dictionary<string, object?> { ["seconds"] = seconds, ["left"] = RemoveAfter - device.LockFailures });
        }
        if (pin is not null && device.LockPinHash is { } hash && PasswordHasher.Verify(pin, hash))
        {
            return;
        }
        device.LockFailures++;
        if (device.LockFailures >= RemoveAfter)
        {
            var removed = await RoadboardDevices.RemoveDevicesAsync(db, [device.Id], RoadRemoval.WrongPins, null, logger, ct);
            await db.SaveChangesAsync(ct);
            foreach (var id in removed)
            {
                runtime.Forget(id);
            }
            RoadboardAccess.Expire(http);
            throw new ApiException(StatusCodes.Status401Unauthorized, "device_unknown", "Ten wrong PINs: this device was disconnected.");
        }
        if (device.LockFailures >= WaitAfter)
        {
            device.LockBlockedUntil = Clock.UtcNow + TimeSpan.FromSeconds(30 * Math.Pow(2, device.LockFailures - WaitAfter));
        }
        await db.SaveChangesAsync(ct);
        throw new ApiException(StatusCodes.Status403Forbidden, "pin_wrong", "Wrong PIN.",
            extensions: new Dictionary<string, object?> { ["left"] = RemoveAfter - device.LockFailures });
    }

    /// <summary>The assertion over the device's challenge, once: a new challenge replaces it.</summary>
    private void VerifyAssertion(RoadboardDeviceEntity device, PasskeyCredential assertion, HttpRequest request)
    {
        if (device.LockKind != RoadLockKind.PinAndBiometrics || device.LockPublicKey is null || device.LockCredentialId is null)
        {
            throw ApiException.Invalid("assertion", "Biometrics aren't set up on this device: use the PIN.");
        }
        var rp = RelyingParty(request) ?? throw ApiException.Conflict("biometrics_unavailable", "Biometrics aren't available at this address.");
        if (device.LockChallenge is null || device.LockChallengeUntil is not { } until || until < Clock.UtcNow
            || Base64Url.Decode(device.LockChallenge) is not { Length: 32 } challenge)
        {
            throw ApiException.Invalid("assertion", "The challenge has expired: use the PIN, or try again.");
        }
        var response = assertion.Response;
        if (Base64Url.Decode(assertion.RawId ?? assertion.Id) is not { } rawId || !rawId.AsSpan().SequenceEqual(device.LockCredentialId)
            || Base64Url.Decode(response?.ClientDataJson) is not { } clientData || Base64Url.Decode(response?.AuthenticatorData) is not { } authData
            || Base64Url.Decode(response?.Signature) is not { } signature)
        {
            throw ApiException.Invalid("assertion", "Not this device's credential.");
        }
        try
        {
            var verified = WebAuthnVerifier.VerifyAssertion(new WebAuthnExpectation(rp.RpId, rp.Origins, challenge, true), clientData, authData, signature,
                device.LockPublicKey, device.LockSignCount);
            device.LockSignCount = verified.SignCount;
        }
        catch (WebAuthnException e)
        {
            throw ApiException.Invalid("assertion", "The biometric check didn't verify: " + e.Message);
        }
        device.LockChallenge = null;
        device.LockChallengeUntil = null;
    }

    /// <summary>
    /// Sets or changes the lock (§5.7): a PIN of 4 digits (not one of the most common), <i>Lock after</i>, and for biometrics the new
    /// credential. Changing an existing lock needs its PIN; the app stays unlocked afterwards.
    /// </summary>
    public async Task SetAsync(RoadboardAccess.Grant grant, RoadLockRequest request, HttpContext http, CancellationToken ct)
    {
        var device = grant.Device;
        var v = new ApiValidator();
        v.Check(request.Kind is RoadLockKind.Pin or RoadLockKind.PinAndBiometrics, "kind", "A PIN, or a PIN and biometrics.");
        v.Check(LockAfterChoices.Contains(request.LockAfterMinutes), "lockAfterMinutes", "At once, or after 1, 5, 15 or 60 minutes.");
        var pin = request.Pin;
        var keepPin = pin is null && device.LockPinHash is not null;
        if (!keepPin)
        {
            v.Check(pin is { Length: 4 } && pin.All(char.IsAsciiDigit), "pin", "Exactly 4 digits.");
            if (pin is { Length: 4 } && CommonPins.Contains(pin))
            {
                throw new ApiException(StatusCodes.Status400BadRequest, "pin_too_common", "This PIN is too common. Choose another.",
                    new Dictionary<string, string[]> { ["pin"] = ["This PIN is too common. Choose another."] });
            }
        }
        v.ThrowIfInvalid();
        if (device.LockKind != RoadLockKind.Off)
        {
            if (!grant.Unlocked || request.CurrentPin is null || device.LockPinHash is null || !PasswordHasher.Verify(request.CurrentPin, device.LockPinHash))
            {
                throw ApiException.Invalid("currentPin", "Enter the current PIN.");
            }
        }
        if (request.Kind == RoadLockKind.PinAndBiometrics)
        {
            if (request.Credential is { } credential)
            {
                Register(device, credential, http.Request);
            }
            else if (device.LockPublicKey is null)
            {
                throw ApiException.Invalid("credential", "Confirm with the fingerprint or face first.");
            }
        }
        else
        {
            device.LockCredentialId = null;
            device.LockPublicKey = null;
            device.LockSignCount = 0;
        }
        var was = device.LockKind;
        if (!keepPin)
        {
            device.LockPinHash = PasswordHasher.Hash(pin!);
        }
        device.LockKind = request.Kind;
        device.LockAfterMinutes = request.LockAfterMinutes;
        device.LockFailures = 0;
        device.LockBlockedUntil = null;
        Unlocked(device, grant.Config, http);
        AuditLog.Record(db, was == RoadLockKind.Off ? AuditEvents.RoadboardLockSet : AuditEvents.RoadboardLockChanged,
            $"{grant.User.DisplayName}: {device.Name} locked with {(request.Kind == RoadLockKind.Pin ? "a PIN" : "a PIN and biometrics")}, after {Minutes(device.LockAfterMinutes)}",
            Who(grant, http), AuditTarget.Of(AuditTargets.RoadboardDevice, device.Id, device.Name, device.UserId));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// <i>Lock now</i> (§11.2): the unlock ends on the server too, so the device's data answers 423 until it is unlocked again. Without a lock,
    /// nothing to do.
    /// </summary>
    public async Task LockNowAsync(RoadboardAccess.Grant grant, HttpContext http, CancellationToken ct)
    {
        var device = grant.Device;
        if (device.LockKind == RoadLockKind.Off)
        {
            return;
        }
        device.UnlockHash = null;
        device.UnlockUntil = null;
        http.Response.Cookies.Delete(RoadboardDevices.UnlockCookieName, RoadboardAccess.UnlockCookie(http, expire: true));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Switches the lock off, with the current PIN; refused while the admin requires one.</summary>
    public async Task OffAsync(RoadboardAccess.Grant grant, RoadLockOffRequest request, HttpContext http, CancellationToken ct)
    {
        var device = grant.Device;
        if (grant.Config.Lock == RoadLockMode.Required)
        {
            throw ApiException.Conflict("lock_required", "The roadboard requires a lock: it can be changed, not switched off.");
        }
        if (device.LockKind == RoadLockKind.Off)
        {
            return;
        }
        if (!grant.Unlocked || request.CurrentPin is null || device.LockPinHash is null || !PasswordHasher.Verify(request.CurrentPin, device.LockPinHash))
        {
            throw ApiException.Invalid("currentPin", "Enter the current PIN.");
        }
        device.LockKind = RoadLockKind.Off;
        device.LockPinHash = null;
        device.LockCredentialId = null;
        device.LockPublicKey = null;
        device.LockSignCount = 0;
        device.UnlockHash = null;
        device.UnlockUntil = null;
        http.Response.Cookies.Delete(RoadboardDevices.UnlockCookieName, RoadboardAccess.UnlockCookie(http, expire: true));
        AuditLog.Record(db, AuditEvents.RoadboardLockRemoved, $"{grant.User.DisplayName}: {device.Name}'s lock switched off", Who(grant, http),
            AuditTarget.Of(AuditTargets.RoadboardDevice, device.Id, device.Name, device.UserId));
        await db.SaveChangesAsync(ct);
    }

    private void Register(RoadboardDeviceEntity device, PasskeyCredential credential, HttpRequest request)
    {
        var rp = RelyingParty(request) ?? throw ApiException.Conflict("biometrics_unavailable", "Biometrics aren't available at this address.");
        if (device.LockChallenge is null || Base64Url.Decode(device.LockChallenge) is not { Length: 32 } challenge
            || device.LockChallengeUntil is not { } until || until < Clock.UtcNow)
        {
            throw ApiException.Invalid("credential", "The challenge has expired: try again.");
        }
        if (Base64Url.Decode(credential.Response?.ClientDataJson) is not { } clientData
            || Base64Url.Decode(credential.Response?.AttestationObject) is not { } attestation)
        {
            throw ApiException.Invalid("credential", "Not a new credential.");
        }
        try
        {
            var verified = WebAuthnVerifier.VerifyRegistration(new WebAuthnExpectation(rp.RpId, rp.Origins, challenge, true), clientData, attestation,
                CoseAlgorithms.Supported);
            device.LockCredentialId = verified.CredentialId;
            device.LockPublicKey = verified.PublicKey;
            device.LockSignCount = verified.SignCount;
        }
        catch (WebAuthnException e)
        {
            throw ApiException.Invalid("credential", "The biometric check didn't verify: " + e.Message);
        }
        device.LockChallenge = null;
        device.LockChallengeUntil = null;
    }

    /// <summary>A new unlock cookie for the device, its end <see cref="Window"/> from now.</summary>
    private static void Unlocked(RoadboardDeviceEntity device, RoadConfig config, HttpContext http)
    {
        if (device.LockKind == RoadLockKind.Off)
        {
            return;
        }
        var value = RoadTokens.New(RoadTokens.UnlockPrefix);
        device.UnlockHash = RoadTokens.Hash(value);
        device.UnlockUntil = Clock.UtcNow + Window(device, config);
        http.Response.Cookies.Append(RoadboardDevices.UnlockCookieName, value, RoadboardAccess.UnlockCookie(http));
    }

    private static string Minutes(int minutes) => minutes == 0 ? "at once" : minutes == 1 ? "1 minute" : $"{minutes} minutes";

    public static AuditWho Who(RoadboardAccess.Grant grant, HttpContext http)
    {
        var agent = RoadboardDevices.Agent(http);
        return new AuditWho(AuditActor.User, grant.User.Id, grant.User.Username, $"road:{grant.Device.Id}",
            ConnectorNetworks.Text(http.Connection.RemoteIpAddress), agent.Length > 256 ? agent[..256] : agent);
    }
}
