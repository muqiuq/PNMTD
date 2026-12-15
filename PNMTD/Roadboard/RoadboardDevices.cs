using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Connectors;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Roadboard;

/// <summary>
/// The roadboard's secrets (docs/roadboard-plan.md §5.2, §5.4, §5.7): a link's code <c>pnmr_</c>, a device's cookie <c>pnmrd_</c>, an unlock
/// cookie <c>pnmru_</c>, each 32 random bytes in base64url, found by their SHA-256 and never kept in clear.
/// </summary>
public static partial class RoadTokens
{
    public const string LinkPrefix = "pnmr_";
    public const string DevicePrefix = "pnmrd_";
    public const string UnlockPrefix = "pnmru_";

    public static string New(string prefix) => prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool IsLink(string? value) => value is not null && LinkPattern().IsMatch(value);

    public static bool IsDevice(string? value) => value is not null && DevicePattern().IsMatch(value);

    public static bool IsUnlock(string? value) => value is not null && UnlockPattern().IsMatch(value);

    /// <summary>For <see cref="Ai.SecretScanner"/>: a link's code or a device's cookie anywhere in a text.</summary>
    [GeneratedRegex(@"\bpnmr[du]?_[A-Za-z0-9_-]{43}(?![A-Za-z0-9_-])")]
    public static partial Regex Anywhere();

    [GeneratedRegex(@"^pnmr_[A-Za-z0-9_-]{43}$")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"^pnmrd_[A-Za-z0-9_-]{43}$")]
    private static partial Regex DevicePattern();

    [GeneratedRegex(@"^pnmru_[A-Za-z0-9_-]{43}$")]
    private static partial Regex UnlockPattern();
}

/// <summary>Why a device was removed (§5.5): the audit's words.</summary>
public enum RoadRemoval { ByOwner, ByAdmin, Unused, PersonDeactivated, PersonDeleted, PasswordReset, ConnectedByRemoved, WrongPins }

/// <summary>
/// The devices and their links (§5): a link made by its person (or by one of their devices, when allowed), read without changing anything,
/// used once by <i>Connect</i>; the person's devices, at most <c>Roadboard__MaxDevices</c>; renaming; removing, with the devices a removed
/// one connected; and the daily clean-up.
/// </summary>
public sealed class RoadboardDevices(PnmtdDbContext db, RoadboardRuntime runtime, RoadboardConfigService configs, IOptionsMonitor<RoadboardOptions> options,
    IHttpContextAccessor accessor, ILogger<RoadboardDevices> logger)
{
    public const string CookieName = "pnmt_road";
    public const string UnlockCookieName = "pnmt_road_unlock";

    /// <summary>Browsers keep a cookie at most 400 days; it is sent again once a day while used (§5.4).</summary>
    public static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

    private int MaxDevices => options.CurrentValue.Devices;

    /// <summary>Whether a person may use the roadboard now, and why not (§5.2): the operator's and the admin's switch, and the right.</summary>
    public async Task<string?> UnavailableAsync(UserRights rights, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            return "The roadboard is switched off in PNMT's settings (Roadboard__Enabled).";
        }
        if (!(await configs.CurrentAsync(ct)).Config.Enabled)
        {
            return "The roadboard is switched off.";
        }
        return rights.Has(Area.Roadboard, Level.Use) ? null : "You need Roadboard: Use.";
    }

    // --- one's own: the account page and My devices -------------------------------------------------------------------------------

    public async Task<RoadAccount> AccountAsync(Guid userId, UserRights rights, Guid? thisDevice, CancellationToken ct)
    {
        var reason = await UnavailableAsync(rights, ct);
        var devices = await OwnAsync(userId, thisDevice, ct);
        var now = Clock.UtcNow;
        var link = await db.RoadboardLinks.AsNoTracking()
            .Where(l => l.UserId == userId && l.UsedAt == null && l.WithdrawnAt == null && l.ExpiresAt > now)
            .OrderByDescending(l => l.CreatedAt).FirstOrDefaultAsync(ct);
        return new RoadAccount(reason is null, reason, MaxDevices, devices, link is null ? null : new RoadLinkInfo(link.CreatedAt, link.ExpiresAt));
    }

    public async Task<IReadOnlyList<RoadDeviceItem>> OwnAsync(Guid userId, Guid? thisDevice, CancellationToken ct) =>
        (await db.RoadboardDevices.AsNoTracking().Where(d => d.UserId == userId).OrderBy(d => d.ConnectedAt).ToListAsync(ct))
        .Select(d => new RoadDeviceItem(d.Id, d.Name, d.ConnectedAt, d.LastSeenAt, d.LastSeenAddress, d.LastSeenAgent, d.LockKind, d.Id == thisDevice))
        .ToList();

    /// <summary>
    /// A new link (§5.2): one open link per person (a new one withdraws the old), not with all devices connected. The code is shown once.
    /// </summary>
    public async Task<RoadLinkCreated> CreateLinkAsync(Guid userId, UserRights rights, Guid? fromDevice, CancellationToken ct)
    {
        if (await UnavailableAsync(rights, ct) is { } reason)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "roadboard_unavailable", reason);
        }
        var config = (await configs.CurrentAsync(ct)).Config;
        if (fromDevice is not null && !config.DevicesConnectDevices)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "devices_connect_devices_off", "A device can't connect another one here: make the link under Your account → Security.");
        }
        var count = await db.RoadboardDevices.CountAsync(d => d.UserId == userId, ct);
        if (count >= MaxDevices)
        {
            throw ApiException.Conflict("too_many_devices", $"You have {count} devices. Remove one to connect another.");
        }
        var now = Clock.UtcNow;
        var open = await db.RoadboardLinks.Where(l => l.UserId == userId && l.UsedAt == null && l.WithdrawnAt == null && l.ExpiresAt > now).ToListAsync(ct);
        foreach (var old in open)
        {
            old.WithdrawnAt = now;
        }
        var code = RoadTokens.New(RoadTokens.LinkPrefix);
        var link = new RoadboardLinkEntity
        {
            Id = Guid.NewGuid(), UserId = userId, CodeHash = RoadTokens.Hash(code), CreatedAt = now, ExpiresAt = now.AddMinutes(config.LinkMinutes),
            CreatedByDeviceId = fromDevice,
        };
        db.RoadboardLinks.Add(link);
        var person = await PersonAsync(userId, ct);
        var from = fromDevice is { } d ? $" from the device {await db.RoadboardDevices.Where(x => x.Id == d).Select(x => x.Name).FirstOrDefaultAsync(ct)}" : "";
        AuditLog.Record(db, AuditEvents.RoadboardLinkCreated,
            $"{person}: a link to connect a device{from}, valid until {Clock.ToLocal(link.ExpiresAt):dd.MM.yyyy HH:mm}"
            + (open.Count > 0 ? "; the open one withdrawn" : ""),
            Who(userId, person, fromDevice), AuditTarget.Of(AuditTargets.User, userId, person));
        await db.SaveChangesAsync(ct);
        return new RoadLinkCreated(configs.BaseUrl + code, link.ExpiresAt);
    }

    public async Task WithdrawLinkAsync(Guid userId, CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var open = await db.RoadboardLinks.Where(l => l.UserId == userId && l.UsedAt == null && l.WithdrawnAt == null && l.ExpiresAt > now).ToListAsync(ct);
        if (open.Count == 0)
        {
            return;
        }
        foreach (var link in open)
        {
            link.WithdrawnAt = now;
        }
        var person = await PersonAsync(userId, ct);
        AuditLog.Record(db, AuditEvents.RoadboardLinkWithdrawn, $"{person}: the open link withdrawn", Who(userId, person, null),
            AuditTarget.Of(AuditTargets.User, userId, person));
        await db.SaveChangesAsync(ct);
    }

    // --- the link page (§5.3): reading changes nothing ----------------------------------------------------------------------------

    /// <summary>
    /// Whose link it is, and until when. <b>Writes nothing</b>, audits nothing, and a valid code doesn't count towards the guard: scanners
    /// and previews read links as often as they like (§5.3). Unknown codes count.
    /// </summary>
    public async Task<RoadLinkPreview> PreviewAsync(string? code, string address, CancellationToken ct)
    {
        var (link, user) = await FindLinkAsync(code, address, ct);
        Usable(link, user);
        return new RoadLinkPreview(user!.DisplayName, link.ExpiresAt);
    }

    private async Task<(RoadboardLinkEntity Link, UserEntity? User)> FindLinkAsync(string? code, string address, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            throw new ApiException(StatusCodes.Status404NotFound, "not_found", "Not found.");
        }
        if (runtime.Guard.BlockedUntil(address) is not null)
        {
            throw new ApiException(StatusCodes.Status429TooManyRequests, "blocked", "Too many unknown links from this address: try again in a few minutes.");
        }
        var link = RoadTokens.IsLink(code)
            ? await db.RoadboardLinks.AsNoTracking().SingleOrDefaultAsync(l => l.CodeHash == RoadTokens.Hash(code!), ct)
            : null;
        if (link is null)
        {
            runtime.Guard.Failed(address);
            throw new ApiException(StatusCodes.Status404NotFound, "link_unknown", "This link doesn't exist.");
        }
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == link.UserId, ct);
        return (link, user);
    }

    private static void Usable(RoadboardLinkEntity link, UserEntity? user)
    {
        if (link.UsedAt is not null || link.WithdrawnAt is not null)
        {
            throw new ApiException(StatusCodes.Status410Gone, "link_used",
                link.UsedAt is not null ? "This link has been used. Make a new one under Your account → Security." : "This link was withdrawn. Make a new one under Your account → Security.");
        }
        if (link.ExpiresAt <= Clock.UtcNow)
        {
            throw new ApiException(StatusCodes.Status410Gone, "link_expired", "This link has expired. Make a new one under Your account → Security.");
        }
        if (user is not { IsActive: true })
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "no_right", "You can't use the roadboard any more. Ask an admin.");
        }
    }

    /// <summary>
    /// <i>Connect this device</i> (§5.3): in one transaction the code is checked, the person's devices counted, the device made and the link
    /// used up. Returns the device and its cookie's value. A used or expired link is audited, at most once an hour.
    /// </summary>
    public async Task<(RoadboardDeviceEntity Device, string Secret, string Person)> ConnectAsync(RoadConnectRequest request, HttpContext http,
        Func<Guid, CancellationToken, Task<UserRights>> rightsOf, CancellationToken ct)
    {
        var address = ConnectorNetworks.Text(http.Connection.RemoteIpAddress) ?? "unknown";
        var (found, user) = await FindLinkAsync(request.Code, address, ct);
        try
        {
            Usable(found, user);
        }
        catch (ApiException e) when (e.Code is "link_used" or "link_expired" && runtime.AuditRefusal(found.Id))
        {
            var name = user?.DisplayName ?? "someone";
            AuditLog.Record(db, AuditEvents.RoadboardLinkRefused,
                $"{name}: a device tried to connect with a {(e.Code == "link_used" ? "used" : "expired")} link from {address}; at most one entry an hour for a link",
                new AuditWho(AuditActor.System, null, "roadboard", $"link:{found.Id}", address, Agent(http)),
                AuditTarget.Of(AuditTargets.User, found.UserId, name), AuditOutcome.Denied);
            await db.SaveChangesAsync(ct);
            throw;
        }
        if (await UnavailableAsync(await rightsOf(user!.Id, ct), ct) is { } reason)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "no_right", reason);
        }
        var name1 = DeviceName(request.Name, http);
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var link = await db.RoadboardLinks.SingleAsync(l => l.Id == found.Id, ct);
        if (link.UsedAt is not null || link.WithdrawnAt is not null)
        {
            throw new ApiException(StatusCodes.Status410Gone, "link_used", "This link has been used. Make a new one under Your account → Security.");
        }
        var count = await db.RoadboardDevices.CountAsync(d => d.UserId == user.Id, ct);
        if (count >= MaxDevices)
        {
            throw ApiException.Conflict("too_many_devices", $"{user.DisplayName} has {count} devices. Remove one to connect another.");
        }
        var secret = RoadTokens.New(RoadTokens.DevicePrefix);
        var now = Clock.UtcNow;
        var device = new RoadboardDeviceEntity
        {
            Id = Guid.NewGuid(), UserId = user.Id, Name = name1, SecretHash = RoadTokens.Hash(secret), ConnectedAt = now,
            ConnectedFromAddress = Cut(address, 64), ConnectedAgent = Cut(Agent(http), 200), ConnectedByDeviceId = link.CreatedByDeviceId,
            LastSeenAt = now, LastSeenAddress = Cut(address, 64), LastSeenAgent = Cut(Agent(http), 200), CookieRenewedAt = now,
        };
        db.RoadboardDevices.Add(device);
        link.UsedAt = now;
        link.UsedByDeviceId = device.Id;
        AuditLog.Record(db, AuditEvents.RoadboardDeviceConnected, $"{user.DisplayName}: {name1} connected from {address} ({Cut(Agent(http), 120)})",
            new AuditWho(AuditActor.User, user.Id, user.Username, $"road:{device.Id}", address, Cut(Agent(http), 256)),
            AuditTarget.Of(AuditTargets.RoadboardDevice, device.Id, name1, user.Id));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (device, secret, user.DisplayName);
    }

    /// <summary>A name for the device: as given (1–40 characters), else made from the browser: <i>iPhone · Safari</i>.</summary>
    public static string DeviceName(string? given, HttpContext http)
    {
        var name = Text.Trimmed(given?.Replace('\n', ' ').Replace('\r', ' '));
        if (name is not null)
        {
            new ApiValidator().Check(name.Length <= RoadboardDeviceEntity.MaxName, "name", $"At most {RoadboardDeviceEntity.MaxName} characters.").ThrowIfInvalid();
            return name;
        }
        return FromAgent(Agent(http));
    }

    public static string FromAgent(string agent)
    {
        var device = agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad" : agent.Contains("Android") ? "Android"
            : agent.Contains("Windows") ? "Windows" : agent.Contains("Macintosh") ? "Mac" : agent.Contains("Linux") ? "Linux" : "Device";
        var browser = agent.Contains("Edg/") ? "Edge" : agent.Contains("Firefox/") || agent.Contains("FxiOS") ? "Firefox"
            : agent.Contains("CriOS") || agent.Contains("Chrome/") ? "Chrome" : agent.Contains("Safari/") ? "Safari" : "Browser";
        return $"{device} · {browser}";
    }

    // --- renaming and removing (§5.5) ---------------------------------------------------------------------------------------------

    public async Task<RoadDeviceItem> RenameAsync(Guid id, Guid? ownerId, string? name, Guid? thisDevice, CancellationToken ct)
    {
        var device = await db.RoadboardDevices.SingleOrDefaultAsync(d => d.Id == id && (ownerId == null || d.UserId == ownerId), ct)
            ?? throw ApiException.NotFound("Device");
        var clean = Text.Trimmed(name?.Replace('\n', ' ').Replace('\r', ' '));
        new ApiValidator().Check(clean is { Length: > 0 and <= RoadboardDeviceEntity.MaxName }, "name", $"1 to {RoadboardDeviceEntity.MaxName} characters.")
            .ThrowIfInvalid();
        var old = device.Name;
        device.Name = clean!;
        AuditLog.Target(AuditTarget.Of(AuditTargets.RoadboardDevice, device.Id, device.Name, device.UserId));
        AuditLog.Summary($"{old} → {device.Name}");
        await db.SaveChangesAsync(ct);
        runtime.Forget(device.Id);
        return new RoadDeviceItem(device.Id, device.Name, device.ConnectedAt, device.LastSeenAt, device.LastSeenAddress, device.LastSeenAgent,
            device.LockKind, device.Id == thisDevice);
    }

    /// <summary>
    /// Removes a device: its owner's (<paramref name="ownerId"/>) or anyone's. The devices it connected go with it. Its next request is
    /// refused at once, and the app logs out and deletes all its local data (§5.5).
    /// </summary>
    public async Task RemoveAsync(Guid id, Guid? ownerId, RoadRemoval why, CancellationToken ct)
    {
        var device = await db.RoadboardDevices.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && (ownerId == null || d.UserId == ownerId), ct)
            ?? throw ApiException.NotFound("Device");
        var user = accessor.HttpContext?.User;
        var by = why == RoadRemoval.ByAdmin ? user?.Identity?.Name : null;
        var removed = await RemoveDevicesAsync(db, [device.Id], why, by, logger, ct);
        await db.SaveChangesAsync(ct);
        foreach (var gone in removed)
        {
            runtime.Forget(gone);
        }
    }

    /// <summary>
    /// Removes devices and, through <c>ConnectedByDeviceId</c>, those they connected; one audit entry each, with why. The caller saves.
    /// Used by <see cref="UserAccounts"/> too, in its own context, for a deactivated, deleted or reset person.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> RemoveDevicesAsync(PnmtdDbContext db, IReadOnlyCollection<Guid> ids, RoadRemoval why, string? by,
        ILogger? logger, CancellationToken ct)
    {
        var all = await db.RoadboardDevices.ToListAsync(ct);
        var gone = new List<RoadboardDeviceEntity>();
        var queue = new Queue<(Guid Id, RoadRemoval Why)>(ids.Select(i => (i, why)));
        while (queue.Count > 0)
        {
            var (id, reason) = queue.Dequeue();
            if (gone.Any(g => g.Id == id) || all.FirstOrDefault(d => d.Id == id) is not { } device)
            {
                continue;
            }
            gone.Add(device);
            db.RoadboardDevices.Remove(device);
            var person = await db.Users.AsNoTracking().Where(u => u.Id == device.UserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "someone";
            AuditLog.Record(db, AuditEvents.RoadboardDeviceRemoved, $"{person}: {device.Name} removed, {Why(reason, by)}",
                AuditScope.Current?.Who ?? AuditWho.System, AuditTarget.Of(AuditTargets.RoadboardDevice, device.Id, device.Name, device.UserId));
            foreach (var child in all.Where(d => d.ConnectedByDeviceId == device.Id))
            {
                queue.Enqueue((child.Id, RoadRemoval.ConnectedByRemoved));
            }
        }
        foreach (var link in await db.RoadboardLinks.Where(l => l.CreatedByDeviceId != null && ids.Contains(l.CreatedByDeviceId.Value) && l.UsedAt == null
            && l.WithdrawnAt == null).ToListAsync(ct))
        {
            link.WithdrawnAt = Clock.UtcNow;
        }
        logger?.LogInformation("Roadboard: {Count} device(s) removed ({Why})", gone.Count, why);
        return gone.Select(g => g.Id).ToList();
    }

    /// <summary>Every device of a person: deactivated, locked, deleted, or an admin's password reset (§5.5). The caller saves.</summary>
    public static async Task RemoveAllOfAsync(PnmtdDbContext db, Guid userId, RoadRemoval why, CancellationToken ct)
    {
        var ids = await db.RoadboardDevices.Where(d => d.UserId == userId).Select(d => d.Id).ToListAsync(ct);
        if (ids.Count > 0)
        {
            await RemoveDevicesAsync(db, ids, why, null, null, ct);
        }
        foreach (var link in await db.RoadboardLinks.Where(l => l.UserId == userId && l.UsedAt == null && l.WithdrawnAt == null).ToListAsync(ct))
        {
            link.WithdrawnAt = Clock.UtcNow;
        }
    }

    private static string Why(RoadRemoval why, string? by) => why switch
    {
        RoadRemoval.ByOwner => "by its owner",
        RoadRemoval.ByAdmin => $"by {by ?? "an admin"}",
        RoadRemoval.Unused => "unused for too long",
        RoadRemoval.PersonDeactivated => "its person was deactivated",
        RoadRemoval.PersonDeleted => "its person was deleted",
        RoadRemoval.PasswordReset => "an admin reset its person's password",
        RoadRemoval.ConnectedByRemoved => "connected by a removed device",
        _ => "ten wrong PINs",
    };

    // --- the admin's list (§12.1) ---------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<RoadDeviceAdminItem>> AllAsync(CancellationToken ct)
    {
        var devices = await db.RoadboardDevices.AsNoTracking().OrderBy(d => d.ConnectedAt).ToListAsync(ct);
        var userIds = devices.Select(d => d.UserId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var byId = devices.ToDictionary(d => d.Id, d => d.Name);
        return devices.Select(d => new RoadDeviceAdminItem(d.Id, d.UserId, names.GetValueOrDefault(d.UserId) ?? "?", d.Name, d.ConnectedAt,
                d.ConnectedByDeviceId is { } by ? byId.GetValueOrDefault(by) ?? "a removed device" : null, d.LastSeenAt, d.LastSeenAddress,
                d.LastSeenAgent, d.LockKind))
            .OrderBy(d => d.Person, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.ConnectedAt).ToList();
    }

    // --- the daily clean-up (§5.5, §13.1) -------------------------------------------------------------------------------------------

    /// <summary>Devices unused for <c>unusedDays</c>; links ended more than 7 days ago.</summary>
    public async Task<int> CleanupAsync(CancellationToken ct)
    {
        var config = (await configs.CurrentAsync(ct)).Config;
        var now = Clock.UtcNow;
        var before = now.AddDays(-config.UnusedDays);
        var unused = await db.RoadboardDevices.Where(d => (d.LastSeenAt ?? d.ConnectedAt) < before).Select(d => d.Id).ToListAsync(ct);
        if (unused.Count > 0)
        {
            await RemoveDevicesAsync(db, unused, RoadRemoval.Unused, null, logger, ct);
            await db.SaveChangesAsync(ct);
            runtime.ForgetAll();
        }
        var old = now.AddDays(-7);
        await db.RoadboardLinks.Where(l => (l.UsedAt ?? l.WithdrawnAt ?? l.ExpiresAt) < old).ExecuteDeleteAsync(ct);
        return unused.Count;
    }

    // --- helpers -----------------------------------------------------------------------------------------------------------------

    private async Task<string> PersonAsync(Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "someone";

    private AuditWho Who(Guid userId, string person, Guid? device)
    {
        if (accessor.HttpContext is { } http)
        {
            var who = AuditWho.From(http);
            return device is { } d ? who with { ActorRef = $"road:{d}" } : who;
        }
        return new AuditWho(AuditActor.User, userId, person, device is { } x ? $"road:{x}" : null, null, null);
    }

    public static string Agent(HttpContext http) => http.Request.Headers.UserAgent.ToString();

    private static string? Cut(string? value, int max) => value is null ? null : value.Length > max ? value[..max] : value;
}

/// <summary>The roadboard's daily clean-up (§5.5): unused devices and old links. Every 6 hours, so a restart doesn't skip a day.</summary>
public sealed class RoadboardCleanupTask(IServiceScopeFactory scopes, ILogger<RoadboardCleanupTask> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RoadboardDevices>().CleanupAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "The roadboard's clean-up failed");
            }
            try
            {
                await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
