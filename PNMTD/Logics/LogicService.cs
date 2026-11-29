using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// Changing logics (docs/logic-plan.md §8, §9): create, change, switch, reorder, duplicate, delete; each save validated (the definition,
/// its references, its placeholders, the actions' rights, cycles through pass through), its references rewritten, the catalog refreshed.
/// Every change runs under one lock for all logics, so two saves at once can't each pass the cycle check and close a circle together, nor
/// pass <c>Logic:MaxLogics</c>. The audit is the endpoint's <c>[Audit]</c> with the <c>[Audited]</c> entity's changes; the service names
/// the target and a summary.
/// </summary>
public sealed class LogicService(PnmtdDbContext db, LogicValidator validator, LogicQueries queries, LogicCatalog catalog, IOptionsMonitor<LogicOptions> options)
{
    /// <summary>"PNMTLGC1": every change to logics, one at a time.</summary>
    public const long WriteLock = 0x504E4D544C474331;

    /// <summary>What a run switched off with its logic says (§4.4).</summary>
    public const string SwitchedOff = "the logic was switched off";

    public async Task<LogicDetail> CreateAsync(LogicRequest request, LogicActor actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var fields = await validator.ValidateAsync(request, actor, ct);
        await CheckNameAsync(fields, null, ct);
        await CheckRoomAsync(ct);
        var now = Now();
        var logic = new LogicEntity
        {
            Id = Guid.CreateVersion7(now), Position = await NextPositionAsync(ct), CreatedAt = now, CreatedById = actor.UserId, CreatedByName = Cut(actor.Name),
        };
        Apply(logic, fields);
        Touch(logic, actor, now);
        if (logic.Enabled)
        {
            await CheckCycleAsync(logic.Id, logic.Name, fields.Definition, ct);
        }
        db.Logics.Add(logic);
        db.LogicReferences.AddRange(LogicReferences.Rows(logic.Id, fields.Definition));
        AuditLog.Target(Target(logic));
        AuditLog.Summary($"{logic.Name} created, {(logic.Enabled ? "on" : "off")}: {Sentence(logic.Mode, fields.Definition)}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
        return await queries.GetAsync(logic.Id, ct);
    }

    /// <summary>
    /// The editor's save (§8.2): 409 <c>edit_conflict</c> when it changed since the editor loaded it, then as create. Its open runs stay, with
    /// the end actions they started with (§4.4); switched off with it, they end.
    /// </summary>
    public async Task<LogicDetail> UpdateAsync(Guid id, LogicRequest request, LogicActor actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var logic = await db.Logics.SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Logic");
        if (request.UpdatedAt is { } loaded && Micro(Clock.AsUtc(loaded)) != Micro(logic.UpdatedAt))
        {
            throw new ApiException(StatusCodes.Status409Conflict, LogicErrors.EditConflict,
                $"{logic.UpdatedByName ?? "Someone"} saved {logic.Name} in the meantime.",
                extensions: new Dictionary<string, object?> { ["by"] = logic.UpdatedByName, ["at"] = logic.UpdatedAt });
        }
        var fields = await validator.ValidateAsync(request, actor, ct);
        await CheckNameAsync(fields, id, ct);
        var before = logic.Name;
        var definition = LogicDefinitions.Write(fields.Definition);
        var parts = new List<string>();
        if (logic.Name != fields.Name)
        {
            parts.Add($"renamed {fields.Name}");
        }
        if (logic.Description != fields.Description)
        {
            parts.Add("description changed");
        }
        if (logic.Mode != fields.Mode)
        {
            parts.Add(fields.Mode == LogicMode.WhileItLasts ? "now while it lasts" : "now each time");
        }
        if (logic.Definition != definition && LogicDefinitions.Write(LogicValidator.Normalize(Read(logic.Definition))) != definition)
        {
            parts.Add($"now: {Sentence(fields.Mode, fields.Definition)}");
        }
        var ended = 0;
        if (logic.Enabled != fields.Enabled)
        {
            parts.Add(fields.Enabled ? "switched on" : "switched off");
        }
        if (fields.Enabled)
        {
            await CheckCycleAsync(id, fields.Name, fields.Definition, ct);
        }
        else if (logic.Enabled)
        {
            ended = await EndOpenRunsAsync(id, ct);
        }
        AuditLog.Target(Target(logic));
        if (parts.Count == 0)
        {
            AuditLog.Summary($"{logic.Name}: unchanged");
            await transaction.CommitAsync(ct);
            return await queries.GetAsync(id, ct);
        }
        Apply(logic, fields);
        Touch(logic, actor, Now());
        await LogicReferences.RewriteAsync(db, id, fields.Definition, ct);
        AuditLog.Summary($"{before}: {string.Join("; ", parts)}{Ended(ended)}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
        return await queries.GetAsync(id, ct);
    }

    /// <summary>
    /// On or off (§4.4, §7.4): on checks cycles through pass through (409 <c>logic_cycle</c>); off ends its waiting and open runs, without their
    /// end actions (the board messages run out by themselves).
    /// </summary>
    public async Task<LogicDetail> SwitchAsync(Guid id, bool enabled, LogicActor actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var logic = await db.Logics.SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Logic");
        AuditLog.Target(Target(logic));
        if (logic.Enabled == enabled)
        {
            AuditLog.Summary($"{logic.Name}: {(enabled ? "on" : "off")} already");
            await transaction.CommitAsync(ct);
            return await queries.GetAsync(id, ct);
        }
        var ended = 0;
        if (enabled)
        {
            await CheckCycleAsync(id, logic.Name, LogicValidator.Normalize(Read(logic.Definition)), ct);
        }
        else
        {
            ended = await EndOpenRunsAsync(id, ct);
        }
        logic.Enabled = enabled;
        Touch(logic, actor, Now());
        AuditLog.Summary($"{logic.Name} switched {(enabled ? "on" : "off")}{Ended(ended)}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
        return await queries.GetAsync(id, ct);
    }

    /// <summary>The new order (§8.1): every logic's id once, 400 otherwise. The task runs them in this order.</summary>
    public async Task ReorderAsync(IReadOnlyList<Guid>? ids, LogicActor actor, CancellationToken ct)
    {
        new ApiValidator().Check(ids is not null, "ids", "Every logic's id, in the new order.").ThrowIfInvalid();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var logics = await db.Logics.ToListAsync(ct);
        var known = logics.Select(l => l.Id).ToHashSet();
        new ApiValidator()
            .Check(ids!.Count == ids.Distinct().Count(), "ids", "Each logic once.")
            .Check(ids.All(known.Contains), "ids", "Only logics that exist.")
            .Check(known.All(ids.Contains), "ids", "Every logic: one was added or is missing, reload the list.")
            .ThrowIfInvalid();
        var byId = logics.ToDictionary(l => l.Id);
        for (var i = 0; i < ids.Count; i++)
        {
            byId[ids[i]].Position = i;
        }
        AuditLog.Summary($"Logics reordered: {string.Join(", ", ids.Select(i => byId[i].Name))}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
    }

    /// <summary>
    /// A copy, off, last in the order, named "… (copy)" (made unique). Its actions' rights are checked as for a save (§9.1): a copy can't
    /// give anyone a right either.
    /// </summary>
    public async Task<LogicDetail> DuplicateAsync(Guid id, LogicActor actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var source = await db.Logics.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Logic");
        var definition = LogicValidator.Normalize(Read(source.Definition));
        LogicValidator.CheckRights(definition, actor.Rights);
        await CheckRoomAsync(ct);
        var now = Now();
        var name = await FreeNameAsync(source.Name, ct);
        var copy = new LogicEntity
        {
            Id = Guid.CreateVersion7(now), Name = name, NormalizedName = LogicValidator.Normalized(name), Description = source.Description, Enabled = false,
            Mode = source.Mode, Definition = LogicDefinitions.Write(definition), Position = await NextPositionAsync(ct), CreatedAt = now,
            CreatedById = actor.UserId, CreatedByName = Cut(actor.Name),
        };
        Touch(copy, actor, now);
        db.Logics.Add(copy);
        db.LogicReferences.AddRange(LogicReferences.Rows(copy.Id, definition));
        AuditLog.Target(AuditTarget.Of(AuditTargets.Logic, copy.Id, copy.Name, source.Id));
        AuditLog.Summary($"{copy.Name} created as a copy of {source.Name}, off");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
        return await queries.GetAsync(copy.Id, ct);
    }

    /// <summary>Deletes it with its runs and references (§4.4): its open runs go without their end actions.</summary>
    public async Task DeleteAsync(Guid id, LogicActor actor, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(ct);
        var logic = await db.Logics.SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Logic");
        var runs = await db.LogicRuns.CountAsync(r => r.LogicId == id, ct);
        var open = await db.LogicRuns.CountAsync(r => r.LogicId == id && (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open), ct);
        AuditLog.Target(Target(logic));
        AuditLog.Summary($"{logic.Name} deleted with {Count(runs, "run")}{(open > 0 ? $", {open} of them open" : "")}");
        db.Logics.Remove(logic);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        catalog.Invalidate();
    }

    // --- Rules -------------------------------------------------------------------------------------------------------------------------

    private Task LockAsync(CancellationToken ct) => db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [WriteLock], ct);

    private async Task CheckNameAsync(LogicFields fields, Guid? id, CancellationToken ct)
    {
        var other = id ?? Guid.Empty;
        if (await db.Logics.AnyAsync(l => l.NormalizedName == fields.NormalizedName && l.Id != other, ct))
        {
            throw ApiException.Conflict(LogicErrors.DuplicateName, $"A logic named {fields.Name} exists already.");
        }
    }

    private async Task CheckRoomAsync(CancellationToken ct)
    {
        var max = Math.Max(1, options.CurrentValue.MaxLogics);
        if (await db.Logics.CountAsync(ct) >= max)
        {
            throw ApiException.Conflict(LogicErrors.TooManyLogics, $"PNMT holds at most {max} logics (Logic:MaxLogics): delete one first.");
        }
    }

    /// <summary>
    /// 409 <c>logic_cycle</c> (§7.4) when the logic, on with this definition, would close a circle through pass through with the enabled
    /// logics: "Would loop: A → B → A", the logics in order in <c>logics</c>.
    /// </summary>
    private async Task CheckCycleAsync(Guid id, string name, LogicDefinition definition, CancellationToken ct)
    {
        if (!LogicGraph.Writes(definition).Any())
        {
            return;
        }
        var others = await db.Logics.AsNoTracking().Where(l => l.Enabled && l.Id != id).Select(l => new { l.Id, l.Name, l.Definition }).ToListAsync(ct);
        var nodes = others.Select(o => new LogicNode(o.Id, o.Name, true, LogicValidator.Normalize(Read(o.Definition))))
            .Append(new LogicNode(id, name, true, definition)).ToList();
        var sensors = await LogicGraph.SensorsAsync(db, nodes.Select(n => n.Definition), ct);
        if (new LogicGraph(nodes, sensors).CycleThrough(id) is { } cycle)
        {
            throw new ApiException(StatusCodes.Status409Conflict, LogicErrors.Cycle,
                $"{LogicGraph.Describe(cycle)}. A narrower scope or another code on one of them opens the circle.",
                extensions: new Dictionary<string, object?> { ["logics"] = cycle.Select(n => new LogicBrief(n.Id, n.Name, n.Enabled)).ToList() });
        }
    }

    /// <summary>Its waiting and open runs end, without their end actions (§4.4).</summary>
    private async Task<int> EndOpenRunsAsync(Guid id, CancellationToken ct)
    {
        var runs = await db.LogicRuns.Where(r => r.LogicId == id && (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open)).ToListAsync(ct);
        var now = Now();
        foreach (var run in runs)
        {
            run.State = LogicRunState.Ended;
            run.EndedAt = now;
            run.DueAt = null;
            run.Detail = SwitchedOff;
        }
        return runs.Count;
    }

    private async Task<int> NextPositionAsync(CancellationToken ct) => (await db.Logics.MaxAsync(l => (int?)l.Position, ct) ?? -1) + 1;

    /// <summary>"UPS (copy)", "UPS (copy 2)", … within the name's 100 characters.</summary>
    private async Task<string> FreeNameAsync(string name, CancellationToken ct)
    {
        var taken = (await db.Logics.Select(l => l.NormalizedName).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? " (copy)" : $" (copy {n})";
            var stem = name.Length + suffix.Length > LogicValidator.MaxName ? name[..(LogicValidator.MaxName - suffix.Length)].TrimEnd() : name;
            var candidate = stem + suffix;
            if (!taken.Contains(LogicValidator.Normalized(candidate)))
            {
                return candidate;
            }
        }
    }

    private static void Apply(LogicEntity logic, LogicFields fields)
    {
        logic.Name = fields.Name;
        logic.NormalizedName = fields.NormalizedName;
        logic.Description = fields.Description;
        logic.Enabled = fields.Enabled;
        logic.Mode = fields.Mode;
        logic.Definition = LogicDefinitions.Write(fields.Definition);
    }

    private static void Touch(LogicEntity logic, LogicActor actor, DateTime now)
    {
        logic.UpdatedAt = now;
        logic.UpdatedById = actor.UserId;
        logic.UpdatedByName = Cut(actor.Name);
    }

    private static LogicDefinition Read(string json) => LogicDefinitions.Read(json);

    /// <summary>Now, at PostgreSQL's precision (microseconds), so that the editor's <c>updatedAt</c> compares equal after the round trip.</summary>
    private static DateTime Now() => Micro(Clock.UtcNow);

    private static DateTime Micro(DateTime t) => new(t.Ticks - (t.Ticks % 10), DateTimeKind.Utc);

    private static string Cut(string name) => name.Length <= 200 ? name : name[..200];

    private static string Ended(int ended) => ended == 0 ? "" : $", {Count(ended, "open run")} ended";

    private static string Count(int n, string what) => $"{n} {(n == 1 ? what : what + "s")}";

    private static AuditTarget Target(LogicEntity logic) => AuditTarget.Of(AuditTargets.Logic, logic.Id, logic.Name);

    /// <summary>A line for the audit entry: "while it lasts, 2 actions (a board message, a Pushover), 1 when it's over".</summary>
    private static string Sentence(LogicMode mode, LogicDefinition d)
    {
        var actions = string.Join(", ", d.Actions.Select(a => LogicValidator.What(a.Kind)));
        var end = d.EndActions.Count == 0 ? "" : $", {d.EndActions.Count} when it's over";
        return $"{(mode == LogicMode.WhileItLasts ? "while it lasts" : "each time")} on {LogicCodes.Describe(d.Trigger)}: {actions}{end}";
    }
}
