using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Repositories;

/// <summary>
/// The fetch task (docs/git-repositories-plan.md §5.6): every minute it asks the git service's health (for the sensor), starts the
/// repositories that are due, and once a day drops fetch log rows older than Repositories__FetchLogDays. <i>Fetch now</i>, a new branch and a
/// page restored from the archive start a fetch at once through <see cref="Request"/>. At most Repositories__MaxParallelFetches run at a
/// time, and one per repository: a request for a repository that is being fetched joins it.
/// </summary>
public sealed class RepositoryFetchTask(IServiceScopeFactory scopes, IOptionsMonitor<RepositoryOptions> options, IConfiguration configuration,
    GitServiceClient git, RepositoryStatus status, RepositorySensor sensor, ILogger<RepositoryFetchTask> logger) : BackgroundService
{
    public static readonly TimeSpan Round = TimeSpan.FromMinutes(1);

    /// <summary>After a failure the next try comes after the interval, but at most this much later (§5.6).</summary>
    public static readonly TimeSpan RetryAtMost = TimeSpan.FromHours(1);

    private static readonly TimeSpan StorageEvery = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<Guid, Task> running = new();
    private readonly CancellationTokenSource stopping = new();
    private SemaphoreSlim? parallel;
    private DateTime lastCleanup = DateTime.MinValue;

    private SemaphoreSlim Parallel => LazyInitializer.EnsureInitialized(ref parallel, () => new SemaphoreSlim(Math.Max(1, options.CurrentValue.MaxParallelFetches)));

    /// <summary>Starts a fetch unless one runs for the repository; true when this call started it.</summary>
    public bool Request(Guid id, RepositoryFetchTrigger trigger, string? byName)
    {
        if (stopping.IsCancellationRequested)
        {
            return false;
        }
        lock (running)
        {
            if (running.ContainsKey(id))
            {
                return false;
            }
            // The fetch starts once it is in the list, so its end always finds itself there to remove.
            var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            running[id] = Task.Run(async () =>
            {
                await listed.Task;
                await RunAsync(id, trigger, byName);
            });
            listed.SetResult();
            return true;
        }
    }

    public bool IsFetching(Guid id) => running.ContainsKey(id);

    /// <summary>The fetch that runs for the repository, or a finished task: for the tests and for callers that wait.</summary>
    public Task WhenDoneAsync(Guid id) => running.TryGetValue(id, out var task) ? task : Task.CompletedTask;

    private async Task RunAsync(Guid id, RepositoryFetchTrigger trigger, string? byName)
    {
        try
        {
            await Parallel.WaitAsync(stopping.Token);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RepositoryFetch>().RunAsync(id, trigger, byName, stopping.Token);
            }
            finally
            {
                Parallel.Release();
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Shutting down: the next start fetches again.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The fetch of repository {Id} failed", id);
        }
        finally
        {
            running.TryRemove(id, out _);
            try
            {
                await sensor.RefreshAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The Git repositories sensor couldn't be written");
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!RepositorySetup.Configured(configuration))
        {
            return;
        }
        using var linked = stoppingToken.Register(stopping.Cancel);
        // The app migrates first; a minute later the copies are looked at.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The fetch task's round failed");
            }
            try
            {
                await Task.Delay(Round, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One round: the git service's health and storage, the sensor, the repositories that are due, the log's retention.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        var now = Clock.UtcNow;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PnmtdDbContext>();
        var any = await db.Repositories.AnyAsync(ct);
        if (any)
        {
            if (await git.HealthAsync(ct) is null)
            {
                status.Failed(now);
            }
            else if (status.Storage.At is not { } at || now - at >= StorageEvery)
            {
                try
                {
                    status.Read(await git.StorageAsync(ct), now);
                }
                catch (GitServiceUnavailableException)
                {
                    status.Failed(now);
                }
            }
            else
            {
                status.Answered();
            }
            await sensor.RefreshAsync(ct);
        }
        foreach (var id in await DueAsync(db, now, ct))
        {
            Request(id, RepositoryFetchTrigger.Interval, null);
        }
        db.UpdateKeyValueTimestampToNow(Models.Enums.KeyValueKeyEnums.LAST_REPOSITORY_FETCH_ROUND);
        if (now - lastCleanup >= TimeSpan.FromDays(1))
        {
            var before = now.AddDays(-Math.Max(1, options.CurrentValue.FetchLogDays));
            await db.RepositoryFetches.Where(f => f.StartedAt < before).ExecuteDeleteAsync(ct);
            lastCleanup = now;
        }
    }

    /// <summary>
    /// Due: fetching by itself, tested, with a branch, and its interval since the last fetch passed; after a failure at most an hour
    /// later. Never fetched: now.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> DueAsync(PnmtdDbContext db, DateTime now, CancellationToken ct)
    {
        var candidates = await db.Repositories.AsNoTracking()
            .Where(r => r.AutoFetch && r.Branch != null && r.State != RepositoryState.NotTested)
            .Select(r => new { r.Id, r.LastFetchAt, r.FetchMinutes, r.Failures })
            .ToListAsync(ct);
        return candidates.Where(r => r.LastFetchAt is not { } last || last + Wait(r.FetchMinutes, r.Failures) <= now).Select(r => r.Id).ToList();
    }

    public static TimeSpan Wait(int fetchMinutes, int failures)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(5, fetchMinutes));
        return failures > 0 && interval > RetryAtMost ? RetryAtMost : interval;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await stopping.CancelAsync();
        await base.StopAsync(cancellationToken);
    }

    public override void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
        parallel?.Dispose();
        base.Dispose();
    }
}
