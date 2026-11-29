using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Locations;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Checklists;

/// <summary>
/// Making and changing checklists (docs/checklists-plan.md §4): the editor's saves, each a revision (§4.2); duplicating, importing from
/// a page's task list, archiving and deleting (§4.3); the links (§4.4). Every change is in the audit log, with the revision's number.
/// MCP's write tools call the same methods.
/// </summary>
public sealed class ChecklistService(PnmtdDbContext db, ChecklistQueries queries, SearchService search, IOptionsMonitor<KnowledgeBaseOptions> options,
    IEnumerable<IChecklistRunObserver> observers, IHttpContextAccessor accessor)
{
    public async Task<ChecklistDetail> CreateAsync(ChecklistRequest request, CancellationToken ct)
    {
        var fields = await ValidateAsync(request, null, ct);
        var content = ChecklistRules.Build(request.Sections, new HashSet<string>());
        await CheckHelpPagesAsync(content, ChecklistContent.Empty, ct);
        if (!request.AcknowledgeCredentials)
        {
            CheckCredentials(fields.Description, content, null, ChecklistContent.Empty);
        }
        var c = Add(fields, content);
        AuditLog.Target(Target(c));
        AuditLog.Summary($"{c.Name} created: revision 1, {Count(content.Sections.Count, "section")}, {Count(content.Items.Count, "item")}");
        await db.SaveChangesAsync(ct);
        return await queries.GetAsync(c.Id, ct);
    }

    /// <summary>
    /// The editor's save (§4.3): the fields and the sections and items, at once. Anything changed makes a revision, which new runs use;
    /// open and finished runs keep theirs (§4.2). From an older revision 409 <c>edit_conflict</c>.
    /// </summary>
    public async Task<ChecklistDetail> UpdateAsync(Guid id, ChecklistRequest request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One save of a checklist at a time, so two saves from the same revision can't both pass the check.
        var bytes = id.ToByteArray();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [BitConverter.ToInt64(bytes, 0) ^ BitConverter.ToInt64(bytes, 8)], ct);
        var c = await db.Checklists.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        if (request.Revision is { } revision && revision != c.RevisionNumber)
        {
            throw ApiException.EditConflict(c.RevisionNumber, c.UpdatedByName, c.UpdatedAt, $"{c.UpdatedByName ?? "Someone"} saved {c.Name} in the meantime.");
        }
        var fields = await ValidateAsync(request, c, ct);
        var contents = (await db.ChecklistRevisions.AsNoTracking().Where(r => r.ChecklistId == id).Select(r => r.Content).ToListAsync(ct))
            .Select(ChecklistContent.Read).ToList();
        var current = await queries.CurrentContentAsync(c, ct);
        var content = ChecklistRules.Build(request.Sections, ChecklistRules.Keys(contents));
        await CheckHelpPagesAsync(content, current, ct);
        if (!request.AcknowledgeCredentials)
        {
            CheckCredentials(fields.Description, content, c.Description, current);
        }
        var parts = new List<string>();
        var before = c.Name;
        if (c.Name != fields.Name)
        {
            parts.Add($"renamed {fields.Name}");
        }
        if (c.Summary != fields.Summary)
        {
            parts.Add("summary changed");
        }
        if (c.OwnerId != fields.OwnerId)
        {
            var people = await queries.PeopleAsync([c.OwnerId, fields.OwnerId], ct);
            parts.Add($"owner {ChecklistQueries.Person(people, c.OwnerId)?.Name ?? "nobody"} → {ChecklistQueries.Person(people, fields.OwnerId)?.Name ?? "nobody"}");
        }
        if (c.Color != fields.Color)
        {
            parts.Add($"colour {c.Color ?? "none"} → {fields.Color ?? "none"}");
        }
        if (c.Description != fields.Description)
        {
            var (added, removed) = LineDiff.Count(LineDiff.Lines(c.Description), LineDiff.Lines(fields.Description));
            parts.Add($"description changed (+{added} −{removed} lines)");
        }
        var changes = ChecklistRevisionDiff.Compare(current, content);
        if (changes.Count > 0)
        {
            parts.Add(Changes(changes));
        }
        if (parts.Count == 0)
        {
            // The request's entry still says what it was about.
            AuditLog.Target(Target(c));
            AuditLog.Summary($"{c.Name}: unchanged");
            await transaction.CommitAsync(ct);
            return await queries.GetAsync(id, ct);
        }
        Apply(c, fields);
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        AddRevision(c, changes.Count > 0 ? content : current, now, by);
        Touch(c, now, by);
        AuditLog.Target(Target(c));
        AuditLog.Summary($"{before}: revision {c.RevisionNumber}: {string.Join("; ", parts)}");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return await queries.GetAsync(id, ct);
    }

    /// <summary>A copy with its items and links, without its runs and assignments (§4.3): "Morning check (copy)" by default.</summary>
    public async Task<ChecklistDetail> DuplicateAsync(Guid id, ChecklistDuplicateRequest request, CancellationToken ct)
    {
        var source = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        var content = await queries.CurrentContentAsync(source, ct);
        var name = Text.Trimmed(request.Name) is { } wanted ? await FreeNameAsync(wanted, false, ct) : await FreeNameAsync($"{source.Name} (copy)", true, ct);
        var c = Add(new Fields(name, source.Summary, source.Description, source.OwnerId, source.Color), content);
        var links = await db.ChecklistLinks.AsNoTracking().Where(l => l.ChecklistId == id).ToListAsync(ct);
        var by = LocationActor.Of(accessor);
        foreach (var l in links)
        {
            db.ChecklistLinks.Add(new ChecklistLinkEntity
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, PageId = l.PageId, HostId = l.HostId, LocationId = l.LocationId, ResponsibilityId = l.ResponsibilityId,
                CreatedAt = c.CreatedAt, CreatedBy = by.Id, CreatedByName = by.Name,
            });
        }
        AuditLog.Target(AuditTarget.Of(AuditTargets.Checklist, c.Id, c.Name, source.Id));
        AuditLog.Summary($"{c.Name} created as a copy of {source.Name}: {Count(content.Items.Count, "item")}, {Count(links.Count, "link")}");
        await db.SaveChangesAsync(ct);
        return await queries.GetAsync(c.Id, ct);
    }

    /// <summary>
    /// A checklist from a page's task lists (§4.3): its headings as sections, its task list items as Check items, the page linked. The
    /// page's title is the name by default (with a number when it is taken); a page without a task list 422 <c>no_task_list</c>.
    /// </summary>
    public async Task<ChecklistDetail> ImportAsync(ChecklistImportRequest request, CancellationToken ct)
    {
        new ApiValidator().Check(request.PageId is not null, "pageId", "Which page.").ThrowIfInvalid();
        var page = await db.KbPages.AsNoTracking().Where(p => p.Id == request.PageId).Select(p => new { p.Id, p.Number, p.Title, p.Content })
            .SingleOrDefaultAsync(ct) ?? throw ApiException.NotFound("Page");
        var sections = ChecklistImport.Read(page.Content);
        if (sections.Count == 0)
        {
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, ChecklistErrors.NoTaskList,
                $"KB-{page.Number} {page.Title} has no task list (- [ ] …) to make a checklist of.");
        }
        var content = ChecklistRules.Build(sections, new HashSet<string>());
        var name = Text.Trimmed(request.Name) is { } wanted ? await FreeNameAsync(wanted, false, ct) : await FreeNameAsync(page.Title, true, ct);
        var c = Add(new Fields(name, null, $"From [KB-{page.Number} {page.Title}](/pnmt-admin/kb/{page.Number}).", null, null), content);
        var by = LocationActor.Of(accessor);
        db.ChecklistLinks.Add(new ChecklistLinkEntity { Id = Guid.NewGuid(), ChecklistId = c.Id, PageId = page.Id, CreatedAt = c.CreatedAt, CreatedBy = by.Id, CreatedByName = by.Name });
        AuditLog.Target(AuditTarget.Of(AuditTargets.Checklist, c.Id, c.Name, page.Id));
        AuditLog.Summary($"{c.Name} imported from KB-{page.Number} {page.Title}: {Count(content.Sections.Count, "section")}, {Count(content.Items.Count, "item")}");
        await db.SaveChangesAsync(ct);
        return await queries.GetAsync(c.Id, ct);
    }

    /// <summary>Archived (§4.3): hidden from Start, its assignments stopped, its runs kept; or back again.</summary>
    public async Task<ChecklistDetail> ArchiveAsync(Guid id, bool archived, CancellationToken ct)
    {
        var c = await db.Checklists.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        if ((c.ArchivedAt is not null) != archived)
        {
            var by = LocationActor.Of(accessor);
            var now = Clock.UtcNow;
            c.ArchivedAt = archived ? now : null;
            Touch(c, now, by);
            AuditLog.Record(db, archived ? AuditEvents.ChecklistArchived : AuditEvents.ChecklistUnarchived, $"{c.Name} {(archived ? "archived" : "restored")}",
                AuditWho.From(accessor), Target(c));
            await db.SaveChangesAsync(ct);
        }
        else
        {
            AuditLog.Target(Target(c));
            AuditLog.Summary($"{c.Name}: {(archived ? "archived" : "not archived")} already");
        }
        return await queries.GetAsync(id, ct);
    }

    /// <summary>
    /// Deleted with its revisions, links and assignments, only while it has no runs (§10.3): 409 <c>has_runs</c>. Runs made ahead and
    /// still waiting go with it; the observers are told of each.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Checklists.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        var runs = await db.ChecklistRuns.CountAsync(r => r.ChecklistId == id && r.State != ChecklistRunState.Waiting, ct);
        if (runs > 0)
        {
            throw ApiException.Conflict(ChecklistErrors.HasRuns, $"{c.Name} has {Count(runs, "run")}: archive it instead, which keeps them.");
        }
        // The observers in the transaction of the save (IChecklistRunObserver).
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var waiting = await db.ChecklistRuns.Where(r => r.ChecklistId == id).ToListAsync(ct);
        foreach (var run in waiting)
        {
            db.ChecklistRuns.Remove(run);
            foreach (var observer in observers)
            {
                await observer.RunChangedAsync(db, run, ct);
            }
        }
        var revisions = await db.ChecklistRevisions.CountAsync(r => r.ChecklistId == id, ct);
        AuditLog.Target(Target(c));
        AuditLog.Summary($"{c.Name} deleted with {Count(revisions, "revision")}");
        db.Checklists.Remove(c);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Every link at once (§4.4): pages, hosts, locations and responsibilities, at most <see cref="ChecklistRules.MaxLinks"/>. What was
    /// added is ChecklistLinked and what was removed ChecklistUnlinked, each object a subject of the entry, so its own history shows it.
    /// </summary>
    public async Task<ChecklistDetail> SetLinksAsync(Guid id, ChecklistLinksRequest request, CancellationToken ct)
    {
        var c = await db.Checklists.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ApiException.NotFound("Checklist");
        var wanted = request.Links ?? [];
        new ApiValidator()
            .Check(wanted.All(l => l.Kind is not null && l.Id is not null), "links", "Each a kind and an id.")
            .Check(wanted.Count <= ChecklistRules.MaxLinks, "links", $"At most {ChecklistRules.MaxLinks} links.")
            .ThrowIfInvalid();
        var targets = wanted.Select(l => (Kind: l.Kind!.Value, Id: l.Id!.Value)).Distinct().ToList();
        var existing = await db.ChecklistLinks.Where(l => l.ChecklistId == id).ToListAsync(ct);
        var views = (await queries.LinksAsync(id, ct)).ToDictionary(v => v.Id);
        (ChecklistLinkKind, Guid) Of(ChecklistLinkEntity l) => l.ResponsibilityId is { } r ? (ChecklistLinkKind.Responsibility, r)
            : l.PageId is { } p ? (ChecklistLinkKind.Page, p) : l.HostId is { } h ? (ChecklistLinkKind.Host, h) : (ChecklistLinkKind.Location, l.LocationId!.Value);
        var removed = existing.Where(l => !targets.Contains(Of(l))).ToList();
        var adding = targets.Where(t => existing.All(l => Of(l) != t)).ToList();
        var names = await NamesAsync(adding, ct);
        var missing = adding.Where(t => !names.ContainsKey(t)).ToList();
        if (missing.Count > 0)
        {
            throw ApiException.Invalid("links", $"No such {missing[0].Kind.ToString().ToLowerInvariant()}.");
        }
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        foreach (var (kind, target) in adding)
        {
            db.ChecklistLinks.Add(new ChecklistLinkEntity
            {
                Id = Guid.NewGuid(), ChecklistId = id, PageId = kind == ChecklistLinkKind.Page ? target : null, HostId = kind == ChecklistLinkKind.Host ? target : null,
                LocationId = kind == ChecklistLinkKind.Location ? target : null, ResponsibilityId = kind == ChecklistLinkKind.Responsibility ? target : null,
                CreatedAt = now, CreatedBy = by.Id, CreatedByName = by.Name,
            });
        }
        db.ChecklistLinks.RemoveRange(removed);
        if (adding.Count > 0)
        {
            AuditLog.Record(db, AuditEvents.ChecklistLinked, $"{c.Name}: linked {Join(adding.Select(t => names[t]))}", AuditWho.From(accessor),
                AuditTarget.Of(AuditTargets.Checklist, c.Id, c.Name, [.. adding.Select(t => (Guid?)t.Id)]));
        }
        if (removed.Count > 0)
        {
            AuditLog.Record(db, AuditEvents.ChecklistUnlinked,
                $"{c.Name}: unlinked {Join(removed.Select(l => views.TryGetValue(l.Id, out var v) ? What(v.Kind, v.Name, v.Number) : "a deleted object"))}",
                AuditWho.From(accessor), AuditTarget.Of(AuditTargets.Checklist, c.Id, c.Name, [.. removed.Select(l => (Guid?)Of(l).Item2)]));
        }
        if (adding.Count == 0 && removed.Count == 0)
        {
            AuditLog.Target(Target(c));
            AuditLog.Summary($"{c.Name}: links unchanged");
        }
        else
        {
            Touch(c, now, by);
        }
        await db.SaveChangesAsync(ct);
        return await queries.GetAsync(id, ct);
    }

    /// <summary>Pages, hosts and locations by name, for the link picker and the help pages, without Monitoring: View (§4.4).</summary>
    public Task<SearchResult> TargetsAsync(string? q, CancellationToken ct) => search.ObjectsAsync(q, 8, ct);

    // --- Rules -------------------------------------------------------------------------------------------------------------

    private sealed record Fields(string Name, string? Summary, string Description, Guid? OwnerId, string? Color);

    private async Task<Fields> ValidateAsync(ChecklistRequest request, ChecklistEntity? current, CancellationToken ct)
    {
        var name = Text.Trimmed(request.Name) ?? "";
        var summary = Text.Trimmed(request.Summary);
        var color = Colours.Normalize(request.Color);
        // Stored exactly as written; PostgreSQL's text can't hold U+0000.
        var description = (request.Description ?? "").Replace("\0", "");
        var max = options.CurrentValue.MaxPageBytes;
        var v = new ApiValidator()
            .Check(name.Length is >= 1 and <= 100, "name", "1 to 100 characters.")
            .Check(!name.Contains('\n') && !name.Contains('\r'), "name", "One line.")
            .Check(summary is null || summary.Length <= 300, "summary", "At most 300 characters.")
            .Check(summary is null || (!summary.Contains('\n') && !summary.Contains('\r')), "summary", "One line.")
            .Check(color is null || Colours.IsHex(color), "color", Colours.Hint)
            .Check(Encoding.UTF8.GetByteCount(description) <= max, "description", $"At most {max / 1024} KB.");
        if (request.OwnerId is { } owner && owner != current?.OwnerId)
        {
            v.Check(await db.Users.AnyAsync(u => u.Id == owner && u.IsActive, ct), "ownerId", "An active user.");
        }
        v.ThrowIfInvalid();
        var normalized = Normalize(name);
        if (await db.Checklists.AnyAsync(c => c.NormalizedName == normalized && c.Id != (current == null ? Guid.Empty : current.Id), ct))
        {
            throw ApiException.Conflict(ChecklistErrors.DuplicateName, $"A checklist named {name} exists already.");
        }
        return new Fields(name, summary, description, request.OwnerId, color);
    }

    /// <summary>
    /// 422 <c>looks_like_credential</c> (§4.1, as a page's text): lines of the description or of a section's or item's help that look like a
    /// password and weren't there before. Acknowledged in the editor, never over MCP.
    /// </summary>
    private static void CheckCredentials(string description, ChecklistContent content, string? before, ChecklistContent was)
    {
        static string Helps(ChecklistContent c) => string.Join("\n", c.Sections.Select(s => s.Help).Concat(c.Items.Select(i => i.Help)).OfType<string>());
        LocationValues.CheckCredentials(description, before);
        LocationValues.CheckCredentials(Helps(content), Helps(was));
    }

    /// <summary>A help page newly named must exist; one named already may have been deleted since.</summary>
    private async Task CheckHelpPagesAsync(ChecklistContent content, ChecklistContent current, CancellationToken ct)
    {
        var named = current.Items.Select(i => i.HelpPageId).OfType<Guid>().ToHashSet();
        var ids = content.Items.Select(i => i.HelpPageId).OfType<Guid>().Where(p => !named.Contains(p)).Distinct().ToList();
        if (ids.Count == 0)
        {
            return;
        }
        var found = await db.KbPages.Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        if (ids.Except(found).ToList() is [var missing, ..])
        {
            var item = content.Items.First(i => i.HelpPageId == missing);
            throw ApiException.Invalid("sections", $"{item.Text}: no such help page.");
        }
    }

    /// <summary>A free name: <paramref name="wanted"/> itself, or with <paramref name="number"/> "(2)", "(3)" … after it.</summary>
    private async Task<string> FreeNameAsync(string wanted, bool number, CancellationToken ct)
    {
        var name = wanted.Length > 100 ? wanted[..100].TrimEnd() : wanted;
        if (!number)
        {
            var normalized = Normalize(name);
            if (await db.Checklists.AnyAsync(c => c.NormalizedName == normalized, ct))
            {
                throw ApiException.Conflict(ChecklistErrors.DuplicateName, $"A checklist named {name} exists already.");
            }
            return name;
        }
        var taken = (await db.Checklists.Select(c => c.NormalizedName).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? "" : $" ({n})";
            var candidate = (name.Length + suffix.Length > 100 ? name[..(100 - suffix.Length)].TrimEnd() : name) + suffix;
            if (!taken.Contains(Normalize(candidate)))
            {
                return candidate;
            }
        }
    }

    private ChecklistEntity Add(Fields fields, ChecklistContent content)
    {
        var by = LocationActor.Of(accessor);
        var now = Clock.UtcNow;
        var c = new ChecklistEntity { Id = Guid.NewGuid(), CreatedAt = now, CreatedBy = by.Id, CreatedByName = by.Name };
        Apply(c, fields);
        Touch(c, now, by);
        db.Checklists.Add(c);
        AddRevision(c, content, now, by);
        return c;
    }

    private static void Apply(ChecklistEntity c, Fields fields)
    {
        c.Name = fields.Name;
        c.NormalizedName = Normalize(fields.Name);
        c.Summary = fields.Summary;
        c.Description = fields.Description;
        c.PlainText = MarkdownText.Read(fields.Description).PlainText;
        c.OwnerId = fields.OwnerId;
        c.Color = fields.Color;
    }

    /// <summary>The next revision (§4.2), which new runs use from now on.</summary>
    private void AddRevision(ChecklistEntity c, ChecklistContent content, DateTime now, LocationActor by)
    {
        var revision = new ChecklistRevisionEntity
        {
            Id = Guid.NewGuid(), ChecklistId = c.Id, Number = c.RevisionNumber + 1, Content = content.Write(), CreatedAt = now, CreatedBy = by.Id,
            CreatedByName = by.Name,
        };
        db.ChecklistRevisions.Add(revision);
        c.CurrentRevisionId = revision.Id;
        c.RevisionNumber = revision.Number;
    }

    private static void Touch(ChecklistEntity c, DateTime now, LocationActor by)
    {
        c.UpdatedAt = now;
        c.UpdatedBy = by.Id;
        c.UpdatedByName = by.Name;
    }

    /// <summary>The objects to link, named as a link says them; those that don't exist are left out.</summary>
    private async Task<Dictionary<(ChecklistLinkKind Kind, Guid Id), string>> NamesAsync(IReadOnlyList<(ChecklistLinkKind Kind, Guid Id)> targets, CancellationToken ct)
    {
        var names = new Dictionary<(ChecklistLinkKind, Guid), string>();
        var pages = targets.Where(t => t.Kind == ChecklistLinkKind.Page).Select(t => t.Id).ToList();
        foreach (var p in await db.KbPages.AsNoTracking().Where(p => pages.Contains(p.Id)).Select(p => new { p.Id, p.Number, p.Title }).ToListAsync(ct))
        {
            names[(ChecklistLinkKind.Page, p.Id)] = $"page KB-{p.Number} {p.Title}";
        }
        var hosts = targets.Where(t => t.Kind == ChecklistLinkKind.Host).Select(t => t.Id).ToList();
        foreach (var h in await db.Hosts.AsNoTracking().Where(h => hosts.Contains(h.Id)).Select(h => new { h.Id, h.Name }).ToListAsync(ct))
        {
            names[(ChecklistLinkKind.Host, h.Id)] = $"host {h.Name}";
        }
        var locations = targets.Where(t => t.Kind == ChecklistLinkKind.Location).Select(t => t.Id).ToList();
        foreach (var l in await db.Locations.AsNoTracking().Where(l => locations.Contains(l.Id)).Select(l => new { l.Id, l.Name }).ToListAsync(ct))
        {
            names[(ChecklistLinkKind.Location, l.Id)] = $"location {l.Name}";
        }
        var responsibilities = targets.Where(t => t.Kind == ChecklistLinkKind.Responsibility).Select(t => t.Id).ToList();
        foreach (var r in await db.Responsibilities.AsNoTracking().Where(r => responsibilities.Contains(r.Id)).Select(r => new { r.Id, r.Name }).ToListAsync(ct))
        {
            names[(ChecklistLinkKind.Responsibility, r.Id)] = $"responsibility {r.Name}";
        }
        return names;
    }

    private static string What(ChecklistLinkKind kind, string name, int? number) => kind switch
    {
        ChecklistLinkKind.Page => $"page KB-{number} {name}",
        ChecklistLinkKind.Host => $"host {name}",
        ChecklistLinkKind.Location => $"location {name}",
        _ => $"responsibility {name}",
    };

    /// <summary>"2 items added, 1 reworded" for the audit entry; the History tab shows each change.</summary>
    private static string Changes(IReadOnlyList<ChecklistRevisionChange> changes) =>
        string.Join(", ", changes.GroupBy(c => c.Kind).Select(g => g.Key switch
        {
            ChecklistChangeKind.SectionAdded => $"{Count(g.Count(), "section")} added",
            ChecklistChangeKind.SectionRemoved => $"{Count(g.Count(), "section")} removed",
            ChecklistChangeKind.SectionRenamed => $"{Count(g.Count(), "section")} renamed",
            ChecklistChangeKind.SectionMoved => $"{Count(g.Count(), "section")} moved",
            ChecklistChangeKind.SectionHelpChanged => $"{Count(g.Count(), "section's help", "sections' help")} changed",
            ChecklistChangeKind.ItemAdded => $"{Count(g.Count(), "item")} added",
            ChecklistChangeKind.ItemRemoved => $"{Count(g.Count(), "item")} removed",
            ChecklistChangeKind.ItemReworded => $"{Count(g.Count(), "item")} reworded",
            ChecklistChangeKind.ItemMoved => $"{Count(g.Count(), "item")} moved",
            _ => $"{Count(g.Count(), "item")} changed",
        }));

    private static string Join(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            1 => list[0],
            2 or 3 => $"{string.Join(", ", list[..^1])} and {list[^1]}",
            _ => $"{list[0]}, {list[1]} and {list.Count - 2} more",
        };
    }

    private static string Count(int n, string what, string? plural = null) => $"{n} {(n == 1 ? what : plural ?? what + "s")}";

    private static AuditTarget Target(ChecklistEntity c) => AuditTarget.Of(AuditTargets.Checklist, c.Id, c.Name);

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();
}

/// <summary>The checklists' error codes (docs/checklists-plan.md §12).</summary>
public static class ChecklistErrors
{
    public const string DuplicateName = "duplicate_name";
    public const string HasRuns = "has_runs";
    public const string NoTaskList = "no_task_list";
    public const string NoItems = "no_items";
    public const string Archived = "archived";
    public const string RunClosed = "run_closed";
    public const string RunIncomplete = "run_incomplete";
    public const string NotOnDemand = "not_on_demand";
    public const string NotCompleted = "not_completed";
}
