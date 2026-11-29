using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Locations;

namespace PNMTD.Services.Domain;

public sealed partial class SearchService(PnmtdDbContext db, LocationTree locations, IHttpContextAccessor accessor, IServiceProvider services)
{
    /// <summary>
    /// Hosts and sensors whose name contains q (hosts also by location text), locations by name (with their paths), and
    /// pages (docs/locations-knowledge-plan.md §6.7): the page of a number first, then by title, summary or tag. <c>#tag</c>
    /// searches pages by their tags only. At most <paramref name="limit"/> of each; archived pages never.
    /// </summary>
    public async Task<SearchResult> SearchAsync(string? q, int limit, CancellationToken ct)
    {
        var pattern = Text.Pattern(q);
        new ApiValidator()
            .Check(pattern is not null, "q", "What to search for.")
            .Check(limit is >= 1 and <= 100, "limit", "Between 1 and 100.")
            .ThrowIfInvalid();
        var term = q!.Trim();
        var tickets = await TicketsAsync(term, pattern!, limit, ct);
        if (term.StartsWith('#'))
        {
            return new SearchResult([], [], [], await PagesByTagAsync(term.TrimStart('#').Trim().ToLowerInvariant(), limit, ct), tickets, []);
        }
        var hosts = await HostsAsync(pattern!, limit, ct);
        var sensors = await db.Sensors.AsNoTracking()
            .Where(s => EF.Functions.ILike(s.Name, pattern!, @"\"))
            .OrderBy(s => s.Name).ThenBy(s => s.Parent.Name)
            .Take(limit)
            .Select(s => new SearchSensor(s.Id, s.Name, s.Type, s.ParentId, s.Parent.Name))
            .ToListAsync(ct);
        return new SearchResult(hosts, sensors, await LocationsAsync(pattern!, limit, ct), await PagesAsync(term, pattern!, limit, ct), tickets,
            await ZabbixHostsAsync(pattern!, limit, ct), await LicensesAsync(term, pattern!, limit, ct), await ChecklistsAsync(term, pattern!, limit, ct),
            await ChecklistRunsAsync(term, limit, ct));
    }

    [GeneratedRegex(@"(?<![\d.-])(?:(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})|(?<d>\d{1,2})\.(?<m>\d{1,2})\.(?<y>\d{4}|\d{2})?|(?<d>\d{1,2})\.? (?<mon>jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\.?(?: (?<y>\d{4}))?|(?<word>today|yesterday))(?![\d.-])",
        RegexOptions.IgnoreCase)]
    private static partial Regex DayPattern();

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>
    /// The day a search names (§8.4), and the rest of it: <c>2026-11-28</c>, <c>28.11.2026</c>, <c>28.11.</c> (this year), <c>28 Nov</c>,
    /// <c>today</c>, <c>yesterday</c>, with what is left of the search; none for anything else or a day that doesn't exist.
    /// </summary>
    internal static (DateOnly Day, string Name)? DayIn(string term, DateOnly today)
    {
        if (DayPattern().Match(term) is not { Success: true } m)
        {
            return null;
        }
        var rest = (term[..m.Index] + " " + term[(m.Index + m.Length)..]).Trim();
        if (m.Groups["word"].Success)
        {
            return (m.Groups["word"].Value.Equals("today", StringComparison.OrdinalIgnoreCase) ? today : today.AddDays(-1), rest);
        }
        var year = m.Groups["y"].Success ? int.Parse(m.Groups["y"].Value) : today.Year;
        year = year < 100 ? 2000 + year : year;
        var month = m.Groups["mon"].Success ? Array.IndexOf(Months, m.Groups["mon"].Value.ToLowerInvariant()) + 1 : int.Parse(m.Groups["m"].Value);
        var day = int.Parse(m.Groups["d"].Value);
        return month is >= 1 and <= 12 && year is >= 2000 and <= 9999 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? (new DateOnly(year, month, day), rest) : null;
    }

    /// <summary>
    /// A day's checklist runs (docs/checklists-plan.md §8.4), for Checklists' View: those of the day the search names (an occurrence's
    /// day, or the day a run when needed was made), the rest of it a part of the checklist's name; in time order. Waiting ones aren't runs yet.
    /// </summary>
    private async Task<IReadOnlyList<SearchChecklistRun>> ChecklistRunsAsync(string term, int limit, CancellationToken ct)
    {
        if (accessor.HttpContext?.User is not { } user || !Auth.Rights.RightsExtensions.Has(user, Auth.Rights.Area.Checklists, Auth.Rights.Level.View)
            || DayIn(term, Lib.Helper.Clock.Today) is not { } named)
        {
            return [];
        }
        var (day, rest) = named;
        var start = Lib.Helper.Clock.ToUtc(day.ToDateTime(TimeOnly.MinValue));
        var end = Lib.Helper.Clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var name = Text.Pattern(rest);
        return await (from r in db.ChecklistRuns.AsNoTracking()
                      join c in db.Checklists.AsNoTracking() on r.ChecklistId equals c.Id
                      where r.State != Models.Db.ChecklistRunState.Waiting
                            && (r.OccurrenceDate == day || (r.OccurrenceDate == null && r.CreatedAt >= start && r.CreatedAt < end))
                            && (name == null || EF.Functions.ILike(c.Name, name, @"\"))
                      orderby r.OpensAt ?? r.CreatedAt, c.Name
                      select new SearchChecklistRun(r.Id, c.Name, db.ChecklistAssignments.Where(a => a.Id == r.AssignmentId).Select(a => a.Name).FirstOrDefault(),
                          day, r.State, r.Late))
            .Take(limit).ToListAsync(ct);
    }

    /// <summary>
    /// Checklists (docs/checklists-plan.md §4.4), for their View: by name or summary first, then by an item's text in the current revision,
    /// which the result names. Archived ones are left out.
    /// </summary>
    private async Task<IReadOnlyList<SearchChecklist>> ChecklistsAsync(string term, string pattern, int limit, CancellationToken ct)
    {
        if (accessor.HttpContext?.User is not { } user || !Auth.Rights.RightsExtensions.Has(user, Auth.Rights.Area.Checklists, Auth.Rights.Level.View))
        {
            return [];
        }
        var found = await db.Checklists.AsNoTracking()
            .Where(c => c.ArchivedAt == null && (EF.Functions.ILike(c.Name, pattern, @"\") || (c.Summary != null && EF.Functions.ILike(c.Summary, pattern, @"\"))))
            .OrderBy(c => c.Name).Take(limit)
            .Select(c => new SearchChecklist(c.Id, c.Name, c.Summary, null)).ToListAsync(ct);
        if (found.Count >= limit)
        {
            return found;
        }
        // An item's text in the current revision: never the keys or kinds the JSON also holds.
        var byItem = await db.Database.SqlQuery<Guid>($"""
            SELECT c."Id" AS "Value" FROM checklists c JOIN checklist_revisions r ON r."Id" = c."CurrentRevisionId"
            WHERE c."ArchivedAt" IS NULL AND EXISTS (
                SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(r."Content"->'items') = 'array' THEN r."Content"->'items' ELSE '[]'::jsonb END) i
                WHERE i->>'text' ILIKE {pattern})
            """).ToListAsync(ct);
        var others = byItem.Except(found.Select(c => c.Id)).ToList();
        if (others.Count == 0)
        {
            return found;
        }
        var rows = await (from c in db.Checklists.AsNoTracking()
                          join r in db.ChecklistRevisions.AsNoTracking() on c.CurrentRevisionId equals r.Id
                          where others.Contains(c.Id)
                          orderby c.Name
                          select new { c.Id, c.Name, c.Summary, r.Content }).Take(limit - found.Count).ToListAsync(ct);
        return [.. found, .. rows.Select(c => new SearchChecklist(c.Id, c.Name, c.Summary,
            Checklists.ChecklistContent.Read(c.Content).Items.FirstOrDefault(i => i.Text.Contains(term, StringComparison.CurrentCultureIgnoreCase))?.Text))];
    }

    /// <summary>Licences &amp; services (docs/licences-plan.md §8.10): for their View, while the feature is on.</summary>
    private async Task<IReadOnlyList<SearchLicense>> LicensesAsync(string term, string pattern, int limit, CancellationToken ct)
    {
        if (accessor.HttpContext?.User is not { } user || !Auth.Rights.RightsExtensions.Has(user, Auth.Rights.Area.Licenses, Auth.Rights.Level.View)
            || !Licenses.LicenseSetup.Enabled(services.GetRequiredService<IConfiguration>()))
        {
            return [];
        }
        return await services.GetRequiredService<Licenses.LicenseQueries>().SearchAsync(term, pattern, limit, ct);
    }

    /// <summary>
    /// Hosts, locations and pages only, found as <see cref="SearchAsync"/> finds them: what a responsibility links
    /// (docs/responsibilities-plan.md §9.3), for those who manage responsibilities without Monitoring: View.
    /// </summary>
    public async Task<SearchResult> ObjectsAsync(string? q, int limit, CancellationToken ct)
    {
        var pattern = Text.Pattern(q);
        new ApiValidator()
            .Check(pattern is not null, "q", "What to search for.")
            .Check(limit is >= 1 and <= 100, "limit", "Between 1 and 100.")
            .ThrowIfInvalid();
        var term = q!.Trim();
        if (term.StartsWith('#'))
        {
            return new SearchResult([], [], [], await PagesByTagAsync(term.TrimStart('#').Trim().ToLowerInvariant(), limit, ct), [], []);
        }
        return new SearchResult(await HostsAsync(pattern!, limit, ct), [], await LocationsAsync(pattern!, limit, ct),
            await PagesAsync(term, pattern!, limit, ct), [], []);
    }

    private async Task<IReadOnlyList<SearchHost>> HostsAsync(string pattern, int limit, CancellationToken ct) =>
        await db.Hosts.AsNoTracking()
            .Where(h => EF.Functions.ILike(h.Name, pattern, @"\") || (h.Location != null && EF.Functions.ILike(h.Location, pattern, @"\")))
            .OrderBy(h => h.Name)
            .Take(limit)
            .Select(h => new SearchHost(h.Id, h.Name, h.Location, h.Enabled))
            .ToListAsync(ct);

    private async Task<IReadOnlyList<SearchLocation>> LocationsAsync(string pattern, int limit, CancellationToken ct)
    {
        var tree = await locations.GetAsync(ct);
        var found = await db.Locations.AsNoTracking()
            .Where(l => EF.Functions.ILike(l.Name, pattern, @"\"))
            .Select(l => new { l.Id, l.Name, l.Description })
            .ToListAsync(ct);
        return found
            .Select(l => new SearchLocation(l.Id, l.Name, tree.Path(l.Id) is { Length: > 0 } path ? path : l.Name, l.Description))
            .OrderBy(l => l.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    /// <summary>Tickets, for Redmine's View: a number from PNMT's copy or Redmine itself, other text among the linked ones' subjects.</summary>
    private async Task<IReadOnlyList<SearchTicket>> TicketsAsync(string term, string pattern, int limit, CancellationToken ct)
    {
        if (accessor.HttpContext?.User is not { } user || !Auth.Rights.RightsExtensions.Has(user, Auth.Rights.Area.Redmine, Auth.Rights.Level.View)
            || services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Redmine.RedmineOptions>>().CurrentValue is not { Enabled: true })
        {
            return [];
        }
        if (int.TryParse(term.TrimStart('#'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            var copy = await db.RedmineIssues.AsNoTracking().Where(i => i.IssueId == number && !i.Missing)
                .Select(i => new SearchTicket(i.IssueId, i.Subject, i.StatusName, i.IsClosed)).FirstOrDefaultAsync(ct);
            if (copy is not null)
            {
                return [copy];
            }
            try
            {
                // At most 5 s for a number nobody looked up yet (docs/redmine-queue-outbound-plan.md §3.6); the worker keeps reading it.
                var found = await services.GetRequiredService<Redmine.RedmineService>()
                    .SearchAsync(new RedmineQuery { Search = number.ToString(System.Globalization.CultureInfo.InvariantCulture) }, ct, TimeSpan.FromSeconds(5));
                return found.Items.Select(i => new SearchTicket(i.Id, i.Subject, i.Status, i.IsClosed)).ToList();
            }
            catch (Redmine.RedmineException)
            {
                return [];
            }
            catch (Api.ApiException e) when (e.Status == StatusCodes.Status504GatewayTimeout)
            {
                return [];
            }
        }
        return await db.RedmineIssues.AsNoTracking().Where(i => !i.Missing && EF.Functions.ILike(i.Subject, pattern, @"\"))
            .OrderBy(i => i.IsClosed).ThenByDescending(i => i.UpdatedOn).Take(limit)
            .Select(i => new SearchTicket(i.IssueId, i.Subject, i.StatusName, i.IsClosed)).ToListAsync(ct);
    }

    /// <summary>Zabbix's hosts from the mirror, for Zabbix's View: by visible or technical name, or an address.</summary>
    private async Task<IReadOnlyList<SearchZabbixHost>> ZabbixHostsAsync(string pattern, int limit, CancellationToken ct)
    {
        if (accessor.HttpContext?.User is not { } user || !Auth.Rights.RightsExtensions.Has(user, Auth.Rights.Area.Zabbix, Auth.Rights.Level.View)
            || services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Zabbix.ZabbixOptions>>().CurrentValue is not { Enabled: true })
        {
            return [];
        }
        var found = await db.ZabbixHosts.AsNoTracking()
            .Where(h => h.GoneAt == null && (EF.Functions.ILike(h.VisibleName, pattern, @"\") || EF.Functions.ILike(h.TechnicalName, pattern, @"\")
                || h.Addresses.Any(a => EF.Functions.ILike(a, pattern, @"\"))))
            .OrderBy(h => h.VisibleName).Take(limit)
            .Select(h => new { h.HostId, h.VisibleName, h.TechnicalName, h.Addresses })
            .ToListAsync(ct);
        return found.Select(h => new SearchZabbixHost(h.HostId, h.VisibleName, h.TechnicalName, h.Addresses.FirstOrDefault())).ToList();
    }

    /// <summary><c>KB-42</c>, <c>kb42</c> or <c>42</c>.</summary>
    [GeneratedRegex(@"^(?:kb\s*-?\s*)?(\d{1,9})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 250)]
    private static partial Regex PageNumber();

    private async Task<IReadOnlyList<SearchPage>> PagesAsync(string term, string pattern, int limit, CancellationToken ct)
    {
        var number = PageNumber().Match(term) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : (int?)null;
        var lower = term.ToLowerInvariant();
        var pages = await db.KbPages.AsNoTracking()
            .Where(p => p.ArchivedAt == null && (p.Number == number
                || EF.Functions.ILike(p.Title, pattern, @"\")
                || (p.Summary != null && EF.Functions.ILike(p.Summary, pattern, @"\"))
                || p.Tags.Any(t => t.Tag!.NormalizedName == lower)))
            .OrderBy(p => p.Number == number ? 0 : 1).ThenByDescending(p => p.UpdatedAt)
            .Take(limit)
            .Select(p => new { p.Id, p.Number, p.Title, p.Summary, p.Status, p.Sensitive })
            .ToListAsync(ct);
        return await WithTagsAsync(pages.Select(p => new SearchPage(p.Id, p.Number, p.Title, p.Summary, [], p.Status, p.Sensitive)).ToList(), ct);
    }

    /// <summary><c>#backup</c>: pages with a tag starting so, the most recently updated first.</summary>
    private async Task<IReadOnlyList<SearchPage>> PagesByTagAsync(string tag, int limit, CancellationToken ct)
    {
        if (tag.Length == 0)
        {
            return [];
        }
        var pages = await db.KbPages.AsNoTracking()
            .Where(p => p.ArchivedAt == null && p.Tags.Any(t => t.Tag!.NormalizedName.StartsWith(tag)))
            .OrderByDescending(p => p.UpdatedAt)
            .Take(limit)
            .Select(p => new { p.Id, p.Number, p.Title, p.Summary, p.Status, p.Sensitive })
            .ToListAsync(ct);
        return await WithTagsAsync(pages.Select(p => new SearchPage(p.Id, p.Number, p.Title, p.Summary, [], p.Status, p.Sensitive)).ToList(), ct);
    }

    private async Task<IReadOnlyList<SearchPage>> WithTagsAsync(List<SearchPage> pages, CancellationToken ct)
    {
        if (pages.Count == 0)
        {
            return pages;
        }
        var ids = pages.Select(p => p.Id).ToList();
        var tags = (await db.KbPageTags.AsNoTracking()
                .Where(t => ids.Contains(t.PageId))
                .Select(t => new { t.PageId, t.Tag!.Name })
                .ToListAsync(ct))
            .ToLookup(t => t.PageId, t => t.Name);
        return pages.Select(p => p with { Tags = tags[p.Id].Order(StringComparer.Ordinal).ToList() }).ToList();
    }
}
