using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Mikrotik;
using PNMTD.Models.Enums;
using PNMTD.Tasks.Helpers;

namespace PNMTD.Mikrotik;

/// <summary>
/// Polls the routers that are due (docs/mikrotik-plan.md §5.2): a timer every 10 seconds, one run at a
/// time, paused while PNMTD's own uplink is down (the routers would all look unreachable). A router is
/// due when its Interval (60 s to 24 h) and its jitter have passed since its last poll; up to
/// <c>MaxConcurrentSessions</c> run at once. The jitter (docs/fix-run1-plan.md §6.1) is a stable offset per
/// router, up to 10 % of its interval, so routers added together don't keep polling in the same tick.
/// </summary>
public sealed class RouterPoller(
    IDbContextFactory<PnmtdDbContext> dbs,
    RouterPollService polls,
    IOptionsMonitor<MikrotikOptions> options,
    ILogger<RouterPoller> logger) : IHostedService, IDisposable
{
    public const int MinimumIntervalSeconds = 60;

    /// <summary>The longest Interval a router may have (docs/fix-run1-plan.md §6.1): a day.</summary>
    public const int MaximumIntervalSeconds = 86_400;

    /// <summary>The jitter's share of the interval at most (§6.1).</summary>
    public const double JitterShare = 0.1;

    private readonly RunGuard runGuard = new();
    private readonly TaskRunDecisionMaker uplink = new();
    private readonly CancellationTokenSource stopping = new();
    private Timer? timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(10));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        timer?.Change(Timeout.Infinite, 0);
        await stopping.CancelAsync();
    }

    public void Dispose()
    {
        timer?.Dispose();
        stopping.Dispose();
    }

    private async Task TickAsync()
    {
        if (!runGuard.TryEnter())
        {
            return;
        }
        try
        {
            await RunOnceAsync(stopping.Token);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The MikroTik poller failed");
        }
        finally
        {
            runGuard.Exit();
        }
    }

    /// <summary>The poll interval in effect: the sensor's Interval, kept within 60 s and 24 h.</summary>
    public static TimeSpan IntervalOf(int intervalSeconds) => TimeSpan.FromSeconds(Math.Clamp(intervalSeconds, MinimumIntervalSeconds, MaximumIntervalSeconds));

    /// <summary>
    /// The router's jitter (§6.1): from its sensor id, the same at every poll and after a restart, between 0 and 10 % of its interval,
    /// in whole milliseconds. A hash of the id, so ids made in sequence spread as well as random ones.
    /// </summary>
    public static TimeSpan Jitter(Guid sensorId, int intervalSeconds)
    {
        var share = BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(sensorId.ToByteArray()), 0) / 4_294_967_296.0;
        return TimeSpan.FromMilliseconds(Math.Floor(IntervalOf(intervalSeconds).TotalMilliseconds * JitterShare * share));
    }

    /// <summary>When the router is due next: its interval and its jitter after the last poll; now when it was never polled.</summary>
    public static DateTime NextPollAt(Guid sensorId, int intervalSeconds, DateTime? lastPollAt, DateTime now) =>
        lastPollAt is { } last ? last + IntervalOf(intervalSeconds) + Jitter(sensorId, intervalSeconds) : now;

    /// <summary>Due now: never polled, or its interval and its jitter have passed since the last poll.</summary>
    public static bool Due(Guid sensorId, int intervalSeconds, DateTime? lastPollAt, DateTime now) => NextPollAt(sensorId, intervalSeconds, lastPollAt, now) <= now;

    /// <summary>One round: every router that is due. Public for the tests.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            return 0;
        }
        List<Guid> due;
        await using (var db = await dbs.CreateDbContextAsync(ct))
        {
            if (!uplink.DetermineIfTaskShouldRun(db))
            {
                return 0;
            }
            var now = Clock.UtcNow;
            var candidates = await db.MikrotikRouters.AsNoTracking()
                .Where(r => r.Sensor.Enabled)
                .Select(r => new { r.SensorId, r.LastPollAt, r.Sensor.Interval })
                .ToListAsync(ct);
            due = candidates
                .Where(r => Due(r.SensorId, r.Interval, r.LastPollAt, now))
                .OrderBy(r => r.LastPollAt ?? DateTime.MinValue)
                .Select(r => r.SensorId)
                .ToList();
            db.UpdateKeyValueTimestampToNow(KeyValueKeyEnums.LAST_MIKROTIK_POLL_RUN);
            await db.SaveChangesAsync(ct);
        }
        await Parallel.ForEachAsync(due, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.CurrentValue.Ssh.MaxConcurrentSessions),
            CancellationToken = ct,
        }, async (id, token) =>
        {
            try
            {
                await polls.PollAsync(id, wait: false, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Polling MikroTik router {SensorId} failed", id);
            }
        });
        return due.Count;
    }
}
