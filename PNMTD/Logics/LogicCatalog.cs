using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>An enabled logic as the catalog holds it: its row's fields and its definition, read once.</summary>
public sealed record LogicEntry(Guid Id, string Name, int Position, LogicMode Mode, LogicDefinition Definition, string DefinitionJson);

/// <summary>
/// The enabled logics in memory (docs/logic-plan.md §6): whether any is on, and whether a sensor is covered by an enabled logic's scope, for
/// the notification task's hand-over; and the logics in the page's order with their parsed definitions, for the logic task. Refreshed when
/// a logic is saved, switched or deleted (<see cref="Invalidate"/>), and in any case after <see cref="MaxAge"/>, so a change written
/// without the API (a restore, another instance) is seen within a minute.
/// </summary>
public sealed class LogicCatalog(IDbContextFactory<PnmtdDbContext> dbs)
{
    /// <summary>How long a read is kept without <see cref="Invalidate"/>.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim loading = new(1, 1);
    private volatile Snapshot? current;
    private int version;

    private sealed record Snapshot(IReadOnlyList<LogicEntry> Logics, DateTime ReadAt, int Version);

    /// <summary>A logic was saved, switched, reordered or deleted: read them again at the next use.</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref version);
        current = null;
    }

    /// <summary>The enabled logics in the page's order (<see cref="LogicEntity.Position"/>, then name).</summary>
    public async Task<IReadOnlyList<LogicEntry>> EnabledAsync(CancellationToken ct)
    {
        var snapshot = current;
        if (snapshot is not null && Clock.UtcNow - snapshot.ReadAt < MaxAge && Clock.UtcNow >= snapshot.ReadAt)
        {
            return snapshot.Logics;
        }
        await loading.WaitAsync(ct);
        try
        {
            snapshot = current;
            if (snapshot is not null && Clock.UtcNow - snapshot.ReadAt < MaxAge && Clock.UtcNow >= snapshot.ReadAt)
            {
                return snapshot.Logics;
            }
            var at = Volatile.Read(ref version);
            await using var db = await dbs.CreateDbContextAsync(ct);
            var rows = await db.Logics.AsNoTracking().Where(l => l.Enabled).OrderBy(l => l.Position).ThenBy(l => l.Name)
                .Select(l => new { l.Id, l.Name, l.Position, l.Mode, l.Definition }).ToListAsync(ct);
            var logics = rows.Select(l => new LogicEntry(l.Id, l.Name, l.Position, l.Mode, LogicDefinitionShape.Read(l.Definition), l.Definition)).ToList();
            if (Volatile.Read(ref version) == at)
            {
                current = new Snapshot(logics, Clock.UtcNow, at);
            }
            return logics;
        }
        finally
        {
            loading.Release();
        }
    }

    /// <summary>Whether any logic is on: with none, the notification task writes no hand-over (§6).</summary>
    public async Task<bool> AnyAsync(CancellationToken ct) => (await EnabledAsync(ct)).Count > 0;

    /// <summary>Whether an enabled logic's trigger scope covers the sensor (by its scope only, §6).</summary>
    public async Task<bool> CoversAsync(Guid sensorId, Guid hostId, Importance importance, CancellationToken ct) =>
        (await EnabledAsync(ct)).Any(l => LogicScopes.Covers(l.Definition.Trigger.Scope, sensorId, hostId, importance));
}
