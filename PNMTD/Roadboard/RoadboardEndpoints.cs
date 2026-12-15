using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Boards;
using PNMTD.Connectors;
using PNMTD.Data;
using PNMTD.Lib.Helper;

namespace PNMTD.Roadboard;

/// <summary>
/// The device's API (docs/roadboard-plan.md §14.2), under /pnmt-road/api so that a reverse proxy can pass the roadboard without the admin
/// UI. Anonymous for ASP.NET: the link's two endpoints are guarded by the code, every other one passes <see cref="RoadboardAccess"/> first
/// and runs as the device's capped principal. Writes need the app's header (§5.4) and are audited as the person, through the device.
/// </summary>
public static class RoadboardEndpoints
{
    private const string Tag = "Roadboard";

    public static IEndpointRouteBuilder MapRoadboardEndpoints(this IEndpointRouteBuilder app)
    {
        var api = RoadboardPaths.Api;
        app.MapGet(api + "/link/{code}", LinkAsync).AllowAnonymous().WithName("RoadLink").WithTags(Tag)
            .Produces<RoadLinkPreview>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status410Gone);
        app.MapPost(api + "/connect", ConnectAsync).AllowAnonymous().WithName("RoadConnect").WithTags(Tag)
            .Produces<RoadConnected>().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status410Gone);
        app.MapGet(api + "/view", ViewAsync).AllowAnonymous().WithName("RoadView").WithTags(Tag)
            .Produces<RoadView>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status423Locked);
        app.MapGet(api + "/lock", LockAsync).AllowAnonymous().WithName("RoadLock").WithTags(Tag).Produces<RoadLockInfo>();
        app.MapPost(api + "/unlock", UnlockAsync).AllowAnonymous().WithName("RoadUnlock").WithTags(Tag).Produces<RoadLockInfo>()
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status429TooManyRequests);
        app.MapPost(api + "/lock/biometrics/options", BiometricOptionsAsync).AllowAnonymous().WithName("RoadBiometricOptions").WithTags(Tag)
            .Produces<PasskeyCreationOptions>();
        app.MapPut(api + "/lock", SetLockAsync).AllowAnonymous().WithName("RoadSetLock").WithTags(Tag).Produces<RoadLockInfo>();
        app.MapPost(api + "/lock/now", LockNowAsync).AllowAnonymous().WithName("RoadLockNow").WithTags(Tag).Produces(StatusCodes.Status204NoContent);
        app.MapPost(api + "/lock/off", LockOffAsync).AllowAnonymous().WithName("RoadLockOff").WithTags(Tag).Produces<RoadLockInfo>();
        app.MapGet(api + "/plan", PlanAsync).AllowAnonymous().WithName("RoadPlan").WithTags(Tag).Produces<RoadPlan>();
        app.MapPut(api + "/plan/cells", CellsAsync).AllowAnonymous().WithName("RoadPlanCells").WithTags(Tag).Produces<int>();
        app.MapPost(api + "/plan/notes", AddNoteAsync).AllowAnonymous().WithName("RoadPlanAddNote").WithTags(Tag).Produces<AvailabilityNoteItem>();
        app.MapPut(api + "/plan/notes/{id:guid}", ChangeNoteAsync).AllowAnonymous().WithName("RoadPlanChangeNote").WithTags(Tag).Produces<AvailabilityNoteItem>();
        app.MapDelete(api + "/plan/notes/{id:guid}", DeleteNoteAsync).AllowAnonymous().WithName("RoadPlanDeleteNote").WithTags(Tag).Produces(StatusCodes.Status204NoContent);
        app.MapGet(api + "/devices", DevicesAsync).AllowAnonymous().WithName("RoadDevices").WithTags(Tag).Produces<List<RoadDeviceItem>>();
        app.MapPut(api + "/devices/{id:guid}", RenameAsync).AllowAnonymous().WithName("RoadRenameDevice").WithTags(Tag).Produces<RoadDeviceItem>();
        app.MapDelete(api + "/devices/{id:guid}", RemoveAsync).AllowAnonymous().WithName("RoadRemoveDevice").WithTags(Tag).Produces(StatusCodes.Status204NoContent);
        app.MapGet(api + "/messages", MessagesAsync).AllowAnonymous().WithName("RoadMessages").WithTags(Tag).Produces<List<BoardMessageItem>>();
        app.MapPost(api + "/messages", SendMessageAsync).AllowAnonymous().WithName("RoadSendMessage").WithTags(Tag).Produces<BoardMessageItem>();
        app.MapPost(api + "/messages/{id:guid}/withdraw", WithdrawMessageAsync).AllowAnonymous().WithName("RoadWithdrawMessage").WithTags(Tag)
            .Produces(StatusCodes.Status204NoContent);
        app.MapPost(api + "/devices/link", DeviceLinkAsync).AllowAnonymous().WithName("RoadDeviceLink").WithTags(Tag).Produces<RoadLinkCreated>();
        return app;
    }

    // --- the link (§5.3): reading changes nothing; connecting needs the tap's POST -----------------------------------------------

    private static async Task<IResult> LinkAsync(string code, HttpContext http, RoadboardDevices devices, CancellationToken ct) =>
        await Guarded(async () => Results.Json(await devices.PreviewAsync(code, Address(http), ct)));

    private static async Task<IResult> ConnectAsync(RoadConnectRequest request, HttpContext http, RoadboardDevices devices, PnmtdDbContext db,
        SessionCacheRights rights, CancellationToken ct)
    {
        if (!RoadboardAccess.WriteAllowed(http))
        {
            return RoadboardAccess.Problem(StatusCodes.Status403Forbidden, "csrf", "This request didn't come from the roadboard app.");
        }
        var existing = http.Request.Cookies[RoadboardDevices.CookieName];
        if (RoadTokens.IsDevice(existing) && await db.RoadboardDevices.AsNoTracking().Where(d => d.SecretHash == RoadTokens.Hash(existing!))
                .Select(d => new { d.UserId }).FirstOrDefaultAsync(ct) is { } connected)
        {
            var person = await db.Users.AsNoTracking().Where(u => u.Id == connected.UserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
            return RoadboardAccess.Problem(StatusCodes.Status409Conflict, "already_connected",
                $"This device is already connected to {person}'s roadboard. Disconnect it first to connect it again.",
                new Dictionary<string, object?> { ["person"] = person });
        }
        return await Guarded(async () =>
        {
            var (device, secret, name) = await devices.ConnectAsync(request, http, rights.ForAsync, ct);
            http.Response.Cookies.Append(RoadboardDevices.CookieName, secret, RoadboardAccess.DeviceCookie(http));
            http.Response.Cookies.Delete(RoadboardDevices.UnlockCookieName, RoadboardAccess.UnlockCookie(http, expire: true));
            return Results.Json(new RoadConnected(device.Id, device.Name, name));
        });
    }

    // --- the view and the lock -------------------------------------------------------------------------------------------------

    private static Task<IResult> ViewAsync(HttpContext http, RoadboardAccess access, RoadboardData data, RoadboardLock locks, RoadboardConfigService configs,
        IConfiguration configuration, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: false, whileLocked: false, null, async grant =>
        {
            var (_, revision) = await configs.CurrentAsync(ct);
            var identity = configuration["Identity"];
            var title = string.IsNullOrWhiteSpace(identity) ? "PNMT" : $"PNMT · {identity.Trim()}";
            return Results.Json(await data.ViewAsync(grant, title, await locks.InfoAsync(grant, http.Request, ct), revision, ct));
        }, ct);

    private static Task<IResult> LockAsync(HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: false, whileLocked: true, null, async grant => Results.Json(await locks.InfoAsync(grant, http.Request, ct)), ct);

    private static Task<IResult> UnlockAsync(RoadUnlockRequest request, HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: true, null, async grant =>
        {
            await locks.UnlockAsync(grant, request, http, ct);
            return Results.Json(await locks.InfoAsync(grant, http.Request, ct));
        }, ct);

    private static Task<IResult> BiometricOptionsAsync(HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: true, null, async grant =>
        {
            if (grant.Device.LockKind != RoadLockKind.Off && !grant.Unlocked)
            {
                return RoadboardAccess.Problem(StatusCodes.Status423Locked, "device_locked", "This device is locked.");
            }
            return Results.Json(await locks.BiometricOptionsAsync(grant, http.Request, ct));
        }, ct);

    /// <summary>Reachable while locked (and while a lock is required and missing): changing an existing lock needs it unlocked and its PIN.</summary>
    private static Task<IResult> SetLockAsync(RoadLockRequest request, HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: true, null, async grant =>
        {
            await locks.SetAsync(grant, request, http, ct);
            return Results.Json(await locks.InfoAsync(grant, http.Request, ct));
        }, ct);

    /// <summary>Lock now (§11.2): reachable while locked, and harmless then.</summary>
    private static Task<IResult> LockNowAsync(HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: true, null, async grant =>
        {
            await locks.LockNowAsync(grant, http, ct);
            return Results.NoContent();
        }, ct);

    private static Task<IResult> LockOffAsync(RoadLockOffRequest request, HttpContext http, RoadboardAccess access, RoadboardLock locks, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, null, async grant =>
        {
            await locks.OffAsync(grant, request, http, ct);
            return Results.Json(await locks.InfoAsync(grant, http.Request, ct));
        }, ct);

    // --- the plan (§9) -----------------------------------------------------------------------------------------------------------

    private static Task<IResult> PlanAsync(DateOnly? from, DateOnly? to, HttpContext http, RoadboardAccess access, RoadboardPlan plan, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: false, whileLocked: false, null, async grant => Results.Json(await plan.PlanAsync(grant, from, to, ct)), ct);

    private static Task<IResult> CellsAsync(RoadCellsRequest request, HttpContext http, RoadboardAccess access, RoadboardPlan plan, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.AvailabilityChanged],
            async grant => Results.Json(await plan.SaveCellsAsync(grant, request, ct)), ct);

    private static Task<IResult> AddNoteAsync(AvailabilityNoteRequest request, HttpContext http, RoadboardAccess access, RoadboardPlan plan, RunAudit run,
        CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.AvailabilityChanged],
            async grant => Results.Json(await plan.AddNoteAsync(grant, request, ct)), ct);

    private static Task<IResult> ChangeNoteAsync(Guid id, AvailabilityNoteChange request, HttpContext http, RoadboardAccess access, RoadboardPlan plan,
        RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.AvailabilityChanged],
            async grant => Results.Json(await plan.ChangeNoteAsync(grant, id, request, ct)), ct);

    private static Task<IResult> DeleteNoteAsync(Guid id, HttpContext http, RoadboardAccess access, RoadboardPlan plan, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.AvailabilityChanged], async grant =>
        {
            await plan.DeleteNoteAsync(grant, id, ct);
            return Results.NoContent();
        }, ct);

    // --- My devices (§11.3) ------------------------------------------------------------------------------------------------------

    private static Task<IResult> DevicesAsync(HttpContext http, RoadboardAccess access, RoadboardDevices devices, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: false, whileLocked: false, null,
            async grant => Results.Json(await devices.OwnAsync(grant.User.Id, grant.Device.Id, ct)), ct);

    private static Task<IResult> RenameAsync(Guid id, RoadRenameRequest request, HttpContext http, RoadboardAccess access, RoadboardDevices devices,
        RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.RoadboardDeviceRenamed],
            async grant => Results.Json(await devices.RenameAsync(id, grant.User.Id, request.Name, grant.Device.Id, ct)), ct);

    /// <summary>
    /// Removes one of the person's devices; its own id disconnects this one. Reachable while locked, so <i>Disconnect</i> on the lock
    /// screen (a forgotten PIN) works; removing another device needs it unlocked. The answer expires the cookies when it is this one (§5.5).
    /// </summary>
    private static Task<IResult> RemoveAsync(Guid id, HttpContext http, RoadboardAccess access, RoadboardDevices devices, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: true, [AuditEvents.RoadboardDeviceRemoved], async grant =>
        {
            var self = id == grant.Device.Id;
            if (!self && grant.Device.LockKind != RoadLockKind.Off && !grant.Unlocked)
            {
                return RoadboardAccess.Problem(StatusCodes.Status423Locked, "device_locked", "This device is locked.");
            }
            await devices.RemoveAsync(id, grant.User.Id, RoadRemoval.ByOwner, ct);
            if (self)
            {
                RoadboardAccess.Expire(http);
            }
            return Results.NoContent();
        }, ct);

    private static Task<IResult> DeviceLinkAsync(HttpContext http, RoadboardAccess access, RoadboardDevices devices, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, null,
            async grant => Results.Json(await devices.CreateLinkAsync(grant.User.Id, grant.Rights, grant.Device.Id, ct)), ct);

    // --- board messages (§8.4) --------------------------------------------------------------------------------------------------

    /// <summary>What this person may send, or 403 <c>messages_off</c>.</summary>
    private static async Task<RoadMessaging> MessagingAsync(RoadboardAccess.Grant grant, RoadboardData data, CancellationToken ct) =>
        await data.MessagingAsync(grant.Config, grant.Rights, ct)
        ?? throw new ApiException(StatusCodes.Status403Forbidden, "messages_off", "Board messages from the roadboard aren't allowed for you.");

    private static string SenderName(RoadboardAccess.Grant grant) => grant.User.DisplayName is { Length: > 0 } name ? name : grant.User.Username;

    /// <summary>One's own open messages, to withdraw them.</summary>
    private static Task<IResult> MessagesAsync(HttpContext http, RoadboardAccess access, RoadboardData data, BoardMessageService messages,
        PnmtdDbContext db, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: false, whileLocked: false, null, async grant =>
        {
            await MessagingAsync(grant, data, ct);
            var now = Clock.UtcNow;
            var ids = (await db.BoardMessages.AsNoTracking()
                .Where(m => m.SentById == grant.User.Id && m.Source == BoardMessageSource.Person && m.WithdrawnAt == null && m.EndsAt > now)
                .Select(m => m.Id).ToListAsync(ct)).ToHashSet();
            return Results.Json((await messages.ListAsync(true, 200, ct)).Where(m => ids.Contains(m.Id)).ToList());
        }, ct);

    /// <summary>A message to some of the allowed boards, of an allowed kind, at most the allowed minutes; the board service checks the rest.</summary>
    private static Task<IResult> SendMessageAsync(RoadMessageRequest request, HttpContext http, RoadboardAccess access, RoadboardData data,
        BoardMessageService messages, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.BoardMessageSent], async grant =>
        {
            var allowed = await MessagingAsync(grant, data, ct);
            var v = new ApiValidator();
            v.Check(request.BoardIds is { Count: > 0 } && request.BoardIds.All(id => allowed.Boards.Any(b => b.Id == id)), "boardIds",
                "Choose boards from the list.");
            v.Check(allowed.Kinds.Contains(request.Kind), "kind", "Not a kind the roadboard allows.");
            v.Check(request.Minutes >= 1 && request.Minutes <= allowed.MaxMinutes, "minutes", $"1 to {allowed.MaxMinutes} minutes.");
            v.ThrowIfInvalid();
            var sent = await messages.SendAsync(new BoardMessageRequest
            {
                BoardIds = request.BoardIds, Kind = request.Kind, Title = request.Title, Text = request.Text, Seconds = request.Minutes * 60,
            }, new BoardMessageSender(BoardMessageSource.Person, grant.User.Id, SenderName(grant), RoadboardLock.Who(grant, http)), ct);
            return Results.Json(sent);
        }, ct);

    /// <summary>Withdraws one's own open message.</summary>
    private static Task<IResult> WithdrawMessageAsync(Guid id, HttpContext http, RoadboardAccess access, RoadboardData data, BoardMessageService messages,
        PnmtdDbContext db, RunAudit run, CancellationToken ct) =>
        run.Run(http, access, write: true, whileLocked: false, [AuditEvents.BoardMessageWithdrawn], async grant =>
        {
            await MessagingAsync(grant, data, ct);
            var own = await db.BoardMessages.AsNoTracking().AnyAsync(m => m.Id == id && m.SentById == grant.User.Id && m.Source == BoardMessageSource.Person, ct);
            if (!own)
            {
                throw ApiException.NotFound("Message");
            }
            await messages.WithdrawAsync(id, grant.User.Id, SenderName(grant), RoadboardLock.Who(grant, http), ct);
            return Results.NoContent();
        }, ct);

    // --- helpers -----------------------------------------------------------------------------------------------------------------

    private static string Address(HttpContext http) => ConnectorNetworks.Text(http.Connection.RemoteIpAddress) ?? "unknown";

    /// <summary>An <see cref="ApiException"/> as the ProblemDetails a v1 controller would answer.</summary>
    internal static async Task<IResult> Guarded(Func<Task<IResult>> body)
    {
        try
        {
            return await body();
        }
        catch (ApiException e)
        {
            return ProblemOf(e);
        }
    }

    internal static IResult ProblemOf(ApiException e)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = e.Code };
        foreach (var (key, value) in e.Extensions ?? new Dictionary<string, object?>())
        {
            extensions[key] = value;
        }
        return e.Errors is { Count: > 0 } errors
            ? Results.ValidationProblem(errors, e.Message, statusCode: e.Status, extensions: extensions)
            : Results.Problem(statusCode: e.Status, detail: e.Message, extensions: extensions);
    }
}

/// <summary>A person's rights by id, for connecting (§5.3): from the session cache, as a request would have them.</summary>
public sealed class SessionCacheRights(Auth.SessionCache sessions, PnmtdDbContext db)
{
    public async Task<Auth.Rights.UserRights> ForAsync(Guid userId, CancellationToken ct)
    {
        var entry = await sessions.GetAsync(userId, () => Auth.SessionCache.LoadAsync(db, userId));
        return RoadboardRights.For(entry?.Rights ?? Auth.Rights.UserRights.None);
    }
}

/// <summary>
/// One device request (§5.4, §15.2): the access check, the device's principal on the request, an audit scope for writes that name their event
/// (the person through the device), and the services' <see cref="ApiException"/> as ProblemDetails. A <c>device_unknown</c> also expires
/// the cookies, so the app logs out and deletes its data.
/// </summary>
public sealed class RunAudit(IDbContextFactory<PnmtdDbContext> dbs, ILogger<RunAudit> logger)
{
    public async Task<IResult> Run(HttpContext http, RoadboardAccess access, bool write, bool whileLocked, IReadOnlyList<string>? events,
        Func<RoadboardAccess.Grant, Task<IResult>> body, CancellationToken ct)
    {
        var (grant, refusal) = await access.CheckAsync(http, write, whileLocked, ct);
        if (refusal is not null)
        {
            return refusal;
        }
        http.User = grant!.Principal;
        var scope = events is null ? null : AuditScope.Begin(events, RoadboardLock.Who(grant, http), $"{http.Request.Method} {http.Request.Path}",
            http.TraceIdentifier, null);
        var status = StatusCodes.Status200OK;
        string? code = null;
        try
        {
            var result = await body(grant);
            status = result is IStatusCodeHttpResult { StatusCode: { } s } ? s : StatusCodes.Status200OK;
            return result;
        }
        catch (ApiException e)
        {
            status = e.Status;
            code = e.Code;
            if (e.Code == "device_unknown")
            {
                RoadboardAccess.Expire(http);
            }
            return RoadboardEndpoints.ProblemOf(e);
        }
        catch
        {
            status = StatusCodes.Status500InternalServerError;
            throw;
        }
        finally
        {
            if (scope is not null)
            {
                await AuditFilter.CompleteAsync(dbs, logger, scope, status, code);
            }
        }
    }
}
