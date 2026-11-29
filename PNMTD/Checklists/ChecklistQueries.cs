using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Files;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Locations;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Checklists;

/// <summary>
/// What checklists and their runs say (docs/checklists-plan.md §4, §5, §8): the list, one checklist with its revisions and links, the
/// panels of linked objects, the runs and one run. The pages, the panels and the tools for MCP and Cookie read through here; nothing
/// here depends on HTTP but the reader's rights for a run.
/// </summary>
public sealed partial class ChecklistQueries(PnmtdDbContext db, LocationTree tree)
{
    /// <summary>The checklists by name (§8.1); <paramref name="q"/> searches names, summaries, descriptions and the items' texts.</summary>
    public async Task<IReadOnlyList<ChecklistListItem>> ListAsync(string? q, bool? archived, CancellationToken ct)
    {
        var query = db.Checklists.AsNoTracking();
        if (archived is { } a)
        {
            query = a ? query.Where(c => c.ArchivedAt != null) : query.Where(c => c.ArchivedAt == null);
        }
        var rows = await query.OrderBy(c => c.NormalizedName)
            .Select(c => new
            {
                Checklist = c,
                Content = db.ChecklistRevisions.Where(r => r.Id == c.CurrentRevisionId).Select(r => r.Content).FirstOrDefault(),
                Assignments = db.ChecklistAssignments.Count(x => x.ChecklistId == c.Id),
                Links = db.ChecklistLinks.Count(l => l.ChecklistId == c.Id),
                Runs = db.ChecklistRuns.Count(r => r.ChecklistId == c.Id && r.State != ChecklistRunState.Waiting),
            })
            .ToListAsync(ct);
        var people = await PeopleAsync(rows.Select(r => r.Checklist.OwnerId), ct);
        var last = await LastRunsAsync(rows.Select(r => r.Checklist.Id).ToList(), ct);
        return rows.Select(r => (Row: r, Content: ChecklistContent.Read(r.Content)))
            .Where(x => string.IsNullOrWhiteSpace(q) || Text.Contains(x.Row.Checklist.Name, q) || Text.Contains(x.Row.Checklist.Summary, q)
                || Text.Contains(x.Row.Checklist.PlainText, q) || x.Content.Items.Any(i => Text.Contains(i.Text, q)))
            .Select(x =>
            {
                var c = x.Row.Checklist;
                return new ChecklistListItem(c.Id, c.Name, c.Summary, c.Color, Person(people, c.OwnerId), c.ArchivedAt, c.RevisionNumber,
                    x.Content.Sections.Count, x.Content.Items.Count, x.Row.Assignments, x.Row.Links, x.Row.Runs, last.GetValueOrDefault(c.Id), c.UpdatedAt,
                    c.UpdatedByName);
            })
            .ToList();
    }

    public async Task<ChecklistDetail> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        var content = await CurrentContentAsync(c, ct);
        var people = await PeopleAsync([c.OwnerId], ct);
        var runs = await db.ChecklistRuns.AsNoTracking().Where(r => r.ChecklistId == id && r.State != ChecklistRunState.Waiting)
            .GroupBy(r => 1)
            .Select(g => new
            {
                All = g.Count(),
                Open = g.Count(r => r.State == ChecklistRunState.Open || r.State == ChecklistRunState.InProgress || r.State == ChecklistRunState.Missed),
            })
            .FirstOrDefaultAsync(ct);
        var last = await LastRunsAsync([id], ct);
        return new ChecklistDetail(c.Id, c.Name, c.Summary, c.Description, Person(people, c.OwnerId), c.Color, c.ArchivedAt, c.RevisionNumber,
            await SectionsAsync(content, ct), await LinksAsync(id, ct), runs?.All ?? 0, runs?.Open ?? 0, last.GetValueOrDefault(id), c.CreatedAt,
            c.CreatedByName, c.UpdatedAt, c.UpdatedByName);
    }

    /// <summary>The revision new runs use (§4.2); an empty one for a checklist without.</summary>
    public async Task<ChecklistContent> CurrentContentAsync(ChecklistEntity c, CancellationToken ct) =>
        c.CurrentRevisionId is not { } revision ? ChecklistContent.Empty
            : ChecklistContent.Read(await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == revision).Select(r => r.Content).SingleOrDefaultAsync(ct));

    /// <summary>The revisions, newest first, each with what it changed from the one before (§4.2) and how many runs use it.</summary>
    public async Task<Paged<ChecklistRevisionItem>> RevisionsAsync(Guid id, PageQuery query, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        var (page, size) = Paging.Normalize(query);
        var all = db.ChecklistRevisions.AsNoTracking().Where(r => r.ChecklistId == id);
        var total = await all.CountAsync(ct);
        // The page's revisions and the one before the oldest of them, to compare it with.
        var rows = await all.OrderByDescending(r => r.Number).Skip((page - 1) * size).Take(size + 1)
            .Select(r => new { r.Id, r.Number, r.Content, r.CreatedAt, r.CreatedByName, Runs = db.ChecklistRuns.Count(x => x.RevisionId == r.Id) })
            .ToListAsync(ct);
        var contents = rows.Select(r => ChecklistContent.Read(r.Content)).ToList();
        var items = rows.Take(size).Select((r, i) => new ChecklistRevisionItem(r.Number, r.CreatedAt, r.CreatedByName, contents[i].Sections.Count,
                contents[i].Items.Count, r.Runs, r.Id == c.CurrentRevisionId,
                i + 1 < rows.Count ? ChecklistRevisionDiff.Compare(contents[i + 1], contents[i]) : []))
            .ToList();
        return new Paged<ChecklistRevisionItem>(items, page, size, total);
    }

    /// <summary>
    /// The checklists of one page, host, location or responsibility, for its panel (§4.4): those that link it and, for a page, those
    /// whose items name it as their help page. Archived ones are left out: they can't be started.
    /// </summary>
    public async Task<IReadOnlyList<ChecklistLinkedItem>> LinkedAsync(ChecklistLinkKind kind, Guid id, CancellationToken ct)
    {
        var links = db.ChecklistLinks.AsNoTracking();
        var linked = await (kind switch
            {
                ChecklistLinkKind.Page => links.Where(l => l.PageId == id),
                ChecklistLinkKind.Host => links.Where(l => l.HostId == id),
                ChecklistLinkKind.Location => links.Where(l => l.LocationId == id),
                _ => links.Where(l => l.ResponsibilityId == id),
            })
            .Select(l => l.ChecklistId).Distinct().ToListAsync(ct);
        var checklists = await db.Checklists.AsNoTracking().Where(c => c.ArchivedAt == null)
            .Select(c => new
            {
                c.Id, c.Name, c.NormalizedName, c.Summary, c.Color,
                Content = kind == ChecklistLinkKind.Page ? db.ChecklistRevisions.Where(r => r.Id == c.CurrentRevisionId).Select(r => r.Content).FirstOrDefault() : null,
            })
            .ToListAsync(ct);
        var shown = checklists
            .Select(c => (c, Linked: linked.Contains(c.Id), Help: c.Content is not null && ChecklistContent.Read(c.Content).Items.Any(i => i.HelpPageId == id)))
            .Where(x => x.Linked || x.Help)
            .OrderBy(x => x.c.NormalizedName, StringComparer.Ordinal)
            .ToList();
        var last = await LastRunsAsync(shown.Select(x => x.c.Id).ToList(), ct);
        return shown.Select(x => new ChecklistLinkedItem(x.c.Id, x.c.Name, x.c.Summary, x.c.Color, x.Linked, x.Help, last.GetValueOrDefault(x.c.Id))).ToList();
    }

    /// <summary>
    /// The assignments that go to a responsibility (§4.4, §6.1), for its page: those of its checklists assigned to its responsible, by
    /// checklist and name, each with its schedule in words; archived checklists' left out.
    /// </summary>
    public async Task<IReadOnlyList<ChecklistLinkedAssignment>> AssignedToAsync(Guid responsibility, CancellationToken ct)
    {
        var rows = await (from a in db.ChecklistAssignments.AsNoTracking()
                          join c in db.Checklists.AsNoTracking() on a.ChecklistId equals c.Id
                          where a.Assignee == ChecklistAssignee.Responsibility && a.AssigneeId == responsibility && c.ArchivedAt == null
                          orderby c.NormalizedName, a.Name
                          select new { a.Id, a.ChecklistId, c.Name, c.Color, Assignment = a.Name, a.Schedule, a.Enabled }).ToListAsync(ct);
        return rows.Select(r => new ChecklistLinkedAssignment(r.Id, r.ChecklistId, r.Name, r.Color, r.Assignment,
            ChecklistTimes.Text(ChecklistSchedule.Parse(r.Schedule)), r.Enabled)).ToList();
    }

    /// <summary>A checklist's links (§4.4) by kind and name; an object gone meanwhile shows as deleted.</summary>
    public async Task<IReadOnlyList<ChecklistLinkView>> LinksAsync(Guid id, CancellationToken ct)
    {
        var links = await db.ChecklistLinks.AsNoTracking().Where(l => l.ChecklistId == id).ToListAsync(ct);
        var refs = links.Where(l => l.ResponsibilityId is null).Select(l => KbRef(l)).Distinct().ToList();
        var names = (await KbLinkNames.ResolveAsync(db, tree, refs, ct)).ToDictionary(n => new KbLinkRef(n.Kind, n.Id));
        var responsibilityIds = links.Where(l => l.ResponsibilityId is not null).Select(l => l.ResponsibilityId!.Value).ToList();
        var responsibilities = await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => new { r.Name, r.Color }, ct);
        return links.Select(l =>
            {
                if (l.ResponsibilityId is { } r)
                {
                    var found = responsibilities.GetValueOrDefault(r);
                    return new ChecklistLinkView(l.Id, ChecklistLinkKind.Responsibility, r, found?.Name ?? "deleted responsibility", null, null, found?.Color,
                        found is not null, false);
                }
                var target = KbRef(l);
                var item = names.GetValueOrDefault(target);
                return new ChecklistLinkView(l.Id, KindOf(target.Kind), target.Id, item?.Name ?? $"deleted {target.Kind.ToString().ToLowerInvariant()}",
                    item?.Detail, item?.Number, null, item?.Exists ?? false, item?.Archived ?? false);
            })
            .OrderBy(l => l.Kind).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static KbLinkRef KbRef(ChecklistLinkEntity l) =>
        l.PageId is { } p ? new KbLinkRef(KbLinkKind.Page, p) : l.HostId is { } h ? new KbLinkRef(KbLinkKind.Host, h) : new KbLinkRef(KbLinkKind.Location, l.LocationId!.Value);

    private static ChecklistLinkKind KindOf(KbLinkKind kind) => kind switch
    {
        KbLinkKind.Page => ChecklistLinkKind.Page,
        KbLinkKind.Host => ChecklistLinkKind.Host,
        _ => ChecklistLinkKind.Location,
    };

    /// <summary>The sections with their items, the help pages named (§4.1).</summary>
    public async Task<IReadOnlyList<ChecklistSectionView>> SectionsAsync(ChecklistContent content, CancellationToken ct)
    {
        var pages = await PagesAsync(content.Items.Select(i => i.HelpPageId), ct);
        return content.Sections.Select(s => new ChecklistSectionView(s.Key, s.Title, s.Help,
                content.ItemsOf(s.Key).Select(i => new ChecklistItemView(i.Key, i.Text, i.Help, Page(pages, i.HelpPageId), i.Kind, i.Required,
                    i.NotApplicableAllowed, i.Unit, i.Min, i.Max, i.Photo)).ToList()))
            .ToList();
    }

    /// <summary>The help pages by id: number and title only, as a link shows them.</summary>
    internal async Task<IReadOnlyDictionary<Guid, ChecklistPageRef>> PagesAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<Guid, ChecklistPageRef>();
        }
        return await db.KbPages.AsNoTracking().Where(p => wanted.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new ChecklistPageRef(p.Id, p.Number, p.Title, true, p.ArchivedAt != null), ct);
    }

    internal static ChecklistPageRef? Page(IReadOnlyDictionary<Guid, ChecklistPageRef> pages, Guid? id) =>
        id is not { } page ? null : pages.GetValueOrDefault(page) ?? new ChecklistPageRef(page, null, "deleted page", false, false);

    /// <summary>Each checklist's latest run that isn't waiting: completed, or else started or made.</summary>
    internal async Task<IReadOnlyDictionary<Guid, ChecklistLastRun>> LastRunsAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, ChecklistLastRun>();
        }
        var runs = await db.ChecklistRuns.AsNoTracking()
            .Where(r => ids.Contains(r.ChecklistId) && r.State != ChecklistRunState.Waiting
                && r.CreatedAt == db.ChecklistRuns.Where(o => o.ChecklistId == r.ChecklistId && o.State != ChecklistRunState.Waiting).Max(o => o.CreatedAt))
            .Select(r => new { r.ChecklistId, r.Id, r.State, r.Late, r.CompletedAt, r.StartedAt, r.OpensAt, r.CreatedAt, r.CompletedByName, r.StartedByName, r.AssigneeName })
            .ToListAsync(ct);
        return runs.GroupBy(r => r.ChecklistId).ToDictionary(g => g.Key, g =>
        {
            var r = g.OrderByDescending(x => x.Id).First();
            return new ChecklistLastRun(r.Id, r.State, r.Late, r.CompletedAt ?? r.StartedAt ?? r.OpensAt ?? r.CreatedAt,
                r.CompletedByName ?? r.StartedByName ?? r.AssigneeName);
        });
    }

    /// <summary>The active users, for the owner and the runs' person filter: names only.</summary>
    public async Task<IReadOnlyList<ChecklistPerson>> PeopleAsync(CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.DisplayName)
            .Select(u => new ChecklistPerson(u.Id, u.DisplayName, u.IsActive)).ToListAsync(ct);

    /// <summary>The responsibilities a checklist can link (§4.4), by name.</summary>
    public async Task<IReadOnlyList<ChecklistResponsibilityOption>> ResponsibilitiesAsync(CancellationToken ct) =>
        await db.Responsibilities.AsNoTracking().OrderBy(r => r.NormalizedName)
            .Select(r => new ChecklistResponsibilityOption(r.Id, r.Name, r.Color)).ToListAsync(ct);

    internal async Task<IReadOnlyDictionary<Guid, ChecklistPerson>> PeopleAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<Guid, ChecklistPerson>();
        }
        return await db.Users.AsNoTracking().Where(u => wanted.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new ChecklistPerson(u.Id, u.DisplayName, u.IsActive), ct);
    }

    internal static ChecklistPerson? Person(IReadOnlyDictionary<Guid, ChecklistPerson> people, Guid? id) =>
        id is { } user ? people.GetValueOrDefault(user) : null;

    // --- runs (§5, §8.1) ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// One run in full (§5.2), for whoever may see it (<see cref="ChecklistAccess.RequireSeeAsync"/>): 404 for an unknown run, 403 for someone
    /// it isn't for. Its items as the run's revision has them, each with how it was filled in and, for a Value item, the value of the
    /// checklist's last completed run before.
    /// </summary>
    public async Task<ChecklistRunDetail> RunAsync(Guid runId, ClaimsPrincipal? user, CancellationToken ct)
    {
        var run = await db.ChecklistRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, ct) ?? throw ApiException.NotFound("Run");
        await ChecklistAccess.RequireSeeAsync(db, user, run, ct);
        return await RunDetailAsync(run, user, ct);
    }

    /// <summary>The run as its page shows it; the caller has checked that the reader may see it.</summary>
    public async Task<ChecklistRunDetail> RunDetailAsync(ChecklistRunEntity run, ClaimsPrincipal? user, CancellationToken ct)
    {
        var c = await db.Checklists.AsNoTracking().SingleAsync(x => x.Id == run.ChecklistId, ct);
        var revision = await db.ChecklistRevisions.AsNoTracking().Where(r => r.Id == run.RevisionId).Select(r => new { r.Number, r.Content }).SingleAsync(ct);
        var content = ChecklistContent.Read(revision.Content);
        var entries = (await db.ChecklistRunItems.AsNoTracking().Where(i => i.RunId == run.Id).ToListAsync(ct)).ToDictionary(i => i.ItemKey, StringComparer.Ordinal);
        var files = await (from u in db.FileUses.AsNoTracking()
                           where u.ChecklistRunId == run.Id
                           join f in db.Files.AsNoTracking() on u.FileId equals f.Id
                           orderby u.FirstUsedAt
                           select new { File = f, u.FirstUsedAt }).ToListAsync(ct);
        var fileItems = files.ToDictionary(f => f.File.Id, f => FileOf(run.Id, f.File));
        var photoKeys = entries.Values.Where(e => e.PhotoFileId is not null).GroupBy(e => e.PhotoFileId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ItemKey).Order(StringComparer.Ordinal).First());
        var pages = await PagesAsync(content.Items.Select(i => i.HelpPageId), ct);
        var lastValues = await LastValuesAsync(run, content, ct);
        var assignment = run.AssignmentId is { } a
            ? await db.ChecklistAssignments.AsNoTracking().Where(x => x.Id == a).Select(x => new ChecklistNamed(x.Id, x.Name)).SingleOrDefaultAsync(ct)
            : null;
        var host = run.HostId is { } h
            ? await db.Hosts.AsNoTracking().Where(x => x.Id == h).Select(x => new ChecklistNamed(x.Id, x.Name)).SingleOrDefaultAsync(ct)
            : null;
        ChecklistNamed? location = null;
        if (run.LocationId is { } l)
        {
            var snapshot = await tree.GetAsync(ct);
            location = snapshot.Contains(l) ? new ChecklistNamed(l, snapshot.Path(l)) : null;
        }

        ChecklistRunEntry? Entry(ChecklistItem item) => entries.GetValueOrDefault(item.Key) is not { } e ? null
            : new ChecklistRunEntry(e.Outcome, e.Value, e.Comment, ChecklistRuns.OutOfRange(item, e.Value), e.ByUserId, e.ByName, e.At,
                e.PhotoFileId is { } photo ? fileItems.GetValueOrDefault(photo) : null);
        var sections = content.Sections.Select(s => new ChecklistRunSectionView(s.Key, s.Title, s.Help,
                content.ItemsOf(s.Key).Select(i => new ChecklistRunItemView(i.Key, i.Text, i.Help, Page(pages, i.HelpPageId), i.Kind, i.Required,
                    i.NotApplicableAllowed, i.Unit, i.Min, i.Max, i.Photo, Entry(i), lastValues.GetValueOrDefault(i.Key))).ToList()))
            .ToList();
        var people = entries.Values.Where(e => e.Outcome is not null && e.ByName is not null).OrderBy(e => e.At).Select(e => e.ByName!)
            .Prepend(run.StartedByName).Append(run.CompletedByName).OfType<string>().Distinct().ToList();
        var may = await ChecklistAccess.MayAsync(db, user, run, ct);
        return new ChecklistRunDetail(run.Id, new ChecklistBrief(c.Id, c.Name, c.Color, c.ArchivedAt is not null), revision.Number, c.RevisionNumber,
            assignment, ChecklistRuns.DayOf(run), run.OccurrenceDate, run.OccurrenceKey, run.OpensAt, run.DueAt, run.WindowEndsAt, run.AssigneeUserId,
            run.AssigneeName, run.AssigneeAs, run.State, run.StartedAt, run.StartedByName, run.CompletedAt, run.CompletedByName, run.Late, run.HandoverNote,
            run.Note, host, location, run.Reason, run.ReopenedAt, run.ReopenedByName, run.ReopenReason, sections,
            files.Select(f => new ChecklistRunFile(fileItems[f.File.Id], photoKeys.GetValueOrDefault(f.File.Id), f.FirstUsedAt, f.File.CreatedByName)).ToList(),
            ChecklistRuns.Progress(content, entries), people, may, run.CreatedAt, run.UpdatedAt);
    }

    /// <summary>A run's file as its page links it: only through the run (§5.4).</summary>
    public static FileItem FileOf(Guid runId, FileEntity file)
    {
        var name = FileNames.NameOf(file);
        return new FileItem(file.Id, file.Kind, name, file.ContentType, file.Size, file.Width, file.Height,
            $"/api/v1/checklists/runs/{runId}/files/{file.Id}/{FileNames.Slug(name)}");
    }

    /// <summary>Each Value item's value in the checklist's latest completed runs before this one (§5.2), the most recent first.</summary>
    private async Task<IReadOnlyDictionary<string, ChecklistLastValue>> LastValuesAsync(ChecklistRunEntity run, ChecklistContent content, CancellationToken ct)
    {
        var keys = content.Items.Where(i => i.Kind == ChecklistItemKind.Value).Select(i => i.Key).ToList();
        if (keys.Count == 0)
        {
            return new Dictionary<string, ChecklistLastValue>();
        }
        var before = run.CompletedAt ?? Clock.UtcNow;
        var recent = db.ChecklistRuns.AsNoTracking()
            .Where(r => r.ChecklistId == run.ChecklistId && r.Id != run.Id && r.CompletedAt != null && r.CompletedAt <= before
                && (r.State == ChecklistRunState.Done || r.State == ChecklistRunState.DoneWithProblems))
            .OrderByDescending(r => r.CompletedAt).Take(20);
        var values = await (from r in recent
                            join i in db.ChecklistRunItems.AsNoTracking() on r.Id equals i.RunId
                            where keys.Contains(i.ItemKey) && i.Value != null
                            select new { i.ItemKey, i.Value, r.CompletedAt, r.Id }).ToListAsync(ct);
        return values.GroupBy(v => v.ItemKey)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.CompletedAt).Select(v => new ChecklistLastValue(v.Value!, v.CompletedAt!.Value, v.Id)).First());
    }
}
