using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Repositories;

/// <summary>
/// The system sensor <i>Git repositories</i> (docs/git-repositories-plan.md §5.9), created with the first repository:
/// <list type="bullet">
/// <item><b>432</b> (<see cref="PNMTStatusCodes.REPOSITORY_SERVICE_PROBLEM"/>): the git service hasn't answered for 3 minutes, or its
///   volume has less than Repositories__MinFreeMb free;</item>
/// <item><b>431</b> (<see cref="PNMTStatusCodes.REPOSITORY_FETCH_FAILING"/>): otherwise, a repository that has fetched before failed its
///   last Repositories__FailuresBeforeAlarm fetches in a row; repositories that never fetched, and those that don't fetch by themselves,
///   raise nothing;</item>
/// <item><b>220</b> when neither holds.</item>
/// </list>
/// Written only when it changes, and nothing before the first repository.
/// </summary>
public sealed class RepositorySensor(IDbContextFactory<PnmtdDbContext> dbs, SystemSensors sensors, RepositoryStatus status, IOptionsMonitor<RepositoryOptions> options)
{
    public static readonly TimeSpan ServiceGrace = TimeSpan.FromMinutes(3);

    public const string Quiet = "Every repository's last fetch went well.";

    private readonly SemaphoreSlim gate = new(1, 1);
    private (int Code, string Message)? written;

    public async Task RefreshAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            if (!await db.Repositories.AnyAsync(ct))
            {
                return;
            }
            var state = await StateAsync(db, ct);
            if (written == state)
            {
                return;
            }
            if (written is null && await sensors.LastAsync(SystemSensorKeys.Repositories, ct) is { } last && last.Code == state.Code
                && last.Message == state.Message)
            {
                written = state;
                return;
            }
            await sensors.WriteAsync(SystemSensorKeys.Repositories, state.Code, state.Message, ct);
            written = state;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<(int Code, string Message)> StateAsync(PnmtdDbContext db, CancellationToken ct)
    {
        var o = options.CurrentValue;
        var now = Clock.UtcNow;
        var problems = new List<string>();
        if (status.UnavailableSince is { } since && now - since >= ServiceGrace)
        {
            problems.Add($"The git service (pnmtd-git) hasn't answered since {Clock.ToLocal(since):yyyy-MM-dd HH:mm}.");
        }
        else if (status.Storage.Storage?.FreeBytes is { } free && free < o.MinFreeMb * 1024 * 1024)
        {
            problems.Add($"Only {Size(free)} free on the git service's volume (Repositories__MinFreeMb {o.MinFreeMb}).");
        }
        if (problems.Count > 0)
        {
            return (PNMTStatusCodes.REPOSITORY_SERVICE_PROBLEM, Cut(string.Join(" ", problems)));
        }
        var limit = Math.Max(1, o.FailuresBeforeAlarm);
        var failing = await db.Repositories.AsNoTracking()
            .Where(r => r.AutoFetch && r.LastSuccessAt != null && r.Failures >= limit)
            .OrderBy(r => r.NormalizedName)
            .Select(r => new { r.Name, r.Failures, r.LastError })
            .ToListAsync(ct);
        if (failing.Count == 0)
        {
            return (PNMTStatusCodes.SYSTEM_OK, Quiet);
        }
        return (PNMTStatusCodes.REPOSITORY_FETCH_FAILING,
            Cut(string.Join(" ", failing.Select(r => $"Repository \"{r.Name}\": {r.Failures} failed fetches in a row ({r.LastError ?? "no reason"})."))));
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):N1} GB" : $"{bytes / (double)(1L << 20):N0} MB";

    private static string Cut(string text) => text.Length <= 1900 ? text : text[..1899] + "…";
}
