using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1;
using PNMTD.Api.V1.Contracts;
using PNMTD.Boards;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

/// <summary>
/// Reading logics and runs (docs/logic-plan.md §8, §13): the list in the task's order with each logic's references by name, its open runs,
/// last run, runs in 24 hours and problems; one logic with its neighbours through pass through; the runs, paged and as CSV; the templates;
/// and where an object is used. Without <i>Logic: Edit</i> (<c>secrets: false</c>), a notification address shows masked, as a rule's
/// recipient does for a viewer: a Pushover key or a webhook's URL can carry a secret.
/// </summary>
public sealed class LogicQueries(PnmtdDbContext db, IOptionsMonitor<LogicOptions> options)
{
    /// <summary>The runs' CSV holds at most this many, the newest.</summary>
    public const int MaxCsvRows = 10_000;

    public Task<IReadOnlyList<LogicListItem>> ListAsync(CancellationToken ct) => ListAsync(true, ct);

    /// <summary>Every logic, in the task's order (§8.1).</summary>
    public async Task<IReadOnlyList<LogicListItem>> ListAsync(bool secrets, CancellationToken ct)
    {
        var rows = await db.Logics.AsNoTracking().OrderBy(l => l.Position).ThenBy(l => l.Name).ToListAsync(ct);
        var facts = await FactsAsync(rows, ct);
        return rows.Select(r =>
        {
            var f = facts.Of(r);
            return new LogicListItem(r.Id, r.Name, r.Description, r.Enabled, r.Position, r.Mode, Shown(f.Definition, secrets), f.Names, f.OpenNow, f.LastRun,
                f.Runs24h, f.Problems, r.UpdatedAt, r.UpdatedByName);
        }).ToList();
    }

    public Task<LogicDetail> GetAsync(Guid id, CancellationToken ct) => GetAsync(id, true, ct);

    /// <summary>One logic for the editor (§8.2): as in the list, and who made it, and its neighbours through pass through (§7.4).</summary>
    public async Task<LogicDetail> GetAsync(Guid id, bool secrets, CancellationToken ct)
    {
        var row = await db.Logics.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Logic");
        var f = (await FactsAsync([row], ct)).Of(row);
        var graph = await GraphAsync(ct);
        static IReadOnlyList<LogicBrief> Briefs(IEnumerable<LogicNode> nodes) => nodes.Select(n => new LogicBrief(n.Id, n.Name, n.Enabled)).ToList();
        return new LogicDetail(row.Id, row.Name, row.Description, row.Enabled, row.Position, row.Mode, Shown(f.Definition, secrets), f.Names, f.OpenNow,
            f.LastRun, f.Runs24h, f.Problems, row.CreatedAt, row.CreatedByName, row.UpdatedAt, row.UpdatedByName, Briefs(graph.Previous(id)),
            Briefs(graph.Next(id)));
    }

    /// <summary>Every logic as the graph of §7.4, off ones too: the editor shows them, with whether they are on.</summary>
    public async Task<LogicGraph> GraphAsync(CancellationToken ct)
    {
        var all = await db.Logics.AsNoTracking().OrderBy(l => l.Position).ThenBy(l => l.Name).Select(l => new { l.Id, l.Name, l.Enabled, l.Definition })
            .ToListAsync(ct);
        var nodes = all.Select(l => new LogicNode(l.Id, l.Name, l.Enabled, Definition(l.Definition))).ToList();
        return new LogicGraph(nodes, await LogicGraph.SensorsAsync(db, nodes.Select(n => n.Definition), ct));
    }

    /// <summary>The runs, newest first (§8.4): by logic, sensor, states and time; test runs only when asked for.</summary>
    public async Task<Paged<LogicRunItem>> RunsAsync(LogicRunQuery query, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(query);
        var runs = Filter(query);
        var total = await runs.CountAsync(ct);
        var rows = await runs.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new Paged<LogicRunItem>(await LogicRunItems.ToItemsAsync(db, rows, ct), page, size, total);
    }

    public async Task<LogicRunItem> RunAsync(Guid id, CancellationToken ct)
    {
        var run = await db.LogicRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound("Logic run");
        return await LogicRunItems.ToItemAsync(db, run, ct);
    }

    /// <summary>The runs as CSV, the filter's, at most 10,000, the newest first: a run per line, its actions in one field.</summary>
    public async Task<string> RunsCsvAsync(LogicRunQuery query, CancellationToken ct)
    {
        var rows = await Filter(query).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(MaxCsvRows).ToListAsync(ct);
        var items = await LogicRunItems.ToItemsAsync(db, rows, ct);
        var csv = new StringBuilder();
        csv.AppendLine("Started,Logic,Host,Sensor,Code,Message,State,Detail,Test,Due,Ended,Matches,Escalation steps,Actions,When it's over,Chain");
        static string Time(DateTime? utc) => utc is { } t ? Clock.ToLocal(t).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "";
        static string Steps(IReadOnlyList<LogicStepResult> steps) =>
            string.Join("; ", steps.Select(s => $"{LogicValidator.What(s.Kind)}: {s.Outcome}{(s.Detail.Length > 0 ? $" ({s.Detail})" : "")}"));
        foreach (var r in items)
        {
            csv.AppendLine(string.Join(",", new[]
            {
                Time(r.StartedAt), r.LogicName, r.HostName, r.SensorName, r.EventCode.ToString(CultureInfo.InvariantCulture), r.EventMessage, r.State.ToString(),
                r.Detail, r.Test ? "test" : "", Time(r.DueAt), Time(r.EndedAt), r.Matches.ToString(CultureInfo.InvariantCulture),
                r.EscalationStep.ToString(CultureInfo.InvariantCulture), Steps(r.Steps), Steps(r.EndSteps), string.Join(" → ", r.Chain.Select(c => c.Name)),
            }.Select(AuditLogController.Csv)));
        }
        return csv.ToString();
    }

    /// <summary>The templates (§8.1): the use cases of §3 to start from, with empty ids to fill.</summary>
    public Task<IReadOnlyList<LogicTemplate>> TemplatesAsync(CancellationToken ct) => Task.FromResult(LogicTemplates.All);


    /// <summary>
    /// Where an object is used (§8.5): the logics that name it (from <c>logic_references</c>), in the task's order; for a sensor or a host
    /// also the open runs on it, or on the host's sensors, oldest first.
    /// </summary>
    public async Task<LogicUsedBy> UsedByAsync(LogicReferenceKind kind, Guid id, CancellationToken ct)
    {
        var logics = await (from r in db.LogicReferences.AsNoTracking()
                            where r.Kind == kind && r.TargetId == id
                            join l in db.Logics.AsNoTracking() on r.LogicId equals l.Id
                            orderby l.Position, l.Name
                            select new LogicBrief(l.Id, l.Name, l.Enabled)).ToListAsync(ct);
        IReadOnlyList<LogicOpenRun> open = [];
        if (kind is LogicReferenceKind.Sensor or LogicReferenceKind.Host)
        {
            var runs = Open(db.LogicRuns.AsNoTracking());
            runs = kind == LogicReferenceKind.Sensor ? runs.Where(r => r.SensorId == id) : runs.Where(r => r.HostId == id);
            open = await (from r in runs
                          join l in db.Logics.AsNoTracking() on r.LogicId equals l.Id
                          orderby r.StartedAt
                          select new LogicOpenRun(r.Id, r.LogicId, l.Name, r.SensorId, r.StartedAt)).ToListAsync(ct);
        }
        return new LogicUsedBy(logics, open);
    }

    // --- Shared ------------------------------------------------------------------------------------------------------------------------

    /// <summary>A stored definition, read and normalized.</summary>
    public static LogicDefinition Definition(string json) => LogicValidator.Normalize(LogicDefinitions.Read(json));

    /// <summary>The definition as the caller may see it: a notification address masked without <i>Logic: Edit</i>.</summary>
    public static LogicDefinition Shown(LogicDefinition d, bool secrets) =>
        secrets ? d : d with { Actions = [.. d.Actions.Select(Masked)], EndActions = [.. d.EndActions.Select(Masked)] };

    private static LogicAction Masked(LogicAction a) =>
        a is { Kind: LogicActionKind.Address, Address: { } address } ? a with { Address = NotificationProviders.Mask(address, NotificationProviders.Match(address) ?? "") } : a;

    /// <summary>Waiting or open runs, not tests: what <i>open now</i> counts.</summary>
    private static IQueryable<LogicRunEntity> Open(IQueryable<LogicRunEntity> runs) =>
        runs.Where(r => (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open) && !r.Test);

    private IQueryable<LogicRunEntity> Filter(LogicRunQuery query)
    {
        var runs = db.LogicRuns.AsNoTracking();
        if (!query.Tests)
        {
            runs = runs.Where(r => !r.Test);
        }
        if (query.LogicId is { } logic)
        {
            runs = runs.Where(r => r.LogicId == logic);
        }
        if (query.SensorId is { } sensor)
        {
            runs = runs.Where(r => r.SensorId == sensor);
        }
        if (query.States is { Count: > 0 } states)
        {
            var list = states.Distinct().ToList();
            runs = runs.Where(r => list.Contains(r.State));
        }
        if (query.From is { } from)
        {
            var since = Clock.AsUtc(from);
            runs = runs.Where(r => r.StartedAt >= since);
        }
        if (query.To is { } to)
        {
            var until = Clock.AsUtc(to);
            runs = runs.Where(r => r.StartedAt < until);
        }
        if (Services.Domain.Text.Pattern(query.Search) is { } pattern)
        {
            runs = runs.Where(r => EF.Functions.ILike(r.LogicName, pattern, @"\") || (r.EventMessage != null && EF.Functions.ILike(r.EventMessage, pattern, @"\"))
                || (r.Detail != null && EF.Functions.ILike(r.Detail, pattern, @"\")));
        }
        return runs;
    }

    /// <summary>What the list says about each logic: its definition, references by name, counts and problems.</summary>
    private sealed record Fact(LogicDefinition Definition, IReadOnlyList<LogicRefName> Names, int OpenNow, LogicLastRun? LastRun, int Runs24h,
        IReadOnlyList<string> Problems);

    private sealed class Facts(Dictionary<Guid, Fact> byId)
    {
        public Fact Of(LogicEntity logic) => byId[logic.Id];
    }

    private async Task<Facts> FactsAsync(IReadOnlyList<LogicEntity> logics, CancellationToken ct)
    {
        var definitions = logics.ToDictionary(l => l.Id, l => Definition(l.Definition));
        var refs = definitions.ToDictionary(d => d.Key, d => LogicReferences.Of(d.Value));
        var names = await NamesAsync(refs.Values.SelectMany(r => r).Distinct().ToList(), ct);
        var ids = logics.Select(l => l.Id).ToList();
        var now = Clock.UtcNow;
        var dayAgo = now.AddHours(-24);
        var hourAgo = now.AddHours(-1);
        var open = await Open(db.LogicRuns.AsNoTracking()).Where(r => ids.Contains(r.LogicId)).GroupBy(r => r.LogicId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var day = await db.LogicRuns.AsNoTracking().Where(r => ids.Contains(r.LogicId) && !r.Test && r.StartedAt >= dayAgo).GroupBy(r => r.LogicId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var last = (await db.LogicRuns.AsNoTracking().Where(r => ids.Contains(r.LogicId) && !r.Test).GroupBy(r => r.LogicId)
                .Select(g => g.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Select(r => new { r.LogicId, r.Id, r.State, r.StartedAt }).First())
                .ToListAsync(ct))
            .ToDictionary(r => r.LogicId, r => new LogicLastRun(r.Id, r.State, r.StartedAt));
        var throttled = (await db.LogicRuns.AsNoTracking()
            .Where(r => ids.Contains(r.LogicId) && !r.Test && r.State == LogicRunState.Throttled && r.StartedAt >= hourAgo)
            .Select(r => r.LogicId).Distinct().ToListAsync(ct)).ToHashSet();
        var perHour = options.CurrentValue.MaxRunsPerHour;
        return new Facts(logics.ToDictionary(l => l.Id, l =>
        {
            var named = refs[l.Id].Select(r => names[r]).ToList();
            var problems = named.Select(Problem).OfType<string>().ToList();
            if (throttled.Contains(l.Id))
            {
                problems.Add($"Throttled in the last hour: more than {perHour} runs with actions in an hour (Logic:MaxRunsPerHour).");
            }
            return new Fact(definitions[l.Id], named, open.GetValueOrDefault(l.Id), last.GetValueOrDefault(l.Id), day.GetValueOrDefault(l.Id), problems);
        }));
    }

    public const string MessagesOff = "messages off";
    public const string SwitchedOff = "switched off";
    public const string Deactivated = "deactivated";
    public const string Archived = "archived";

    /// <summary>A reference's problem, in a line, or null.</summary>
    private static string? Problem(LogicRefName n) => n switch
    {
        { Exists: false } => $"Uses a {Word(n.Kind)} that was deleted.",
        { Kind: LogicReferenceKind.Board, Detail: SwitchedOff } => $"Board {n.Name} is switched off.",
        { Kind: LogicReferenceKind.Board, Detail: MessagesOff } => $"Board {n.Name} doesn't show messages (its Look → Messages is off).",
        { Kind: LogicReferenceKind.User, Detail: Deactivated } => $"{n.Name}'s account is deactivated.",
        { Kind: LogicReferenceKind.Checklist, Detail: Archived } => $"Checklist {n.Name} is archived.",
        _ => null,
    };

    private static string Word(LogicReferenceKind kind) => kind switch
    {
        LogicReferenceKind.Sensor => "sensor",
        LogicReferenceKind.Host => "host",
        LogicReferenceKind.Board => "board",
        LogicReferenceKind.User => "user",
        LogicReferenceKind.Group => "group",
        LogicReferenceKind.Responsibility => "responsibility",
        _ => "checklist",
    };

    /// <summary>
    /// The objects by name (§8.1): a sensor with its host as the detail, a board with <i>switched off</i> or <i>messages off</i>, a user
    /// <i>deactivated</i>, a checklist <i>archived</i>; one deleted as "(deleted)", not existing.
    /// </summary>
    public async Task<Dictionary<(LogicReferenceKind Kind, Guid Id), LogicRefName>> NamesAsync(IReadOnlyList<(LogicReferenceKind Kind, Guid Id)> refs,
        CancellationToken ct)
    {
        List<Guid> Ids(LogicReferenceKind kind) => refs.Where(r => r.Kind == kind).Select(r => r.Id).Distinct().ToList();
        var found = new Dictionary<(LogicReferenceKind, Guid), LogicRefName>();
        void Add(LogicReferenceKind kind, Guid id, string name, string? detail) => found[(kind, id)] = new LogicRefName(kind, id, name, true, detail);
        if (Ids(LogicReferenceKind.Sensor) is { Count: > 0 } sensors)
        {
            foreach (var s in await db.Sensors.AsNoTracking().Where(s => sensors.Contains(s.Id)).Select(s => new { s.Id, s.Name, Host = s.Parent.Name }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Sensor, s.Id, s.Name, s.Host);
            }
        }
        if (Ids(LogicReferenceKind.Host) is { Count: > 0 } hosts)
        {
            foreach (var h in await db.Hosts.AsNoTracking().Where(h => hosts.Contains(h.Id)).Select(h => new { h.Id, h.Name }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Host, h.Id, h.Name, null);
            }
        }
        if (Ids(LogicReferenceKind.Board) is { Count: > 0 } boards)
        {
            foreach (var b in await db.Boards.AsNoTracking().Where(b => boards.Contains(b.Id)).Select(b => new { b.Id, b.Name, b.Enabled, b.Layout }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Board, b.Id, b.Name, !b.Enabled ? SwitchedOff : BoardLayouts.Read(b.Layout).Look.Messages ? null : MessagesOff);
            }
        }
        if (Ids(LogicReferenceKind.User) is { Count: > 0 } users)
        {
            foreach (var u in await db.Users.AsNoTracking().Where(u => users.Contains(u.Id)).Select(u => new { u.Id, u.DisplayName, u.IsActive }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.User, u.Id, u.DisplayName, u.IsActive ? null : Deactivated);
            }
        }
        if (Ids(LogicReferenceKind.Group) is { Count: > 0 } groups)
        {
            foreach (var g in await db.Groups.AsNoTracking().Where(g => groups.Contains(g.Id)).Select(g => new { g.Id, g.Name }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Group, g.Id, g.Name, null);
            }
        }
        if (Ids(LogicReferenceKind.Responsibility) is { Count: > 0 } responsibilities)
        {
            foreach (var r in await db.Responsibilities.AsNoTracking().Where(r => responsibilities.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Responsibility, r.Id, r.Name, null);
            }
        }
        if (Ids(LogicReferenceKind.Checklist) is { Count: > 0 } checklists)
        {
            foreach (var c in await db.Checklists.AsNoTracking().Where(c => checklists.Contains(c.Id)).Select(c => new { c.Id, c.Name, c.ArchivedAt }).ToListAsync(ct))
            {
                Add(LogicReferenceKind.Checklist, c.Id, c.Name, c.ArchivedAt is null ? null : Archived);
            }
        }
        foreach (var r in refs)
        {
            found.TryAdd(r, new LogicRefName(r.Kind, r.Id, LogicRunItems.Deleted, false, null));
        }
        return found;
    }
}
