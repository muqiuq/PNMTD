using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Locations;
using PNMTD.Models.Db;
using PNMTD.Tools;

namespace PNMTD.Checklists;

/// <summary>
/// Checklists for MCP and Cookie (docs/checklists-plan.md §9), against the entities: the reads of <c>checklists_list</c>,
/// <c>checklist_get</c>, <c>checklists_today</c>, <c>checklist_runs_list</c>, <c>checklist_run_get</c> and <c>checklist_log</c>, and the
/// checklist the write tools answer with (their changes are <see cref="ChecklistService"/>'s and <see cref="ChecklistAssignmentService"/>'s).
/// Nothing here fills out a run: a checklist's worth is that a person looked (§16, question 7). Everything people wrote comes wrapped as
/// untrusted text; people's names through the masker, as Cookie knows people; pages only those a machine may read, so a sensitive one is
/// never named.
/// </summary>
public sealed class ChecklistToolService(PnmtdDbContext db, LocationTree tree, AvailabilityPlan plan)
{
    /// <summary>The shift log covers at most this many days per call.</summary>
    public const int MaxLogDays = 31;

    public static string ChecklistPath(Guid id) => $"operations/checklists/{id}";

    public static string RunPath(Guid id) => $"operations/checklists/runs/{id}";

    // --- shared ---------------------------------------------------------------------------------------------------------------------

    /// <summary>A run with its checklist's name; made by member initialisation, so that a query can still order and filter by it.</summary>
    private sealed class RunRow
    {
        public Guid Id { get; init; }
        public Guid ChecklistId { get; init; }
        public string Checklist { get; init; } = "";
        public Guid RevisionId { get; init; }
        public Guid? AssignmentId { get; init; }
        public DateOnly? OccurrenceDate { get; init; }
        public string? OccurrenceKey { get; init; }
        public DateTime? OpensAt { get; init; }
        public DateTime? DueAt { get; init; }
        public DateTime? WindowEndsAt { get; init; }
        public ChecklistRunState State { get; init; }
        public bool Late { get; init; }
        public Guid? AssigneeUserId { get; init; }
        public string? AssigneeName { get; init; }
        public string? AssigneeAs { get; init; }
        public DateTime? StartedAt { get; init; }
        public string? StartedByName { get; init; }
        public DateTime? CompletedAt { get; init; }
        public string? CompletedByName { get; init; }
        public string? HandoverNote { get; init; }
        public DateTime CreatedAt { get; init; }

        public DateOnly Date => OccurrenceDate ?? DateOnly.FromDateTime(Clock.ToLocal(StartedAt ?? CreatedAt));

        public DateTime SortAt => OpensAt ?? StartedAt ?? DueAt ?? CreatedAt;
    }

    private IQueryable<RunRow> Runs(IQueryable<ChecklistRunEntity> runs) =>
        from r in runs
        join c in db.Checklists on r.ChecklistId equals c.Id
        select new RunRow
        {
            Id = r.Id, ChecklistId = r.ChecklistId, Checklist = c.Name, RevisionId = r.RevisionId, AssignmentId = r.AssignmentId,
            OccurrenceDate = r.OccurrenceDate, OccurrenceKey = r.OccurrenceKey, OpensAt = r.OpensAt, DueAt = r.DueAt, WindowEndsAt = r.WindowEndsAt,
            State = r.State, Late = r.Late, AssigneeUserId = r.AssigneeUserId, AssigneeName = r.AssigneeName, AssigneeAs = r.AssigneeAs,
            StartedAt = r.StartedAt, StartedByName = r.StartedByName, CompletedAt = r.CompletedAt, CompletedByName = r.CompletedByName,
            HandoverNote = r.HandoverNote, CreatedAt = r.CreatedAt,
        };

    /// <summary>The runs of a range of local days: by their occurrence's date, or the day a run when needed started.</summary>
    private static IQueryable<ChecklistRunEntity> Within(IQueryable<ChecklistRunEntity> runs, DateOnly? from, DateOnly? to)
    {
        if (from is { } f)
        {
            var start = Clock.ToUtc(f.ToDateTime(TimeOnly.MinValue));
            runs = runs.Where(r => (r.OccurrenceDate != null && r.OccurrenceDate >= f) || (r.OccurrenceDate == null && (r.StartedAt ?? r.CreatedAt) >= start));
        }
        if (to is { } t)
        {
            var end = Clock.ToUtc(t.AddDays(1).ToDateTime(TimeOnly.MinValue));
            runs = runs.Where(r => (r.OccurrenceDate != null && r.OccurrenceDate <= t) || (r.OccurrenceDate == null && (r.StartedAt ?? r.CreatedAt) < end));
        }
        return runs;
    }

    private async Task<Dictionary<Guid, string>> AssignmentNamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        return list.Count == 0 ? [] : await db.ChecklistAssignments.AsNoTracking().Where(a => list.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
    }

    private async Task<Dictionary<Guid, int>> ProblemsAsync(IReadOnlyCollection<Guid> runs, CancellationToken ct) =>
        runs.Count == 0 ? [] : await db.ChecklistRunItems.AsNoTracking()
            .Where(i => runs.Contains(i.RunId) && i.Outcome == ChecklistItemOutcome.Problem)
            .GroupBy(i => i.RunId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    private static string? Person(ToolContext ctx, string? name) => string.IsNullOrEmpty(name) ? null : ctx.Privacy.Mask(name);

    /// <summary>A run in a list: what it is for, its state and tone, who and when; never its texts but the handover note's presence.</summary>
    private static object RunLine(ToolContext ctx, RunRow r, IReadOnlyDictionary<Guid, string> assignments, IReadOnlyDictionary<Guid, int> problems) => new
    {
        RunId = r.Id,
        Checklist = new { Id = r.ChecklistId, Name = ctx.Untrusted("checklist name", r.Checklist, 100) },
        Assignment = r.AssignmentId is { } a && assignments.TryGetValue(a, out var name) ? ctx.Untrusted("assignment name", name, 60) : null,
        Date = r.Date, r.OccurrenceKey, State = r.State.ToString(), Tone = ChecklistInsights.ToneOf(r.State, r.Late).ToString(), r.Late,
        r.OpensAt, r.DueAt, AssignedTo = Person(ctx, r.AssigneeName), AssignedAs = r.AssigneeAs, r.StartedAt, StartedBy = Person(ctx, r.StartedByName),
        r.CompletedAt, CompletedBy = Person(ctx, r.CompletedByName), Problems = problems.GetValueOrDefault(r.Id),
        HasHandoverNote = !string.IsNullOrWhiteSpace(r.HandoverNote), Url = ctx.Link(RunPath(r.Id)),
    };

    private async Task<Guid> ChecklistIdAsync(JsonElement args, CancellationToken ct)
    {
        if (ToolArgs.OptionalId(args, "id") is { } id)
        {
            return await db.Checklists.AnyAsync(c => c.Id == id, ct) ? id : throw ToolException.NotFound("checklist");
        }
        if (ToolArgs.OptionalText(args, "name", 100) is { Length: > 0 } name)
        {
            var normalized = ChecklistService.Normalize(name);
            return await db.Checklists.AsNoTracking().Where(c => c.NormalizedName == normalized).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(ct)
                ?? throw ToolException.NotFound("checklist");
        }
        throw ToolException.Invalid("The checklist's id or its name.");
    }

    // --- checklists_list ---------------------------------------------------------------------------------------------------------------

    public async Task<object> ListAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var paging = Paging.From(args);
        var query = db.Checklists.AsNoTracking().AsQueryable();
        if (ToolArgs.OptionalBool(args, "archived") != true)
        {
            query = query.Where(c => c.ArchivedAt == null);
        }
        if (ToolArgs.OptionalText(args, "query", 200) is { Length: > 0 } words && Services.Domain.Text.Pattern(words) is { } pattern)
        {
            query = query.Where(c => EF.Functions.ILike(c.Name, pattern, @"\") || (c.Summary != null && EF.Functions.ILike(c.Summary, pattern, @"\")));
        }
        var host = ToolArgs.OptionalId(args, "hostId");
        var location = ToolArgs.OptionalId(args, "locationId");
        int? pageNumber = ToolArgs.Has(args, "pageNumber") ? ToolArgs.IntOf(args, "pageNumber") : null;
        if (new object?[] { host, location, pageNumber }.Count(x => x is not null) > 1)
        {
            throw ToolException.Invalid("At most one of hostId, locationId and pageNumber.");
        }
        if (host is { } h)
        {
            query = query.Where(c => db.ChecklistLinks.Any(l => l.ChecklistId == c.Id && l.HostId == h));
        }
        else if (location is { } l)
        {
            query = query.Where(c => db.ChecklistLinks.Any(x => x.ChecklistId == c.Id && x.LocationId == l));
        }
        else if (pageNumber is { } number)
        {
            var page = await MachineAccess.Pages(db).Where(p => p.Number == number).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct)
                ?? throw ToolException.NotFound("page");
            // Linked, or an item's help page: the current revision names it (§4.4).
            var helped = await RevisionsNamingPageAsync(page, ct);
            query = query.Where(c => db.ChecklistLinks.Any(x => x.ChecklistId == c.Id && x.PageId == page) || helped.Contains(c.Id));
        }
        var rows = await paging.ReadAsync(query.OrderBy(c => c.Name).ThenBy(c => c.Id).Select(c => new
        {
            c.Id, c.Name, c.Summary, c.OwnerId, c.ArchivedAt, c.RevisionNumber, c.CurrentRevisionId, c.UpdatedAt,
        }), ct);
        var ids = rows.Items.Select(c => c.Id).ToList();
        var revisionIds = rows.Items.Select(c => c.CurrentRevisionId).OfType<Guid>().ToList();
        var contents = await db.ChecklistRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => ChecklistContent.Read(r.Content), ct);
        var assignments = (await db.ChecklistAssignments.AsNoTracking().Where(a => ids.Contains(a.ChecklistId))
            .Select(a => new { a.Id, a.ChecklistId, a.Name, a.Enabled, a.Assignee }).ToListAsync(ct)).ToLookup(a => a.ChecklistId);
        var links = await db.ChecklistLinks.AsNoTracking().Where(x => ids.Contains(x.ChecklistId)).GroupBy(x => x.ChecklistId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var last = (await db.ChecklistRuns.AsNoTracking()
                .Where(r => ids.Contains(r.ChecklistId) && r.CompletedAt != null)
                .GroupBy(r => r.ChecklistId).Select(g => g.OrderByDescending(r => r.CompletedAt).First()).ToListAsync(ct))
            .ToDictionary(r => r.ChecklistId);
        var owners = await NamesAsync(rows.Items.Select(c => c.OwnerId), ct);
        ctx.Summary = $"{rows.Items.Count} of {rows.Total} checklists";
        return new
        {
            Items = rows.Items.Select(c =>
            {
                var content = c.CurrentRevisionId is { } r && contents.TryGetValue(r, out var doc) ? doc : ChecklistContent.Empty;
                return new
                {
                    c.Id, Name = ctx.Untrusted("checklist name", c.Name, 100), Summary = ctx.UntrustedOrNull("checklist summary", c.Summary, 300),
                    Archived = c.ArchivedAt is not null, Revision = c.RevisionNumber, Sections = content.Sections.Count, Items = content.Items.Count,
                    Owner = c.OwnerId is { } o ? Person(ctx, owners.GetValueOrDefault(o)) : null,
                    Assignments = assignments[c.Id].OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(a => new { a.Id, Name = ctx.Untrusted("assignment name", a.Name, 60), a.Enabled, AssignedTo = AssigneeText(a.Assignee) }),
                    Links = links.GetValueOrDefault(c.Id),
                    LastRun = last.TryGetValue(c.Id, out var run) ? new
                    {
                        RunId = run.Id, State = run.State.ToString(), Tone = ChecklistInsights.ToneOf(run.State, run.Late).ToString(), run.CompletedAt,
                        CompletedBy = Person(ctx, run.CompletedByName), Url = ctx.Link(RunPath(run.Id)),
                    } : null,
                    c.UpdatedAt, Url = ctx.Link(ChecklistPath(c.Id)),
                };
            }),
            rows.NextCursor, rows.Total,
        };
    }

    /// <summary>The checklists whose current revision names the page as an item's help page.</summary>
    private async Task<List<Guid>> RevisionsNamingPageAsync(Guid page, CancellationToken ct)
    {
        var text = page.ToString();
        var current = await (from c in db.Checklists.AsNoTracking()
                             join r in db.ChecklistRevisions.AsNoTracking() on c.CurrentRevisionId equals r.Id
                             select new { c.Id, r.Content }).ToListAsync(ct);
        return current.Where(c => c.Content.Contains(text, StringComparison.OrdinalIgnoreCase)
            && ChecklistContent.Read(c.Content).Items.Any(i => i.HelpPageId == page)).Select(c => c.Id).ToList();
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.OfType<Guid>().Distinct().ToList();
        return list.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    internal static string AssigneeText(ChecklistAssignee assignee) => assignee switch
    {
        ChecklistAssignee.DayResponsible => "the day's responsible",
        ChecklistAssignee.Responsibility => "a responsibility's responsible",
        ChecklistAssignee.Person => "a person",
        ChecklistAssignee.Group => "a group's members who work that day",
        _ => "anyone with Checklists: Run",
    };

    // --- checklist_get -----------------------------------------------------------------------------------------------------------------

    public async Task<object> GetAsync(JsonElement args, ToolContext ctx, CancellationToken ct) => await DetailAsync(await ChecklistIdAsync(args, ct), ctx, ct);

    /// <summary>A checklist in full: its sections and items, links and assignments; over MCP also what changing it needs.</summary>
    public async Task<object> DetailAsync(Guid id, ToolContext ctx, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ToolException.NotFound("checklist");
        var content = c.CurrentRevisionId is { } r
            ? ChecklistContent.Read(await db.ChecklistRevisions.AsNoTracking().Where(x => x.Id == r).Select(x => x.Content).SingleOrDefaultAsync(ct))
            : ChecklistContent.Empty;
        ctx.Target("Checklist", c.Id, c.Name);
        ctx.Summary = $"checklist {c.Name}";
        // Help pages and linked pages: only those a machine may read (docs/locations-knowledge-plan.md §7.4).
        var links = await db.ChecklistLinks.AsNoTracking().Where(l => l.ChecklistId == id).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var pageIds = links.Where(l => l.PageId is not null).Select(l => l.PageId!.Value)
            .Concat(content.Items.Where(i => i.HelpPageId is not null).Select(i => i.HelpPageId!.Value)).Distinct().ToList();
        var pages = pageIds.Count == 0 ? []
            : await MachineAccess.Pages(db).Where(p => pageIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => new { p.Number, p.Title, Archived = p.ArchivedAt != null }, ct);
        var hostIds = links.Where(l => l.HostId is not null).Select(l => l.HostId!.Value).ToList();
        var hosts = hostIds.Count == 0 ? [] : await db.Hosts.AsNoTracking().Where(h => hostIds.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        var responsibilityIds = links.Where(l => l.ResponsibilityId is not null).Select(l => l.ResponsibilityId!.Value).ToList();
        var responsibilities = responsibilityIds.Count == 0 ? []
            : await db.Responsibilities.AsNoTracking().Where(x => responsibilityIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        var locations = await tree.GetAsync(ct);
        var hiddenPages = links.Count(l => l.PageId is { } p && !pages.ContainsKey(p));
        var assignments = await AssignmentsAsync(id, ctx, ct);
        var owner = c.OwnerId is { } o ? (await NamesAsync([o], ct)).GetValueOrDefault(o) : null;
        var mcp = ctx.Caller == ToolCaller.Mcp;
        return new
        {
            c.Id, Name = ctx.Untrusted("checklist name", c.Name, 100), Summary = ctx.UntrustedOrNull("checklist summary", c.Summary, 300),
            Description = ctx.UntrustedOrNull("checklist description", MarkdownText.Read(c.Description).PlainText, 6000),
            Owner = Person(ctx, owner), Color = mcp ? c.Color : null, Archived = c.ArchivedAt is not null, Revision = c.RevisionNumber,
            Sections = content.Sections.Select(s => new
            {
                s.Key, Title = ctx.Untrusted("section title", s.Title, 200), Help = ctx.UntrustedOrNull("section help", s.Help, 2000),
                Items = content.Items.Where(i => i.SectionKey == s.Key).Select(i => new
                {
                    i.Key, Text = ctx.Untrusted("item text", i.Text, 200), i.Kind, i.Required, i.NotApplicableAllowed,
                    Unit = i.Kind == ChecklistItemKind.Value ? i.Unit : null, Min = i.Kind == ChecklistItemKind.Value ? i.Min : null,
                    Max = i.Kind == ChecklistItemKind.Value ? i.Max : null, i.Photo,
                    Help = ctx.UntrustedOrNull("item help", i.Help, 2000),
                    HelpPage = i.HelpPageId is { } hp && pages.TryGetValue(hp, out var page)
                        ? new { page.Number, Title = ctx.Untrusted("page title", page.Title, 200), Url = ctx.Link($"kb/{page.Number}") } : null,
                }),
            }),
            Links = new
            {
                Pages = links.Where(l => l.PageId is { } p && pages.ContainsKey(p)).Select(l => pages[l.PageId!.Value] is var p
                    ? new { l.Id, p.Number, Title = ctx.Untrusted("page title", p.Title, 200), p.Archived, Url = ctx.Link($"kb/{p.Number}") } : null),
                PagesNotShown = hiddenPages > 0 ? $"{hiddenPages} linked {(hiddenPages == 1 ? "page is" : "pages are")} not shown" : null,
                Hosts = links.Where(l => l.HostId is { } h && hosts.ContainsKey(h))
                    .Select(l => new { l.Id, HostId = l.HostId, Name = hosts[l.HostId!.Value], Url = ctx.Link($"hosts/{l.HostId}") }),
                Locations = links.Where(l => l.LocationId is { } x && locations.Contains(x))
                    .Select(l => new { l.Id, LocationId = l.LocationId, Path = locations.Path(l.LocationId!.Value), Url = ctx.Link($"locations/{l.LocationId}") }),
                Responsibilities = links.Where(l => l.ResponsibilityId is { } x && responsibilities.ContainsKey(x))
                    .Select(l => new
                    {
                        l.Id, ResponsibilityId = l.ResponsibilityId, Name = ctx.Untrusted("responsibility name", responsibilities[l.ResponsibilityId!.Value], 100),
                        Url = ctx.Link($"operations/responsibilities/{l.ResponsibilityId}"),
                    }),
            },
            Assignments = assignments,
            c.CreatedAt, CreatedBy = mcp ? c.CreatedByName : null, c.UpdatedAt, UpdatedBy = mcp ? c.UpdatedByName : null, Url = ctx.Link(ChecklistPath(c.Id)),
            // Over MCP, what changing it needs (docs/mcp-extensions-plan.md §8.2): Cookie only reads.
            Editing = mcp ? new
            {
                BaseRevision = c.RevisionNumber, DescriptionMarkdown = ctx.UntrustedOrNull("checklist description", c.Description, 20_000),
                Note = "checklist_update with sections replaces them all: keep each item's key to keep its history; an item without a key is new.",
            } : null,
        };
    }

    /// <summary>A checklist's assignments: who and the schedule as stored, the deadlines, the sensor; the next waiting and the last finished run.</summary>
    private async Task<IReadOnlyList<object>> AssignmentsAsync(Guid checklist, ToolContext ctx, CancellationToken ct)
    {
        var assignments = await db.ChecklistAssignments.AsNoTracking().Where(a => a.ChecklistId == checklist).OrderBy(a => a.CreatedAt).ThenBy(a => a.Name)
            .ToListAsync(ct);
        if (assignments.Count == 0)
        {
            return [];
        }
        var ids = assignments.Select(a => a.Id).ToList();
        var people = await NamesAsync(assignments.SelectMany(a => new[] { a.Assignee == ChecklistAssignee.Person ? a.AssigneeId : null, a.StandInUserId }), ct);
        var groupIds = assignments.SelectMany(a => new[] { a.Assignee == ChecklistAssignee.Group ? a.AssigneeId : null, a.StandInGroupId }).OfType<Guid>().Distinct().ToList();
        var groups = groupIds.Count == 0 ? [] : await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var responsibilityIds = assignments.Where(a => a.Assignee == ChecklistAssignee.Responsibility && a.AssigneeId is not null).Select(a => a.AssigneeId!.Value).ToList();
        var responsibilities = responsibilityIds.Count == 0 ? []
            : await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var now = Clock.UtcNow;
        var next = (await db.ChecklistRuns.AsNoTracking().Where(r => r.AssignmentId != null && ids.Contains(r.AssignmentId.Value) && r.State == ChecklistRunState.Waiting)
            .GroupBy(r => r.AssignmentId).Select(g => g.OrderBy(r => r.OpensAt).First()).ToListAsync(ct)).ToDictionary(r => r.AssignmentId!.Value);
        var last = (await db.ChecklistRuns.AsNoTracking().Where(r => r.AssignmentId != null && ids.Contains(r.AssignmentId.Value) && r.CompletedAt != null)
            .GroupBy(r => r.AssignmentId).Select(g => g.OrderByDescending(r => r.CompletedAt).First()).ToListAsync(ct)).ToDictionary(r => r.AssignmentId!.Value);
        var hosts = assignments.Where(a => a.SensorHostId is not null).Select(a => a.SensorHostId!.Value).Distinct().ToList();
        var hostNames = hosts.Count == 0 ? [] : await db.Hosts.AsNoTracking().Where(h => hosts.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        string? Who(ChecklistAssignmentEntity a) => a.Assignee switch
        {
            ChecklistAssignee.Person when a.AssigneeId is { } p => Person(ctx, people.GetValueOrDefault(p)),
            ChecklistAssignee.Group when a.AssigneeId is { } g => groups.GetValueOrDefault(g),
            ChecklistAssignee.Responsibility when a.AssigneeId is { } r => responsibilities.TryGetValue(r, out var name) ? ctx.Untrusted("responsibility name", name, 100) : null,
            _ => null,
        };
        return [.. assignments.Select(a => (object)new
        {
            a.Id, Name = ctx.Untrusted("assignment name", a.Name, 60), a.Enabled, AssignedTo = a.Assignee.ToString(), AssignedToText = AssigneeText(a.Assignee),
            a.AssigneeId, AssigneeName = Who(a),
            StandIn = a.StandInUserId is { } su ? Person(ctx, people.GetValueOrDefault(su)) : a.StandInGroupId is { } sg ? groups.GetValueOrDefault(sg) : null,
            // The schedule as the assignment stores it: kind, offset minutes, time, weekdays, day of the month.
            Schedule = ToolSafety.Scanned(ScheduleNode(a.Schedule)),
            a.DueAfterMinutes, DueAtEndOfDay = a.DueAfterMinutes is null, a.RemindBeforeMinutes, a.EscalateAfterMinutes, a.AlsoOnClosedDays, a.ContinuesFromId,
            Sensor = new
            {
                Level = a.AlertLevel.ToString(), a.SensorId, HostId = a.SensorHostId,
                Host = a.SensorHostId is { } h ? hostNames.GetValueOrDefault(h) : "PNMT (the system sensors' host)",
            },
            NextRun = next.TryGetValue(a.Id, out var n) ? new { RunId = n.Id, n.OccurrenceDate, n.OpensAt, n.DueAt, Url = ctx.Link(RunPath(n.Id)) } : null,
            LastRun = last.TryGetValue(a.Id, out var l) ? new
            {
                RunId = l.Id, l.OccurrenceDate, State = l.State.ToString(), Tone = ChecklistInsights.ToneOf(l.State, l.Late).ToString(), l.CompletedAt,
                CompletedBy = Person(ctx, l.CompletedByName), Url = ctx.Link(RunPath(l.Id)),
            } : null,
        })];
    }

    private static JsonElement? ScheduleNode(string json)
    {
        try
        {
            return JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json).RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // --- checklists_today ----------------------------------------------------------------------------------------------------------

    public async Task<object> TodayAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var paging = Paging.From(args, 50);
        var today = Clock.Today;
        var runs = db.ChecklistRuns.AsNoTracking().Where(r => r.OccurrenceDate == today);
        if (ToolArgs.OptionalId(args, "checklistId") is { } checklist)
        {
            runs = runs.Where(r => r.ChecklistId == checklist);
        }
        if (ToolArgs.OptionalId(args, "assignmentId") is { } assignment)
        {
            runs = runs.Where(r => r.AssignmentId == assignment);
        }
        var page = await paging.ReadAsync(Runs(runs).OrderBy(r => r.OpensAt ?? r.DueAt ?? r.CreatedAt).ThenBy(r => r.Checklist).ThenBy(r => r.Id), ct);
        var assignments = await AssignmentNamesAsync(page.Items.Select(r => r.AssignmentId), ct);
        var problems = await ProblemsAsync([.. page.Items.Select(r => r.Id)], ct);
        var snapshot = await plan.DayAsync(today, ct);
        var duty = snapshot.ResponsibleOn(today);
        var dutyNames = await NamesAsync(duty.UserIds.Cast<Guid?>(), ct);
        ctx.Summary = $"{page.Items.Count} of {page.Total} of today's runs";
        return new
        {
            Day = today, Closed = snapshot.Closed(today),
            Responsible = new { People = duty.UserIds.Select(u => Person(ctx, dutyNames.GetValueOrDefault(u)) ?? "?"), duty.As },
            Items = page.Items.Select(r => RunLine(ctx, r, assignments, problems)),
            page.NextCursor, page.Total,
        };
    }

    // --- checklist_runs_list -----------------------------------------------------------------------------------------------------------

    public async Task<object> RunsListAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var paging = Paging.From(args);
        var from = DateOf(args, "from");
        var to = DateOf(args, "to");
        if (from is { } f && to is { } t && f > t)
        {
            throw ToolException.Invalid("from is after to.");
        }
        var runs = Within(db.ChecklistRuns.AsNoTracking(), from, to);
        if (ToolArgs.OptionalId(args, "checklistId") is { } checklist)
        {
            runs = runs.Where(r => r.ChecklistId == checklist);
        }
        if (ToolArgs.OptionalId(args, "assignmentId") is { } assignment)
        {
            runs = runs.Where(r => r.AssignmentId == assignment);
        }
        if (ToolArgs.OptionalId(args, "personId") is { } person)
        {
            // Theirs, or started, ticked or completed by them.
            runs = runs.Where(r => r.AssigneeUserId == person || r.StartedBy == person || r.CompletedBy == person
                || db.ChecklistRunItems.Any(i => i.RunId == r.Id && i.ByUserId == person));
        }
        if (ToolArgs.OptionalEnums<ChecklistRunState>(args, "states") is { Count: > 0 } states)
        {
            runs = runs.Where(r => states.Contains(r.State));
        }
        if (ToolArgs.OptionalBool(args, "problems") == true)
        {
            runs = runs.Where(r => db.ChecklistRunItems.Any(i => i.RunId == r.Id && i.Outcome == ChecklistItemOutcome.Problem));
        }
        var page = await paging.ReadAsync(Runs(runs).OrderByDescending(r => r.OpensAt ?? r.StartedAt ?? r.CreatedAt).ThenBy(r => r.Id), ct);
        var assignments = await AssignmentNamesAsync(page.Items.Select(r => r.AssignmentId), ct);
        var problems = await ProblemsAsync([.. page.Items.Select(r => r.Id)], ct);
        ctx.Summary = $"{page.Items.Count} of {page.Total} checklist runs";
        return new { Items = page.Items.Select(r => RunLine(ctx, r, assignments, problems)), page.NextCursor, page.Total };
    }

    private static DateOnly? DateOf(JsonElement args, string name) =>
        ToolArgs.OptionalText(args, name, 32) is { Length: > 0 } text
            ? DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
                ? day : throw ToolException.Invalid($"{name} is a date, as 2026-12-01.")
            : null;

    // --- checklist_run_get -------------------------------------------------------------------------------------------------------------

    public async Task<object> RunAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var id = ToolArgs.IdOf(args, "runId");
        var run = await db.ChecklistRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw ToolException.NotFound("run");
        var checklist = await db.Checklists.AsNoTracking().Where(c => c.Id == run.ChecklistId).Select(c => new { c.Id, c.Name }).SingleAsync(ct);
        var content = ChecklistContent.Read(await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == run.RevisionId).Select(r => r.Content).SingleOrDefaultAsync(ct));
        var revision = await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == run.RevisionId).Select(r => r.Number).SingleOrDefaultAsync(ct);
        var answers = await db.ChecklistRunItems.AsNoTracking().Where(i => i.RunId == id).ToDictionaryAsync(i => i.ItemKey, ct);
        var assignment = run.AssignmentId is { } a ? await db.ChecklistAssignments.AsNoTracking().Where(x => x.Id == a).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var host = run.HostId is { } h ? await db.Hosts.AsNoTracking().Where(x => x.Id == h).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var locations = await tree.GetAsync(ct);
        ctx.Target("ChecklistRun", run.Id, checklist.Name);
        ctx.Summary = $"a run of {checklist.Name}";
        object Answer(ChecklistItem item)
        {
            answers.TryGetValue(item.Key, out var x);
            var isValue = item.Kind == ChecklistItemKind.Value;
            var number = isValue ? ChecklistRuns.Number(x?.Value) : null;
            return new
            {
                item.Key, Text = ctx.Untrusted("item text", item.Text, 200), item.Kind, item.Required,
                Outcome = x?.Outcome?.ToString() ?? "none",
                // A Text item's answer is what a person wrote; a Value item's number as entered.
                Value = x?.Value is not { Length: > 0 } value ? null : isValue && number is not null ? value : ctx.Untrusted("answer", value, 500),
                Unit = isValue ? item.Unit : null, OutOfRange = ChecklistRuns.OutOfRange(item, x?.Value),
                Range = isValue && (item.Min is not null || item.Max is not null) ? new { item.Min, item.Max } : null,
                Comment = ctx.UntrustedOrNull("comment", x?.Comment, 200), By = Person(ctx, x?.ByName), At = x?.At,
            };
        }
        var filled = content.Items.Count(i => answers.TryGetValue(i.Key, out var x) && x.Outcome is not null);
        var openRequired = content.Items.Count(i => i.Required && (!answers.TryGetValue(i.Key, out var x) || x.Outcome is null));
        return new
        {
            RunId = run.Id, Checklist = new { checklist.Id, Name = ctx.Untrusted("checklist name", checklist.Name, 100), Url = ctx.Link(ChecklistPath(checklist.Id)) },
            Assignment = assignment is null ? null : ctx.Untrusted("assignment name", assignment, 60), Revision = revision,
            run.OccurrenceDate, run.OccurrenceKey, State = run.State.ToString(), Tone = ChecklistInsights.ToneOf(run.State, run.Late).ToString(), run.Late,
            run.OpensAt, run.DueAt, run.WindowEndsAt, AssignedTo = Person(ctx, run.AssigneeName), AssignedAs = run.AssigneeAs,
            run.StartedAt, StartedBy = Person(ctx, run.StartedByName), run.CompletedAt, CompletedBy = Person(ctx, run.CompletedByName),
            Progress = new { Filled = filled, Items = content.Items.Count, RequiredOpen = openRequired },
            Problems = content.Items.Count(i => answers.TryGetValue(i.Key, out var x) && x.Outcome == ChecklistItemOutcome.Problem),
            HandoverNote = ctx.UntrustedOrNull("handover note", run.HandoverNote, 2000), Note = ctx.UntrustedOrNull("run note", run.Note, 2000),
            Reason = ctx.UntrustedOrNull("reason", run.Reason, 500),
            Reopened = run.ReopenedAt is { } reopened ? new { At = reopened, By = Person(ctx, run.ReopenedByName), Reason = ctx.UntrustedOrNull("reopen reason", run.ReopenReason, 500) } : null,
            StartedFrom = host is not null ? new { Kind = "host", Name = host } as object
                : run.LocationId is { } l && locations.Contains(l) ? new { Kind = "location", Name = locations.Path(l) } : null,
            Sections = content.Sections.Select(s => new
            {
                s.Key, Title = ctx.Untrusted("section title", s.Title, 200),
                Items = content.Items.Where(i => i.SectionKey == s.Key).Select(Answer),
            }),
            Url = ctx.Link(RunPath(run.Id)),
        };
    }

    // --- checklist_log -----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The shift log (§8.3) for dates, the newest day first: per day the day's responsible from the plan, its runs in time order with who,
    /// the times, the state and the problems, and the handover notes in full.
    /// </summary>
    public async Task<object> LogAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var today = Clock.Today;
        var to = DateOf(args, "to") ?? today;
        var from = DateOf(args, "from") ?? to;
        if (from > to)
        {
            throw ToolException.Invalid("from is after to.");
        }
        if (to.DayNumber - from.DayNumber >= MaxLogDays)
        {
            throw ToolException.Invalid($"At most {MaxLogDays} days at once.");
        }
        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(i => to.AddDays(-i)).ToList();
        var paging = Paging.From(args, 7);
        var slice = paging.Slice(days);
        if (slice.Items.Count == 0)
        {
            return new { Items = Array.Empty<object>(), slice.NextCursor, slice.Total };
        }
        var (first, last) = (slice.Items[^1], slice.Items[0]);
        var runs = Within(db.ChecklistRuns.AsNoTracking(), first, last);
        if (ToolArgs.OptionalId(args, "checklistId") is { } checklist)
        {
            runs = runs.Where(r => r.ChecklistId == checklist);
        }
        if (ToolArgs.OptionalId(args, "personId") is { } person)
        {
            runs = runs.Where(r => r.AssigneeUserId == person || r.StartedBy == person || r.CompletedBy == person
                || db.ChecklistRunItems.Any(i => i.RunId == r.Id && i.ByUserId == person));
        }
        var rows = await Runs(runs).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var assignments = await AssignmentNamesAsync(rows.Select(r => r.AssignmentId), ct);
        // The problems with their items' texts as the run's revision asked them.
        var problemItems = ids.Count == 0 ? []
            : await db.ChecklistRunItems.AsNoTracking().Where(i => ids.Contains(i.RunId) && i.Outcome == ChecklistItemOutcome.Problem)
                .Select(i => new { i.RunId, i.ItemKey, i.Value, i.Comment, i.ByName }).ToListAsync(ct);
        var revisionIds = rows.Where(r => problemItems.Any(p => p.RunId == r.Id)).Select(r => r.RevisionId).Distinct().ToList();
        var contents = revisionIds.Count == 0 ? []
            : await db.ChecklistRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => ChecklistContent.Read(r.Content), ct);
        var problemsByRun = problemItems.ToLookup(p => p.RunId);
        var snapshot = await plan.ReadAsync(first, last, ct);
        var dutyIds = slice.Items.SelectMany(d => snapshot.ResponsibleOn(d).UserIds).Cast<Guid?>();
        var names = await NamesAsync(dutyIds, ct);
        ctx.Summary = $"the shift log of {slice.Items.Count} of {slice.Total} days";
        return new
        {
            Items = slice.Items.Select(day =>
            {
                var duty = snapshot.ResponsibleOn(day);
                var ofDay = rows.Where(r => r.Date == day).OrderBy(r => r.SortAt).ThenBy(r => r.Checklist).ToList();
                return new
                {
                    Day = day, Closed = snapshot.Closed(day),
                    Responsible = new { People = duty.UserIds.Select(u => Person(ctx, names.GetValueOrDefault(u)) ?? "?"), duty.As },
                    Runs = ofDay.Select(r => new
                    {
                        RunId = r.Id, Checklist = ctx.Untrusted("checklist name", r.Checklist, 100),
                        Assignment = r.AssignmentId is { } a && assignments.TryGetValue(a, out var name) ? ctx.Untrusted("assignment name", name, 60) : null,
                        State = r.State.ToString(), Tone = ChecklistInsights.ToneOf(r.State, r.Late).ToString(), r.Late, r.OpensAt, r.DueAt,
                        AssignedTo = Person(ctx, r.AssigneeName), r.StartedAt, StartedBy = Person(ctx, r.StartedByName), r.CompletedAt,
                        CompletedBy = Person(ctx, r.CompletedByName),
                        Problems = problemsByRun[r.Id].Select(p => new
                        {
                            Item = contents.TryGetValue(r.RevisionId, out var doc) && doc.Item(p.ItemKey) is { } item ? ctx.Untrusted("item text", item.Text, 200) : p.ItemKey,
                            Value = ctx.UntrustedOrNull("answer", p.Value, 500), Comment = ctx.UntrustedOrNull("comment", p.Comment, 200), By = Person(ctx, p.ByName),
                        }),
                        Url = ctx.Link(RunPath(r.Id)),
                    }),
                    HandoverNotes = ofDay.Where(r => !string.IsNullOrWhiteSpace(r.HandoverNote)).Select(r => new
                    {
                        RunId = r.Id, Checklist = ctx.Untrusted("checklist name", r.Checklist, 100),
                        Assignment = r.AssignmentId is { } a && assignments.TryGetValue(a, out var name) ? ctx.Untrusted("assignment name", name, 60) : null,
                        By = Person(ctx, r.CompletedByName), At = r.CompletedAt, Note = ctx.Untrusted("handover note", r.HandoverNote, 2000),
                    }),
                };
            }),
            slice.NextCursor, slice.Total,
            Url = ctx.Link($"operations/checklists/log?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"),
        };
    }
}
