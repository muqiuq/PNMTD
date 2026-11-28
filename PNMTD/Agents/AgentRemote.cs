using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Agents;

/// <summary>
/// Who asks for a reboot or an update (docs/fix-run1-plan.md §7.3, §8.3): a person, or a rollout in a person's name (§8.4).
/// <see cref="Name"/> goes to the agent (shutdown's message, its log) and into PNMT's records; <see cref="Audit"/> records the request
/// in the audit log (null: the caller records its own entry, as a rollout does).
/// </summary>
public sealed record AgentRequester(Guid? UserId, string Name, AuditWho? Audit = null);

/// <summary>
/// What a server allows PNMT and why a request isn't possible now (docs/fix-run1-plan.md §7.3, §8.3), in PNMT's words: an older agent
/// (no capability), what the machine doesn't allow (with the line or the window's tab that allows it), or offline. Shared by the detail,
/// the requests' own checks and the rollouts' "not possible" (§8.4.1).
/// </summary>
public static class AgentRemoteRules
{
    public static string RebootAllow(AgentPlatform platform) => platform == AgentPlatform.Linux
        ? "pnmt-agent config reboot on (or anytime, or at 04:00 --days sat,sun) as root, or reboot: in /etc/pnmt-agent/config.yaml"
        : "the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config reboot on, as an administrator";

    public static string UpdateAllow(AgentPlatform platform) => platform == AgentPlatform.Linux
        ? "pnmt-agent config remote-update on as root, or agent_update: remote: true in /etc/pnmt-agent/config.yaml"
        : "the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config remote-update on, as an administrator";

    /// <summary>Why a reboot can't be asked for now (with its 409 code), or null.</summary>
    public static (string Code, string Message)? RebootRefusal(AgentEntity agent, bool connected)
    {
        if (!agent.Capabilities.Contains(AgentCapabilities.Reboot))
        {
            return ("agent_outdated", $"The agent doesn't know reboots from PNMT yet (no {AgentCapabilities.Reboot}): update it to {ServerInfo.Version}.");
        }
        var rights = ServerRights.Read(agent.Rights);
        if (ServerRights.IsRefused(rights))
        {
            return ("refused_by_server", agent.Platform == AgentPlatform.Linux
                ? "/etc/pnmt-agent/config.yaml is refused on the server: it grants PNMT nothing."
                : "The server's remote-policy.json can't be read: it grants PNMT nothing.");
        }
        if (rights?.Reboot is not { Allowed: true } reboot)
        {
            return ("refused_by_server", $"Not allowed on the server: {RebootAllow(agent.Platform)} allows reboots.");
        }
        if (!reboot.Anytime && reboot.At.Count == 0)
        {
            return ("refused_by_server", $"The server allows reboots at no time: {RebootAllow(agent.Platform)} sets one.");
        }
        return connected ? null : ("agent_offline", "The server is offline: its agent isn't connected.");
    }

    /// <summary>Why an update to <paramref name="version"/> can't be asked for now (with its 409 code), or null.</summary>
    public static (string Code, string Message)? UpdateRefusal(AgentEntity agent, bool connected, string version)
    {
        if (!agent.Capabilities.Contains(AgentCapabilities.RemoteUpdate))
        {
            return ("agent_outdated", agent.Platform == AgentPlatform.Linux
                ? $"The agent doesn't know updates from PNMT yet (no {AgentCapabilities.RemoteUpdate}): run pnmt-agent update on the server once."
                : $"The agent doesn't know updates from PNMT yet (no {AgentCapabilities.RemoteUpdate}): update it once on the server (the agent's window, Update).");
        }
        var rights = ServerRights.Read(agent.Rights);
        if (ServerRights.IsRefused(rights) || rights?.RemoteUpdate is not { Allowed: true })
        {
            return ("refused_by_server", $"Not allowed on the server: {UpdateAllow(agent.Platform)} allows updates from PNMT.");
        }
        if (agent.AgentVersion == version)
        {
            return ("same_version", $"The agent runs {version} already.");
        }
        return connected ? null : ("agent_offline", "The server is offline: its agent isn't connected.");
    }

    /// <summary>A server's wall-clock time as PNMT says it: "today 04:00", "tomorrow 04:00", "Sat 29 Nov 04:00", from the instant's own offset.</summary>
    public static string WallText(DateTimeOffset at, DateTime nowUtc)
    {
        var today = DateOnly.FromDateTime(nowUtc + at.Offset);
        var day = DateOnly.FromDateTime(at.DateTime);
        var time = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        return day == today ? $"today {time}" : day == today.AddDays(1) ? $"tomorrow {time}"
            : $"{at.ToString("ddd d MMM", CultureInfo.InvariantCulture)} {time}";
    }

    public static PendingReboot? ReadPending(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }
        try
        {
            return AgentJson.Deserialize<PendingReboot>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static PendingRebootView? View(PendingReboot? pending, DateTime now) => pending is null ? null
        : new PendingRebootView(pending.RequestId, pending.At.UtcDateTime, WallText(pending.At, now), pending.By, pending.RequestedAt.UtcDateTime, pending.Reason,
            pending.StartedAt?.UtcDateTime);

    public static AgentRemoteUpdateItem Item(AgentRemoteUpdateEntity u) =>
        new(u.Id, u.SensorId, u.FromVersion, u.ToVersion, u.State, u.Message, u.RequestedByName, u.RequestedAt, u.StateAt, u.FinishedAt);

    /// <summary>The detail's part (§5.5 panel 4 reads it too): reboots and updates from PNMT, what waits, and what was asked last.</summary>
    public static async Task<AgentRemoteView> ViewAsync(PnmtdDbContext db, AgentEntity agent, bool connected, string chosenVersion, Heartbeat? heartbeat,
        CancellationToken ct)
    {
        var now = Clock.UtcNow;
        var rights = ServerRights.Read(agent.Rights);
        var refused = ServerRights.IsRefused(rights);
        var next = heartbeat?.NextRebootAt;
        var reboot = new AgentRebootView(agent.Capabilities.Contains(AgentCapabilities.Reboot), refused ? null : rights?.Reboot,
            RebootRefusal(agent, connected)?.Message, RebootAllow(agent.Platform), next?.UtcDateTime, next is { } n ? WallText(n, now) : null,
            View(ReadPending(agent.PendingReboot), now));
        var updates = await db.AgentRemoteUpdates.AsNoTracking().Where(u => u.SensorId == agent.SensorId).OrderByDescending(u => u.RequestedAt).Take(10).ToListAsync(ct);
        var current = updates.FirstOrDefault(u => !u.Finished);
        var update = new AgentRemoteUpdateView(agent.Capabilities.Contains(AgentCapabilities.RemoteUpdate), !refused && rights?.RemoteUpdate?.Allowed == true,
            current is not null ? $"An update to {current.ToVersion} is in progress (asked for by {current.RequestedByName})."
                : UpdateRefusal(agent, connected, chosenVersion)?.Message,
            UpdateAllow(agent.Platform), chosenVersion, current is null ? null : Item(current), updates.FirstOrDefault(u => u.Finished) is { } last ? Item(last) : null);
        return new AgentRemoteView(reboot, update);
    }
}

/// <summary>
/// Reboots PNMT asks for (docs/fix-run1-plan.md §7.3): checked here (the agent's capability, what the machine allows, online), then by
/// the agent, which chooses the time and may refuse. The pending reboot is kept on the agent's row from the ack and each heartbeat, so
/// the status strip shows it, and the restart after it says who asked. Requests and cancellations go to the agent log and the audit log.
/// </summary>
public sealed class ServerReboots(IDbContextFactory<PnmtdDbContext> dbs, AgentHub hub, AgentKeyStore keys, ILogger<ServerReboots> logger)
{
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(30);

    /// <summary>Asks the server to reboot at its next allowed time; answers that time. 409 with the reason when PNMT or the agent refuses.</summary>
    public async Task<ServerRebootResult> RequestAsync(Guid sensorId, string? reason, AgentRequester by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var agent = await AgentAsync(db, sensorId, ct);
        if (AgentRemoteRules.RebootRefusal(agent, hub.IsConnected(sensorId)) is { } refusal)
        {
            throw ApiException.Conflict(refusal.Code, refusal.Message);
        }
        var connection = hub.Require(sensorId);
        var name = await AgentLog.NameAsync(db, sensorId, ct);
        var why = Cuts.CutOrNull(reason, 500);
        var requestId = Guid.NewGuid();
        var ack = await AskAsync(connection, AgentMessageTypes.RebootRequest, new RebootRequest(requestId, Cuts.Cut(by.Name, 200), why), ct);
        var now = Clock.UtcNow;
        if (!ack.Ok)
        {
            AgentLog.Add(db, sensorId, name, AgentLogKind.Request, $"Reboot requested by {by.Name}: refused by the server: {ack.Error}", address: connection.Address);
            await db.SaveChangesAsync(ct);
            throw ApiException.Conflict("agent_refused", $"The server refused: {ack.Error ?? "no reason given"}");
        }
        var at = ack.At ?? new DateTimeOffset(now);
        var anytime = ServerRights.Read(agent.Rights)?.Reboot?.Anytime == true;
        var pending = new PendingReboot(requestId, at, Cuts.Cut(by.Name, 200), new DateTimeOffset(now), why);
        await db.Agents.Where(a => a.SensorId == sensorId).ExecuteUpdateAsync(u => u.SetProperty(a => a.PendingReboot, AgentJson.Serialize(pending)), ct);
        var when = anytime ? "within a minute" : $"{AgentRemoteRules.WallText(at, now)} server time";
        AgentLog.Add(db, sensorId, name, AgentLogKind.Request, $"Reboot requested by {by.Name}{(why is null ? "" : $" ({why})")}: the server reboots {when}.",
            new { requestId, At = at, why }, connection.Address);
        if (by.Audit is { } who)
        {
            AuditLog.Record(db, AuditEvents.ServerRebootRequested, $"{name}: reboot {when}{(why is null ? "" : $": {why}")}", who,
                AuditTarget.Sensor(sensorId, name, agent.Sensor.ParentId));
        }
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Reboot of {Name} requested by {By}: {When}", name, by.Name, when);
        return new ServerRebootResult(requestId, at.UtcDateTime, AgentRemoteRules.WallText(at, now), anytime);
    }

    /// <summary>Cancels the reboot that waits (a countdown included). 409 when none waits, the server is offline, or the agent refuses.</summary>
    public async Task CancelAsync(Guid sensorId, AgentRequester by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var agent = await AgentAsync(db, sensorId, ct);
        if (AgentRemoteRules.ReadPending(agent.PendingReboot) is not { } pending)
        {
            throw ApiException.Conflict("nothing_pending", "No reboot is pending on this server.");
        }
        var connection = hub.Connection(sensorId) ?? throw ApiException.Conflict("agent_offline", "The server is offline: its agent isn't connected.");
        var name = await AgentLog.NameAsync(db, sensorId, ct);
        var ack = await AskAsync(connection, AgentMessageTypes.RebootCancel, new RebootCancelRequest(pending.RequestId, Cuts.Cut(by.Name, 200)), ct);
        if (!ack.Ok)
        {
            throw ApiException.Conflict("agent_refused", $"The server refused: {ack.Error ?? "no reason given"}");
        }
        await db.Agents.Where(a => a.SensorId == sensorId).ExecuteUpdateAsync(u => u.SetProperty(a => a.PendingReboot, (string?)null), ct);
        AgentLog.Add(db, sensorId, name, AgentLogKind.Request, $"The reboot {pending.By} asked for ({AgentRemoteRules.WallText(pending.At, Clock.UtcNow)} server time) was cancelled by {by.Name}.",
            address: connection.Address);
        if (by.Audit is { } who)
        {
            AuditLog.Record(db, AuditEvents.ServerRebootCancelled, $"{name}: the reboot {pending.By} asked for", who, AuditTarget.Sensor(sensorId, name, agent.Sensor.ParentId));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// A heartbeat's part (§7.2), in its transaction: the reboot that waits is the heartbeat's (one PNMT just asked for stays until the
    /// agent reports it); one gone without a boot was cancelled or dropped on the server. Answers the restart's note when the boot was the
    /// one PNMT asked for: " (reboot requested in PNMT by …)".
    /// </summary>
    public static string? Observe(PnmtdDbContext db, AgentEntity agent, Heartbeat heartbeat, bool restarted, AgentConnection connection)
    {
        var previous = AgentRemoteRules.ReadPending(agent.PendingReboot);
        var current = heartbeat.PendingReboot;
        string? note = null;
        if (previous is not null && current is null)
        {
            var ours = restarted && (previous.StartedAt is not null || heartbeat.BootTime >= previous.At.AddMinutes(-2));
            if (ours)
            {
                note = $" (reboot requested in PNMT by {previous.By})";
                AgentLog.Add(db, agent.SensorId, connection.AgentName, AgentLogKind.Request, $"Rebooted as {previous.By} asked in PNMT.", address: connection.Address);
            }
            else if (!restarted && heartbeat.AgentTime <= previous.RequestedAt.AddSeconds(30))
            {
                // A heartbeat sampled before the agent had the request: the ack's stays.
                return null;
            }
            else if (!restarted)
            {
                AgentLog.Add(db, agent.SensorId, connection.AgentName, AgentLogKind.Warning,
                    $"The reboot {previous.By} asked for is no longer pending on the server: cancelled there, or the server no longer allows it.", address: connection.Address);
            }
        }
        agent.PendingReboot = current is null ? null : AgentJson.Serialize(current);
        return note;
    }

    private async Task<Ack> AskAsync(AgentConnection connection, string type, object body, CancellationToken ct)
    {
        try
        {
            var answer = await connection.RequestAsync(keys, type, body, AnswerWithin, ct);
            return AgentJson.Deserialize<Ack>(answer) ?? new Ack("", false, "an empty answer");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw ApiException.Conflict("agent_timeout", $"The server didn't answer within {AnswerWithin.TotalSeconds:0} s.");
        }
    }

    private static async Task<AgentEntity> AgentAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct) =>
        await db.Agents.Include(a => a.Sensor).AsNoTracking().SingleOrDefaultAsync(a => a.SensorId == sensorId && AgentPlatformInfo.SensorTypes.Contains(a.Sensor.Type), ct)
        ?? throw ApiException.NotFound("Server");
}

/// <summary>
/// Agent updates PNMT asks for (docs/fix-run1-plan.md §8.2, §8.3), one server at a time: checked here (the capability, what the machine
/// allows, the version PNMT offers, online, nothing else running), recorded (<see cref="AgentRemoteUpdateEntity"/>), then sent; the agent
/// may still refuse. Its steps (<c>agent-update-progress</c>) and its outcome (the next hello's <c>LastUpdate</c>) move the same row, by the
/// request's id: <b>the rollouts (§8.4) start their servers' updates with <see cref="RequestAsync"/> and follow them with
/// <see cref="FindAsync"/></b>. The agent log records the request and the outcome.
/// </summary>
public sealed class AgentRemoteUpdates(IDbContextFactory<PnmtdDbContext> dbs, AgentHub hub, AgentKeyStore keys, ILogger<AgentRemoteUpdates> logger)
{
    /// <summary>The agent asks PNMT for its offer before it answers.</summary>
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(60);

    /// <summary>A request with no outcome after this is lost (the agent's own limit is 30 minutes).</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromHours(1);

    /// <summary>
    /// Asks a server's agent to update to <paramref name="version"/>, which must be the version PNMT offers its platform now; answers the
    /// request's row, <see cref="AgentRemoteUpdateState.Requested"/> or, when the agent refused, <see cref="AgentRemoteUpdateState.Refused"/>
    /// with its reason. PNMT's own refusals throw <see cref="ApiException"/> (409) before anything is sent or recorded: <c>agent_outdated</c>,
    /// <c>refused_by_server</c>, <c>same_version</c>, <c>version_not_offered</c>, <c>update_in_progress</c>, <c>agent_offline</c>.
    /// </summary>
    public async Task<AgentRemoteUpdateEntity> RequestAsync(Guid sensorId, string version, AgentRequester by, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var agent = await db.Agents.Include(a => a.Sensor).AsNoTracking()
            .SingleOrDefaultAsync(a => a.SensorId == sensorId && AgentPlatformInfo.SensorTypes.Contains(a.Sensor.Type), ct) ?? throw ApiException.NotFound("Server");
        var settings = await db.AgentSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == AgentSettingsEntity.SingletonId, ct);
        var offered = AgentVersionService.Resolve(settings?.WindowsAgentVersion, settings?.LinuxAgentVersion).For(agent.Platform);
        if (AgentRemoteRules.UpdateRefusal(agent, hub.IsConnected(sensorId), version) is { Code: not "agent_offline" } refusal)
        {
            throw ApiException.Conflict(refusal.Code, refusal.Message);
        }
        if (version != offered)
        {
            throw ApiException.Conflict("version_not_offered", $"PNMT offers {offered} to {agent.Platform} agents, not {version}: Admin → Servers → Versions chooses it.");
        }
        if (await db.AgentRemoteUpdates.AsNoTracking().Where(u => u.SensorId == sensorId).OrderByDescending(u => u.RequestedAt).FirstOrDefaultAsync(ct) is { Finished: false } running)
        {
            throw ApiException.Conflict("update_in_progress", $"An update to {running.ToVersion} is in progress (asked for by {running.RequestedByName}).");
        }
        // docs/fix-run1-plan.md §8.4.2: never while apt runs there, whoever started it.
        if (await db.OsUpdateRuns.AnyAsync(r => r.SensorId == sensorId && (r.State == OsUpdateState.Requested || r.State == OsUpdateState.Running), ct))
        {
            throw ApiException.Conflict("os_update_running", "An OS update runs on the server: its agent updates once it ended.");
        }
        var connection = hub.Connection(sensorId) ?? throw ApiException.Conflict("agent_offline", "The server is offline: its agent isn't connected.");
        var name = await AgentLog.NameAsync(db, sensorId, ct);
        var now = Clock.UtcNow;
        var row = new AgentRemoteUpdateEntity
        {
            Id = Guid.NewGuid(), SensorId = sensorId, FromVersion = Cuts.Cut(agent.AgentVersion ?? "?", 50), ToVersion = Cuts.Cut(version, 50), RequestedById = by.UserId,
            RequestedByName = Cuts.Cut(by.Name, 200), RequestedAt = now, State = AgentRemoteUpdateState.Requested, StateAt = now,
        };
        db.AgentRemoteUpdates.Add(row);
        if (by.Audit is { } who)
        {
            AuditLog.Record(db, AuditEvents.AgentUpdateRequested, $"{name}: agent {row.FromVersion} → {version}", who, AuditTarget.Sensor(sensorId, name, agent.Sensor.ParentId));
        }
        await db.SaveChangesAsync(ct);
        Ack? ack;
        string? problem = null;
        try
        {
            ack = AgentJson.Deserialize<Ack>(await connection.RequestAsync(keys, AgentMessageTypes.AgentUpdate, new AgentUpdateRequest(row.Id, version, row.RequestedByName),
                AnswerWithin, ct));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ack = null;
            problem = $"The server didn't answer within {AnswerWithin.TotalSeconds:0} s.";
        }
        catch (Exception e) when (e is System.Net.WebSockets.WebSocketException or IOException)
        {
            ack = null;
            problem = $"The connection broke: {e.Message}";
        }
        // The agent's steps may have come before its ack: they win.
        await db.Entry(row).ReloadAsync(ct);
        if (ack?.Ok != true && row.State == AgentRemoteUpdateState.Requested)
        {
            Finish(row, ack is null ? AgentRemoteUpdateState.Lost : AgentRemoteUpdateState.Refused, problem ?? ack?.Error ?? "The server refused.", Clock.UtcNow);
        }
        AgentLog.Add(db, sensorId, name, AgentLogKind.Request, row.State is AgentRemoteUpdateState.Refused or AgentRemoteUpdateState.Lost
                ? $"Agent update to {version} requested by {by.Name}: {(row.State == AgentRemoteUpdateState.Refused ? "refused by the server" : "no answer")}: {row.Message}"
                : $"Agent update {row.FromVersion} → {version} requested by {by.Name}: the server updates itself and restarts its agent.",
            new { RequestId = row.Id, row.FromVersion, row.ToVersion }, connection.Address);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Agent update of {Name} to {Version} requested by {By}: {State}", name, version, by.Name, row.State);
        return row;
    }

    /// <summary>A request by its id (the agent's request id): where it is now.</summary>
    public async Task<AgentRemoteUpdateEntity?> FindAsync(Guid requestId, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await db.AgentRemoteUpdates.AsNoTracking().SingleOrDefaultAsync(u => u.Id == requestId, ct);
    }

    /// <summary><c>agent-update-progress</c>: a step moves its request on, never back, and never once it ended.</summary>
    public async Task ProgressAsync(AgentConnection connection, AgentUpdateProgress progress, CancellationToken ct)
    {
        var state = progress.Step switch
        {
            AgentUpdateSteps.Downloading => AgentRemoteUpdateState.Downloading,
            AgentUpdateSteps.Verified => AgentRemoteUpdateState.Verified,
            AgentUpdateSteps.Installing => AgentRemoteUpdateState.Installing,
            _ => throw new JsonException($"An unknown step \"{Cuts.Cut(progress.Step, 40)}\"."),
        };
        await using var db = await dbs.CreateDbContextAsync(ct);
        var row = await db.AgentRemoteUpdates.SingleOrDefaultAsync(u => u.Id == progress.RequestId && u.SensorId == connection.SensorId, ct);
        if (row is null || row.Finished || row.State >= state)
        {
            return;
        }
        row.State = state;
        row.StateAt = Clock.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The hello's part (§8.2), in its context: the outcome it reports ends its request (and the agent log says how); a request whose
    /// target version now connects, without an outcome from an agent that can't say, counts as updated.
    /// </summary>
    public static async Task HelloAsync(PnmtdDbContext db, AgentEntity agent, Hello hello, string name, string? address, CancellationToken ct)
    {
        var open = await db.AgentRemoteUpdates.Where(u => u.SensorId == agent.SensorId && u.FinishedAt == null).ToListAsync(ct);
        var now = Clock.UtcNow;
        foreach (var row in open)
        {
            var last = hello.LastUpdate is { } l && l.RequestId == row.Id ? l : null;
            if (last is null && hello.Version != row.ToVersion)
            {
                continue;
            }
            var (state, message) = last?.Outcome switch
            {
                AgentUpdateOutcome.RolledBack => (AgentRemoteUpdateState.RolledBack, last.Reason ?? "The new version didn't run: the previous one runs again."),
                AgentUpdateOutcome.Failed => (AgentRemoteUpdateState.Failed, last.Reason ?? "The update failed."),
                _ => (AgentRemoteUpdateState.Updated, (string?)null),
            };
            Finish(row, state, message, now);
            AgentLog.Add(db, agent.SensorId, name, state == AgentRemoteUpdateState.Updated ? AgentLogKind.Request : AgentLogKind.Warning,
                $"Agent update {row.FromVersion} → {row.ToVersion} ({row.RequestedByName}): {Words(state)}{(message is null ? "." : $": {message}")}",
                new { RequestId = row.Id, last?.Outcome, last?.Reason }, address);
        }
    }

    /// <summary>Requests without an outcome for an hour are lost (the hourly maintenance); answers how many.</summary>
    public static async Task<int> ExpireAsync(PnmtdDbContext db, DateTime now, CancellationToken ct)
    {
        var open = await db.AgentRemoteUpdates.Where(u => u.FinishedAt == null && u.RequestedAt < now - LostAfter).ToListAsync(ct);
        foreach (var row in open)
        {
            Finish(row, AgentRemoteUpdateState.Lost, $"No outcome within {LostAfter.TotalMinutes:0} minutes: the agent never reported how the update ended.", now);
        }
        await db.SaveChangesAsync(ct);
        return open.Count;
    }

    public static string Words(AgentRemoteUpdateState state) => state switch
    {
        AgentRemoteUpdateState.RolledBack => "rolled back",
        _ => state.ToString().ToLowerInvariant(),
    };

    private static void Finish(AgentRemoteUpdateEntity row, AgentRemoteUpdateState state, string? message, DateTime now)
    {
        row.State = state;
        row.StateAt = now;
        row.FinishedAt = now;
        row.Message = Cuts.CutOrNull(message, 2000);
    }
}
