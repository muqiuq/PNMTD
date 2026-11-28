using Microsoft.EntityFrameworkCore;
using PNMTD.Agents;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Rollouts;

/// <summary>
/// The system sensor <i>Rollouts</i> (docs/fix-run1-plan.md §8.4.2): 435 while a rollout that stopped after failures waits for a person, 935 while
/// one that paused by itself (a failure, a changed version) does, else 220; the message names each rollout, its kind and its servers. Rollouts
/// with <i>Reporting</i> off don't count. Written on a change only; created with the first rollout. A person's action on the rollout (Resume,
/// Retry failed, Stop, marking a stop handled) ends what it reports.
/// </summary>
public sealed class RolloutSensor(IDbContextFactory<PnmtdDbContext> dbs, SystemSensors sensors)
{
    public const string Quiet = "No rollout waits for a person.";

    private readonly SemaphoreSlim gate = new(1, 1);
    private (int Code, string Message)? written;

    public async Task RefreshAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            var (code, message) = await StateAsync(db, ct);
            if (written == (code, message))
            {
                return;
            }
            if (written is null)
            {
                // Since the start: nothing before the first rollout, and nothing the sensor says already.
                if (!await db.Rollouts.AnyAsync(ct))
                {
                    return;
                }
                if (await sensors.LastAsync(SystemSensorKeys.Rollouts, ct) is { } last && last.Code == code && last.Message == message)
                {
                    written = (code, message);
                    return;
                }
            }
            await sensors.WriteAsync(SystemSensorKeys.Rollouts, code, message, ct);
            written = (code, message);
        }
        finally
        {
            gate.Release();
        }
    }

    public static async Task<(int Code, string Message)> StateAsync(PnmtdDbContext db, CancellationToken ct)
    {
        var waiting = (await db.Rollouts.AsNoTracking().Where(r => r.NeedsPerson && (r.State == RolloutState.Paused || r.State == RolloutState.Stopped))
                .OrderBy(r => r.StateAt).ToListAsync(ct))
            .Where(r => RolloutRules.ReadOptions(r.Options, r.Kind).Report).ToList();
        if (waiting.Count == 0)
        {
            return (PNMTStatusCodes.SYSTEM_OK, Quiet);
        }
        var stopped = waiting.Where(r => r.State == RolloutState.Stopped).ToList();
        var message = string.Join(" ", stopped.Concat(waiting.Where(r => r.State == RolloutState.Paused)).Select(r =>
            $"Rollout \"{r.Name}\" ({RolloutRules.KindText(r.Kind)}) {(r.State == RolloutState.Stopped ? "stopped" : "paused and waits for a person")}: {r.Reason ?? "a failure"}"));
        return (stopped.Count > 0 ? PNMTStatusCodes.ROLLOUT_STOPPED : PNMTStatusCodes.ROLLOUT_PAUSED, Cuts.Cut(message, 1900));
    }
}

/// <summary>
/// <i>Quiet while updating</i> (docs/fix-run1-plan.md §8.4.1): no notifications for a server's own sensor from the start of its update until it is
/// done, at most N minutes (<see cref="RolloutTargetEntity.QuietUntil"/>). The events are still written; the notification task records them as no
/// action.
/// </summary>
public static class RolloutQuiet
{
    public sealed record Window(Guid SensorId, DateTime From, DateTime Until);

    /// <summary>The windows that may cover an event the notification task still looks at (its last 30 minutes).</summary>
    public static IReadOnlyList<Window> Load(PnmtdDbContext db, DateTime now)
    {
        var from = now.AddMinutes(-35);
        return db.RolloutTargets.AsNoTracking().Where(t => t.QuietUntil != null && t.StartedAt != null && t.QuietUntil >= from)
            .Select(t => new Window(t.SensorId, t.StartedAt!.Value, t.QuietUntil!.Value)).ToList();
    }

    public static bool Covers(IReadOnlyList<Window> windows, Guid sensorId, DateTime at) =>
        windows.Any(w => w.SensorId == sensorId && w.From <= at && at <= w.Until);
}

/// <summary>A server's rollout while it is updated (§8.4.3): <i>Updating (rollout "Night")</i> on its status strip.</summary>
public static class RolloutLookup
{
    public static async Task<Api.V1.Contracts.RolloutRef?> ForServerAsync(PnmtdDbContext db, Guid sensorId, CancellationToken ct) =>
        await db.RolloutTargets.AsNoTracking().Where(t => t.SensorId == sensorId && RolloutWorker.OnTheWay.Contains(t.State))
            .Join(db.Rollouts, t => t.RolloutId, r => r.Id, (t, r) => new Api.V1.Contracts.RolloutRef(r.Id, r.Name, r.Kind, t.State))
            .FirstOrDefaultAsync(ct);
}

public static class RolloutSetup
{
    /// <summary>Rollouts (docs/fix-run1-plan.md §8.4): the service, the worker and the system sensor.</summary>
    public static IServiceCollection AddRollouts(this IServiceCollection services)
    {
        services.AddSingleton<RolloutSensor>();
        services.AddSingleton<RolloutWorker>();
        services.AddSingleton<RolloutService>();
        return services;
    }

    /// <summary><c>Rollouts:Worker</c>, on by default as the background tasks are (off in the tests, which run its rounds themselves).</summary>
    public static bool WorkerOn(IConfiguration configuration) =>
        configuration.GetValue("Rollouts:Worker", configuration.GetValue("BackgroundTasks:Enabled", true));
}
