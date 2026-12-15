using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Connectors;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Roadboard;

/// <summary>
/// What a device may do (docs/roadboard-plan.md §5.6): its person's rights, an admin counting as every area's highest level, capped at
/// <i>View</i> for the numbers and the plan and at <i>Use</i> for the roadboard. Never the admin flag. One place, in code.
/// </summary>
public static class RoadboardRights
{
    public static readonly IReadOnlyDictionary<Area, Level> Ceiling = new Dictionary<Area, Level>
    {
        [Area.Monitoring] = Level.View,
        [Area.Zabbix] = Level.View,
        [Area.Redmine] = Level.View,
        [Area.Availability] = Level.View,
        [Area.Roadboard] = Level.Use,
        // Board messages from the phone (§8.4): only with the person's own Boards: Message, and only where the roadboard allows them.
        [Area.Boards] = Level.Message,
    };

    public static UserRights For(UserRights user)
    {
        var levels = new Dictionary<Area, Level>();
        foreach (var (area, max) in Ceiling)
        {
            var info = RightsCatalog.Of(area);
            var held = user.IsAdmin ? info.Levels[^1].Level : user.Levels.GetValueOrDefault(area, Level.None);
            var rank = Math.Min(info.Rank(held), info.Rank(max));
            if (rank > 0)
            {
                levels[area] = info.Levels[rank - 1].Level;
            }
        }
        return new UserRights(false, levels);
    }
}

/// <summary>The principal of a device's request (§5.6): its person, the device, and the capped rights as the usual claims.</summary>
public static class RoadboardPrincipal
{
    public const string Scheme = "Roadboard";
    public const string DeviceId = "pnmt:road_device";

    public static ClaimsPrincipal Create(UserEntity user, Guid device, UserRights rights)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(SessionClaims.DisplayName, user.DisplayName),
            new(DeviceId, device.ToString()),
        };
        claims.AddRange(rights.Claims().Where(c => c.Type != SessionClaims.Admin));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    public static Guid? DeviceOf(ClaimsPrincipal? principal) =>
        principal?.Identity is { IsAuthenticated: true, AuthenticationType: Scheme } && Guid.TryParse(principal.FindFirstValue(DeviceId), out var id) ? id : null;
}

/// <summary>
/// The check of every device request (§5.4), in this order: the roadboard is on; the budget; the cookie names a device; its person is active
/// and holds <i>Roadboard: Use</i>; the lock (§5.7); and for writes the header and the origin. The answers are ProblemDetails with a
/// <c>code</c>; only PNMT's own <c>device_unknown</c> makes the app log out and delete its data (§10.4).
/// </summary>
public sealed class RoadboardAccess(PnmtdDbContext db, RoadboardRuntime runtime, RoadboardConfigService configs, IOptionsMonitor<RoadboardOptions> options,
    SessionCache sessions, ILogger<RoadboardAccess> logger)
{
    public const string WriteHeader = "X-Roadboard";

    /// <summary>A request let in: the device (tracked, for the lock's writes), its person, the capped rights and the principal, the configuration.</summary>
    public sealed record Grant(RoadboardDeviceEntity Device, UserEntity User, UserRights Rights, ClaimsPrincipal Principal, RoadConfig Config, bool Unlocked);

    public sealed record Result(Grant? Grant, IResult? Refusal);

    /// <summary>
    /// <paramref name="write"/>: a request that changes something (§5.4 step 7). <paramref name="whileLocked"/>: the lock's own endpoints,
    /// which a locked device must reach (§5.7).
    /// </summary>
    public async Task<Result> CheckAsync(HttpContext http, bool write, bool whileLocked, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            return new Result(null, Results.NotFound());
        }
        var (config, _) = await configs.CurrentAsync(ct);
        if (!config.Enabled)
        {
            return new Result(null, Problem(StatusCodes.Status403Forbidden, "roadboard_off", "The roadboard is switched off."));
        }
        var address = ConnectorNetworks.Text(http.Connection.RemoteIpAddress) ?? "unknown";
        if (runtime.Guard.BlockedUntil(address) is { } until)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((until - Clock.UtcNow).TotalSeconds));
            http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            return new Result(null, Problem(StatusCodes.Status429TooManyRequests, "blocked", $"Too many unknown devices from this address: try again in {seconds} s."));
        }
        var cookie = http.Request.Cookies[RoadboardDevices.CookieName];
        var device = RoadTokens.IsDevice(cookie)
            ? await db.RoadboardDevices.SingleOrDefaultAsync(d => d.SecretHash == RoadTokens.Hash(cookie!), ct)
            : null;
        if (!runtime.Guard.Allow(device is null ? address : device.Id.ToString(), options.CurrentValue.RequestsPerMinute))
        {
            http.Response.Headers.RetryAfter = "60";
            return new Result(null, Problem(StatusCodes.Status429TooManyRequests, "rate_limited", "Too many requests: try again in a minute."));
        }
        if (device is null)
        {
            if (cookie is not null)
            {
                runtime.Guard.Failed(address);
            }
            return new Result(null, Unknown(http));
        }
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == device.UserId, ct);
        if (user is not { IsActive: true })
        {
            await RoadboardDevices.RemoveAllOfAsync(db, device.UserId, RoadRemoval.PersonDeactivated, ct);
            await db.SaveChangesAsync(ct);
            runtime.Forget(device.Id);
            return new Result(null, Unknown(http));
        }
        var entry = await sessions.GetAsync(user.Id, () => SessionCache.LoadAsync(db, user.Id));
        var rights = RoadboardRights.For(entry?.Rights ?? UserRights.None);
        if (!rights.Has(Area.Roadboard, Level.Use))
        {
            return new Result(null, Problem(StatusCodes.Status403Forbidden, "no_right", "You can't use the roadboard any more. Ask an admin."));
        }
        if (write && !WriteAllowed(http))
        {
            return new Result(null, Problem(StatusCodes.Status403Forbidden, "csrf", "This request didn't come from the roadboard app."));
        }
        var principal = RoadboardPrincipal.Create(user, device.Id, rights);
        var unlocked = RoadboardLock.IsUnlocked(device, http.Request.Cookies[RoadboardDevices.UnlockCookieName]);
        if (!whileLocked)
        {
            if (device.LockKind == RoadLockKind.Off && config.Lock == RoadLockMode.Required)
            {
                return new Result(null, Problem(StatusCodes.Status403Forbidden, "lock_required", "Set a PIN for this device first: the roadboard requires a lock."));
            }
            if (device.LockKind != RoadLockKind.Off && !unlocked)
            {
                return new Result(null, Problem(StatusCodes.Status423Locked, "device_locked", "This device is locked."));
            }
        }
        await TouchAsync(http, device, config, unlocked, address, ct);
        return new Result(new Grant(device, user, rights, principal, config, unlocked), null);
    }

    /// <summary>
    /// A write must carry the app's header and JSON, and come from PNMT's own origin when the browser names one (§5.4 step 7): a custom
    /// header can't be sent across sites without a preflight, which PNMT never grants. SameSite=Strict is the second lock.
    /// </summary>
    public static bool WriteAllowed(HttpContext http)
    {
        var request = http.Request;
        if (request.Headers[WriteHeader].ToString() != "1")
        {
            return false;
        }
        if (request.ContentLength is > 0 && request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
        {
            return false;
        }
        var origin = request.Headers.Origin.ToString();
        return string.IsNullOrEmpty(origin) || string.Equals(origin, $"{request.Scheme}://{request.Host.Value}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Last seen (once a minute), the cookie sent again (once a day), the unlock's end moved on (§5.4, §5.7).</summary>
    private async Task TouchAsync(HttpContext http, RoadboardDeviceEntity device, RoadConfig config, bool unlocked, string address, CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var changed = false;
        if (runtime.Seen(device.Id))
        {
            var agent = RoadboardDevices.Agent(http);
            device.LastSeenAt = now;
            device.LastSeenAddress = address.Length > 64 ? address[..64] : address;
            device.LastSeenAgent = agent.Length > 200 ? agent[..200] : agent;
            changed = true;
        }
        if (device.CookieRenewedAt is not { } renewed || now - renewed > TimeSpan.FromDays(1))
        {
            device.CookieRenewedAt = now;
            http.Response.Cookies.Append(RoadboardDevices.CookieName, http.Request.Cookies[RoadboardDevices.CookieName]!, DeviceCookie(http));
            changed = true;
        }
        if (unlocked && device.LockKind != RoadLockKind.Off)
        {
            var until = now + RoadboardLock.Window(device, config);
            if (device.UnlockUntil is not { } current || until - current > TimeSpan.FromSeconds(30))
            {
                device.UnlockUntil = until;
                changed = true;
            }
        }
        if (changed)
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e)
            {
                logger.LogDebug(e, "A roadboard device's last-seen wasn't written");
            }
        }
    }

    /// <summary>The device cookie (§5.4): HttpOnly, Secure (but on plain http in development), SameSite=Strict, Path=/pnmt-road, 400 days.</summary>
    public static CookieOptions DeviceCookie(HttpContext http, bool expire = false) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = RoadboardPaths.Path,
        IsEssential = true,
        MaxAge = expire ? TimeSpan.Zero : RoadboardDevices.CookieLifetime,
        Expires = expire ? DateTimeOffset.UnixEpoch : null,
    };

    /// <summary>The unlock cookie (§5.7): as the device cookie, for the session of the app only.</summary>
    public static CookieOptions UnlockCookie(HttpContext http, bool expire = false) => new()
    {
        HttpOnly = true,
        Secure = http.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = RoadboardPaths.Path,
        IsEssential = true,
        MaxAge = expire ? TimeSpan.Zero : null,
        Expires = expire ? DateTimeOffset.UnixEpoch : null,
    };

    /// <summary>401 device_unknown, with both cookies expired: the app logs out and deletes all its local data (§5.5).</summary>
    public static IResult Unknown(HttpContext http)
    {
        Expire(http);
        return Problem(StatusCodes.Status401Unauthorized, "device_unknown", "This device isn't connected to the roadboard.");
    }

    public static void Expire(HttpContext http)
    {
        http.Response.Cookies.Delete(RoadboardDevices.CookieName, DeviceCookie(http, expire: true));
        http.Response.Cookies.Delete(RoadboardDevices.UnlockCookieName, UnlockCookie(http, expire: true));
    }

    public static IResult Problem(int status, string code, string detail, IDictionary<string, object?>? extra = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        foreach (var (key, value) in extra ?? new Dictionary<string, object?>())
        {
            extensions[key] = value;
        }
        return Results.Problem(statusCode: status, detail: detail, extensions: extensions);
    }
}
