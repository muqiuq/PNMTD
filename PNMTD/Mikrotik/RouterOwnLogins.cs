using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Mikrotik;
using PNMTD.Models.Db;

namespace PNMTD.Mikrotik;

/// <summary>
/// PNMT's own logins on a router (docs/cookie-access-plan.md §4.2, docs/fix-run1-plan.md §6.2), one rule for the access watch and the
/// login warnings: the poll's <c>pnmt</c> from PNMTD's address as the router sees it, and PNMT's jobs as their admin from that address
/// while they run, two minutes either side.
/// </summary>
public static class RouterOwnLogins
{
    /// <summary>A job's login may come a little before its start or after its end.</summary>
    public static readonly TimeSpan JobSlack = TimeSpan.FromMinutes(2);

    /// <summary>From PNMTD's address as the router sees it (the poll's own session's).</summary>
    public static bool FromPnmt(MikrotikRouterEntity router, string? source) =>
        router.PnmtAddress is { Length: > 0 } address && string.Equals(address, source, StringComparison.OrdinalIgnoreCase);

    /// <summary>The poll's own login: <c>pnmt</c> from PNMTD's address.</summary>
    public static bool IsPoll(MikrotikRouterEntity router, string user, string? source) =>
        FromPnmt(router, source) && string.Equals(user, RouterPoll.UserName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The poll's login, or a job's admin from PNMTD's address while that job ran.</summary>
    public static async Task<bool> IsOwnAsync(PnmtdDbContext db, MikrotikRouterEntity router, string user, string? source, DateTime at, CancellationToken ct)
    {
        if (!FromPnmt(router, source))
        {
            return false;
        }
        if (IsPoll(router, user, source))
        {
            return true;
        }
        var name = user.ToLowerInvariant();
        var startedBefore = at + JobSlack;
        var endedAfter = at - JobSlack;
        return await db.MikrotikJobs.AsNoTracking().AnyAsync(j => j.SensorId == router.SensorId && j.AdminUsername != null && j.AdminUsername.ToLower() == name
            && j.StartedAt != null && j.StartedAt <= startedBefore && (j.FinishedAt == null || j.FinishedAt >= endedAfter), ct);
    }
}
