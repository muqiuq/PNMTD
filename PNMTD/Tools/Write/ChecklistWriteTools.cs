using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Models.Db;
using static PNMTD.Tools.ToolArgs;

namespace PNMTD.Tools.Write;

/// <summary>
/// Changing checklists over MCP (docs/checklists-plan.md §9), with <i>Checklists: Edit</i>, as the page's <i>Edit</i> does and through the
/// same services: a checklist's name, summary, description, sections and items (<see cref="ChecklistService"/>, each change a revision),
/// its links, and its assignments (<see cref="ChecklistAssignmentService"/>, which the scheduler then follows at once). The tools turn their
/// arguments into the editor's requests, pages by number and only those a machine may read; the services check them and write the audit
/// log. Nothing at <i>Manage</i> (archiving, deleting, the settings), and nothing that answers a run: a run is a person's (§16, question 7).
/// Cookie never gets these.
/// </summary>
public static class ChecklistWriteTools
{
    private static readonly string[] Assignees = Enum.GetNames<ChecklistAssignee>();
    private static readonly string[] Levels = Enum.GetNames<ChecklistAlertLevel>();
    private static readonly string[] Weekdays = Enum.GetNames<DayOfWeek>();
    private static readonly string[] Kinds = Enum.GetNames<ChecklistItemKind>();
    private static readonly string[] Photos = Enum.GetNames<ChecklistPhoto>();
    private static readonly string[] Schedules = Enum.GetNames<ChecklistScheduleKind>();

    /// <summary>The longest name of a checklist (§4.1) and of an assignment (§6).</summary>
    public const int MaxName = 100;
    public const int MaxAssignmentName = 60;
    private const int MaxSummary = 300;
    private const int MaxDescription = 200_000;
    private const int MaxKey = 40;

    public static readonly IReadOnlyList<ToolSpec> All =
    [
        new("checklist_create", "Create a checklist",
            $"A new checklist (a routine set up once and done often) with its sections and items in order, as revision 1. Items are Check (a "
            + $"checkbox, the default), Value (a number with a unit and an expected range, min and max) or Text (a short answer); required unless "
            + $"required is false; notApplicableAllowed lets N/A be chosen with a reason; photo None, Optional or Required; helpPageNumber a "
            + $"knowledge base page beside the item. 1 to {ChecklistRules.MaxSections} sections (titles of at most {ChecklistRules.MaxTitle} "
            + $"characters), at most {ChecklistRules.MaxItems} items of at most {ChecklistRules.MaxText} characters. Names are unique. Keys are made: "
            + "leave them out. Credentials in the description or help are refused (looks_like_credential). Assignments come with "
            + "checklist_assignment_set.",
            Schema(Text("name", $"1 to {MaxName} characters, unique", true), Text("summary", "One line"),
                Text("description", "Markdown, as a knowledge base page's text"), Sections(required: true)),
            Area.Checklists, Level.Edit, ToolKind.Write, CreateAsync) { AuditEvents = [AuditEvents.ChecklistCreated] },
        new("checklist_update", "Change a checklist",
            "Changes the given fields of a checklist; the others stay. An empty summary clears it. Every change is a new revision; the same "
            + "content again makes none. sections replaces all sections and items: give baseRevision, the revision checklist_get gave; if "
            + "someone saved in between, the answer is edit_conflict. Keep each item's key from checklist_get to keep its history (a reworded "
            + "item with its key is the same item); an item without a key is a new one, and a key the checklist never had is refused. Runs "
            + "already begun keep the revision they began with.",
            Schema(Id("id", "The checklist"), Text("name", $"1 to {MaxName} characters"), Text("summary", "One line; an empty text clears it"),
                Text("description", "Markdown, the whole text"), Sections(required: false), Int("baseRevision", "With sections: the revision you read")),
            Area.Checklists, Level.Edit, ToolKind.Write, UpdateAsync) { AuditEvents = [AuditEvents.ChecklistChanged] },
        new("checklist_link", "Link a checklist",
            $"Links a checklist to a knowledge base page (pageNumber), a host, a location or a responsibility: they then show it in their Checklists "
            + $"panel, and the knowledge map connects them. At most {ChecklistRules.MaxLinks} links. Linking what is linked already changes nothing.",
            Schema(Id("id", "The checklist"), Int("pageNumber", "A knowledge base page"), Id("hostId", "A host", required: false),
                Id("locationId", "A location", required: false), Id("responsibilityId", "A responsibility", required: false)),
            Area.Checklists, Level.Edit, ToolKind.Write, LinkAsync) { AuditEvents = [AuditEvents.ChecklistLinked], Idempotent = true },
        new("checklist_unlink", "Unlink a checklist",
            "Removes a checklist's link, by its linkId (checklist_get's links) or by what it points to: pageNumber, hostId, locationId or responsibilityId.",
            Schema(Id("id", "The checklist"), Id("linkId", "The link", required: false), Int("pageNumber", "A knowledge base page"),
                Id("hostId", "A host", required: false), Id("locationId", "A location", required: false), Id("responsibilityId", "A responsibility", required: false)),
            Area.Checklists, Level.Edit, ToolKind.Write, UnlinkAsync) { AuditEvents = [AuditEvents.ChecklistUnlinked], Idempotent = true },
        new("checklist_assignment_set", "Set a checklist's assignment",
            "Creates an assignment of a checklist (without assignmentId) or changes one (with it; what is left out stays): who does the checklist "
            + "and when. assignedTo: DayResponsible (the availability plan's responsible of the day, then the plan's chain), Responsibility, Person "
            + "or Group (with assigneeId), or Anyone. schedule.kind: WorkdayStart (the first working period's start plus offsetMinutes, 0 when left "
            + "out), WorkdayEnd (the last period's end minus offsetMinutes, 60), AtTime (time on weekdays, Monday to Friday when left out), Weekly "
            + "(one weekday and a time), Monthly (dayOfMonth 1 to 28, -1 the last, 0 the first working day, and a time) or WhenNeeded. A new one "
            + "takes the checklists' settings for what is left out (by default due 60 minutes after it opens, a reminder 15 minutes before, the next "
            + "one in the chain told 30 minutes after; 0: none; dueAtEndOfDay for the end of the working day); its sensor is at Warning on PNMT's "
            + "host, Off when needed. Closed days have no runs unless alsoOnClosedDays. The request's case is two: Morning (DayResponsible, "
            + "WorkdayStart) and Evening (DayResponsible, WorkdayEnd, dueAtEndOfDay).",
            Schema(
                Id("checklistId", "The checklist"),
                Id("assignmentId", "The assignment to change; none for a new one", required: false),
                Text("name", $"Morning, Evening: 1 to {MaxAssignmentName} characters, unique in the checklist"),
                Bool("enabled", "false stops it without removing it"),
                Choice("assignedTo", "Who does it", Assignees),
                Id("assigneeId", "Responsibility, Person, Group: its id", required: false),
                Id("standInUserId", "A user when the chain has nobody", required: false),
                Id("standInGroupId", "Or a group when the chain has nobody", required: false),
                Bool("clearStandIn", "true: no stand-in"),
                Nested("schedule", "When",
                    Choice("kind", string.Join(", ", Schedules), Schedules, true),
                    Int("offsetMinutes", "WorkdayStart: after the start; WorkdayEnd: before the end (0 to 720)"),
                    Text("time", "AtTime, Weekly, Monthly: the local time, HH:mm"),
                    Choices("weekdays", "AtTime: the weekdays; Weekly: one", Weekdays),
                    Int("dayOfMonth", "Monthly: 1 to 28, -1 the last, 0 the first working day")),
                Int("dueAfterMinutes", "Due this many minutes after it opens, 1 to 1440"),
                Bool("dueAtEndOfDay", "true: due at the end of the working day"),
                Int("remindBeforeMinutes", "A reminder this many minutes before the deadline; 0 for none"),
                Int("escalateAfterMinutes", "The next one in the chain this many minutes after the deadline; 0 for none"),
                Bool("alsoOnClosedDays", "true: also on the plan's closed days"),
                Id("continuesFromId", "The assignment whose handover note its runs show first", required: false),
                Bool("clearContinuesFrom", "true: the default rule"),
                Choice("sensorLevel", "The assignment's sensor: Off, Warning or Failure", Levels),
                Id("sensorHostId", "The sensor's host", required: false),
                Bool("sensorOnPnmt", "true: the sensor on PNMT's own host")),
            Area.Checklists, Level.Edit, ToolKind.Write, AssignmentSetAsync)
        {
            AuditEvents = [AuditEvents.ChecklistAssignmentCreated, AuditEvents.ChecklistAssignmentChanged],
        },
        new("checklist_assignment_remove", "Remove a checklist's assignment",
            "Removes an assignment and its sensor: no more occurrences. Its runs stay, as runs when needed; those that never opened go with it.",
            Schema(Id("checklistId", "The checklist"), Id("assignmentId", "The assignment")),
            Area.Checklists, Level.Edit, ToolKind.Write, AssignmentRemoveAsync)
        {
            AuditEvents = [AuditEvents.ChecklistAssignmentRemoved], Destructive = true,
        },
    ];

    // --- the sections' schema and reading them ------------------------------------------------------------------------------------

    private static ToolArgs.Field Sections(bool required)
    {
        var item = Schema(
            Text("key", "Its key from checklist_get, to keep its history; none for a new item"),
            Text("text", $"What to check, at most {ChecklistRules.MaxText} characters", true),
            Choice("kind", "Check (the default), Value or Text", Kinds),
            Bool("required", "true when left out"),
            Bool("notApplicableAllowed", "N/A may be chosen, with a reason"),
            Text("unit", "Value: the unit, as °C"),
            new ToolArgs.Field("min", "number", "Value: the lowest expected"),
            new ToolArgs.Field("max", "number", "Value: the highest expected"),
            Choice("photo", "None (the default), Optional or Required", Photos),
            Text("help", "How to check it, Markdown"),
            Int("helpPageNumber", "A knowledge base page beside the item"));
        var section = Schema(
            Text("key", "Its key from checklist_get; none for a new section"),
            Text("title", "The section's title", true),
            Text("help", "Help for the section, Markdown"),
            new ToolArgs.Field("items", "array", "The section's items, in order") { Extra = new JsonObject { ["items"] = item } });
        return new ToolArgs.Field("sections", "array", "The sections in order, each with its items", required) { Extra = new JsonObject { ["items"] = section } };
    }

    /// <summary>An item as given, its help page by number until <see cref="RequestsAsync"/> finds it.</summary>
    private sealed record ItemDraft(ChecklistItemRequest Request, int? HelpPageNumber);

    private sealed record SectionDraft(ChecklistSectionRequest Request, IReadOnlyList<ItemDraft> Items);

    private static IReadOnlyList<SectionDraft>? SectionsOf(JsonElement args)
    {
        if (!Has(args, "sections"))
        {
            return null;
        }
        if (args.GetProperty("sections") is not { ValueKind: JsonValueKind.Array } list)
        {
            throw ToolException.Invalid("sections must be a list.");
        }
        return [.. list.EnumerateArray().Select((s, i) =>
        {
            if (s.ValueKind != JsonValueKind.Object)
            {
                throw ToolException.Invalid($"Section {i + 1} must be an object.");
            }
            var items = Has(s, "items")
                ? s.GetProperty("items") is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().Select((x, j) => ItemOf(x, $"Section {i + 1}, item {j + 1}")).ToList()
                    : throw ToolException.Invalid($"Section {i + 1}'s items must be a list.")
                : [];
            return new SectionDraft(new ChecklistSectionRequest(Key(s), OptionalText(s, "title", ChecklistRules.MaxTitle),
                OptionalText(s, "help", ChecklistRules.MaxSectionHelp), []), items);
        })];
    }

    private static string? Key(JsonElement x) => OptionalText(x, "key", MaxKey) is { Length: > 0 } key ? key : null;

    private static ItemDraft ItemOf(JsonElement x, string at)
    {
        if (x.ValueKind != JsonValueKind.Object)
        {
            throw ToolException.Invalid($"{at} must be an object.");
        }
        decimal? Number(string name) => Has(x, name)
            ? x.GetProperty(name) is { ValueKind: JsonValueKind.Number } n && n.TryGetDecimal(out var v) ? v : throw ToolException.Invalid($"{at}: {name} must be a number.")
            : null;
        T Choice<T>(string name, T fallback) where T : struct, Enum => OptionalText(x, name, 16) is { } text
            ? Enum.TryParse<T>(text, ignoreCase: true, out var value) && Enum.IsDefined(value) ? value
                : throw ToolException.Invalid($"{at}: {name} is {string.Join(", ", Enum.GetNames<T>())}.")
            : fallback;
        var kind = Choice("kind", ChecklistItemKind.Check);
        var unit = OptionalText(x, "unit", ChecklistRules.MaxUnit);
        var (min, max) = (Number("min"), Number("max"));
        // The editor drops what isn't the kind's; a tool's caller is told.
        if (kind != ChecklistItemKind.Value && (min is not null || max is not null || !string.IsNullOrEmpty(unit)))
        {
            throw ToolException.Invalid($"{at}: a unit and a range are a Value item's.");
        }
        return new ItemDraft(new ChecklistItemRequest(Key(x), OptionalText(x, "text", ChecklistRules.MaxText), OptionalText(x, "help", ChecklistRules.MaxItemHelp),
            null, kind, OptionalBool(x, "required") ?? true, OptionalBool(x, "notApplicableAllowed") ?? false, unit, min, max,
            Choice("photo", ChecklistPhoto.None)), Has(x, "helpPageNumber") ? IntOf(x, "helpPageNumber") : null);
    }

    /// <summary>
    /// The drafts as the editor's requests: help pages by number, only those a machine may read (docs/locations-knowledge-plan.md §7.4); an
    /// item kept by its key keeps a help page the tools never showed (a sensitive one) unless another is given.
    /// </summary>
    private static async Task<List<ChecklistSectionRequest>> RequestsAsync(PnmtdDbContext db, IReadOnlyList<SectionDraft> drafts, ChecklistContent current,
        CancellationToken ct)
    {
        var numbers = drafts.SelectMany(s => s.Items).Select(i => i.HelpPageNumber).OfType<int>().Distinct().ToList();
        var pages = numbers.Count == 0 ? []
            : await MachineAccess.Pages(db).Where(p => numbers.Contains(p.Number)).ToDictionaryAsync(p => p.Number, p => p.Id, ct);
        var helpPages = current.Items.Select(i => i.HelpPageId).OfType<Guid>().Distinct().ToList();
        var shown = helpPages.Count == 0 ? []
            : (await MachineAccess.Pages(db).Where(p => helpPages.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        return [.. drafts.Select((s, i) => s.Request with
        {
            Items = [.. s.Items.Select((item, j) =>
            {
                Guid? page = item.HelpPageNumber is { } number
                    ? pages.TryGetValue(number, out var id) ? id : throw ToolException.Invalid($"Section {i + 1}, item {j + 1}: there is no page {number}.")
                    : item.Request.Key is { } key && current.Item(key)?.HelpPageId is { } kept && !shown.Contains(kept) ? kept : null;
                return item.Request with { HelpPageId = page };
            })],
        })];
    }

    // --- the tools --------------------------------------------------------------------------------------------------------------------

    private static ChecklistToolService Reads(ToolContext ctx, PnmtdDbContext db) => Read.ChecklistReadTools.Service(ctx, db);

    private static async Task<object> CreateAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var sections = SectionsOf(args) ?? throw ToolException.Invalid("sections: at least one, with its items.");
        var request = new ChecklistRequest(TextOf(args, "name", 1, MaxName), OptionalText(args, "summary", MaxSummary),
            OptionalText(args, "description", MaxDescription) ?? "", null, null, await RequestsAsync(db, sections, ChecklistContent.Empty, ct));
        var created = await ctx.Services.GetRequiredService<ChecklistService>().CreateAsync(request, ct);
        ctx.Summary = "created a checklist";
        return await Reads(ctx, db).DetailAsync(created.Id, ctx, ct);
    }

    /// <summary>The editor's whole form from what is there now, with the given fields changed; one save, one revision (§4.2).</summary>
    private static async Task<object> UpdateAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var id = IdOf(args);
        if (!new[] { "name", "summary", "description", "sections" }.Any(f => Has(args, f)))
        {
            throw ToolException.Invalid("Nothing to change: give name, summary, description, or sections with baseRevision.");
        }
        var c = await db.Checklists.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw ToolException.NotFound("checklist");
        var content = await ctx.Services.GetRequiredService<ChecklistQueries>().CurrentContentAsync(c, ct);
        var drafts = SectionsOf(args);
        int? revision = c.RevisionNumber;
        if (drafts is not null)
        {
            revision = Has(args, "baseRevision") ? IntOf(args, "baseRevision") : throw ToolException.Invalid("sections need baseRevision, the revision checklist_get gave.");
        }
        var sections = drafts is null ? ChecklistRules.Requests(content) : await RequestsAsync(db, drafts, content, ct);
        var request = new ChecklistRequest(OptionalText(args, "name", MaxName) ?? c.Name, OptionalText(args, "summary", MaxSummary) ?? c.Summary,
            OptionalText(args, "description", MaxDescription) ?? c.Description, c.OwnerId, c.Color, sections, revision);
        var saved = await ctx.Services.GetRequiredService<ChecklistService>().UpdateAsync(id, request, ct);
        var changed = saved.RevisionNumber != c.RevisionNumber;
        ctx.Summary = changed ? $"changed a checklist, now at revision {saved.RevisionNumber}" : "a checklist, unchanged";
        var detail = await Reads(ctx, db).DetailAsync(id, ctx, ct);
        return changed ? detail : new { Unchanged = "It was so already: nothing changed.", Checklist = detail };
    }

    /// <summary>One page (by number, a machine may read it), host, location or responsibility, as a link names it.</summary>
    private static async Task<(ChecklistLinkKind Kind, Guid Id)> TargetAsync(JsonElement args, PnmtdDbContext db, CancellationToken ct)
    {
        int? number = Has(args, "pageNumber") ? IntOf(args, "pageNumber") : null;
        var (host, location, responsibility) = (OptionalId(args, "hostId"), OptionalId(args, "locationId"), OptionalId(args, "responsibilityId"));
        if (new object?[] { number, host, location, responsibility }.Count(x => x is not null) != 1)
        {
            throw ToolException.Invalid("One of pageNumber, hostId, locationId and responsibilityId.");
        }
        if (number is { } n)
        {
            // A page machines may not read is no page here (docs/locations-knowledge-plan.md §7.4).
            return (ChecklistLinkKind.Page, await MachineAccess.Pages(db).Where(p => p.Number == n).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct)
                ?? throw ToolException.NotFound("page"));
        }
        if (host is { } h)
        {
            return await db.Hosts.AnyAsync(x => x.Id == h, ct) ? (ChecklistLinkKind.Host, h) : throw ToolException.NotFound("host");
        }
        if (location is { } l)
        {
            return await db.Locations.AnyAsync(x => x.Id == l, ct) ? (ChecklistLinkKind.Location, l) : throw ToolException.NotFound("location");
        }
        var r = responsibility!.Value;
        return await db.Responsibilities.AnyAsync(x => x.Id == r, ct) ? (ChecklistLinkKind.Responsibility, r) : throw ToolException.NotFound("responsibility");
    }

    private static ChecklistLinkTarget TargetOf(ChecklistLinkEntity l) => l.ResponsibilityId is { } r ? new(ChecklistLinkKind.Responsibility, r)
        : l.PageId is { } p ? new(ChecklistLinkKind.Page, p) : l.HostId is { } h ? new(ChecklistLinkKind.Host, h) : new(ChecklistLinkKind.Location, l.LocationId);

    private static async Task<List<ChecklistLinkEntity>> LinksAsync(PnmtdDbContext db, Guid id, CancellationToken ct) =>
        await db.Checklists.AnyAsync(c => c.Id == id, ct)
            ? await db.ChecklistLinks.AsNoTracking().Where(l => l.ChecklistId == id).OrderBy(l => l.CreatedAt).ToListAsync(ct)
            : throw ToolException.NotFound("checklist");

    /// <summary>The links with one more (§4.4), saved as the page saves them; one there already leaves them as they are.</summary>
    private static async Task<object> LinkAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var id = IdOf(args);
        var links = await LinksAsync(db, id, ct);
        var target = await TargetAsync(args, db, ct);
        var targets = links.Select(TargetOf).ToList();
        var linked = !targets.Contains(new ChecklistLinkTarget(target.Kind, target.Id));
        if (linked && links.Count >= ChecklistRules.MaxLinks)
        {
            throw ApiException.Conflict("too_many_links", $"A checklist links at most {ChecklistRules.MaxLinks} pages, hosts, locations and responsibilities.");
        }
        await ctx.Services.GetRequiredService<ChecklistService>().SetLinksAsync(id,
            new ChecklistLinksRequest(linked ? [.. targets, new(target.Kind, target.Id)] : targets), ct);
        ctx.Summary = linked ? "linked a checklist" : "a checklist's link, there already";
        var detail = await Reads(ctx, db).DetailAsync(id, ctx, ct);
        return linked ? detail : new { AlreadyLinked = true, Checklist = detail };
    }

    private static async Task<object> UnlinkAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var id = IdOf(args);
        var links = await LinksAsync(db, id, ct);
        ChecklistLinkEntity link;
        if (OptionalId(args, "linkId") is { } linkId)
        {
            link = links.SingleOrDefault(l => l.Id == linkId) ?? throw ToolException.NotFound("link");
        }
        else if (new[] { "pageNumber", "hostId", "locationId", "responsibilityId" }.Any(f => Has(args, f)))
        {
            var (kind, target) = await TargetAsync(args, db, ct);
            link = links.SingleOrDefault(l => TargetOf(l) == new ChecklistLinkTarget(kind, target)) ?? throw ToolException.NotFound("link");
        }
        else
        {
            throw ToolException.Invalid("The link's id, or what it points to.");
        }
        await ctx.Services.GetRequiredService<ChecklistService>().SetLinksAsync(id,
            new ChecklistLinksRequest([.. links.Where(l => l.Id != link.Id).Select(TargetOf)]), ct);
        ctx.Summary = "unlinked a checklist";
        return await Reads(ctx, db).DetailAsync(id, ctx, ct);
    }

    /// <summary>The tool's schedule (§6.2) as the assignment's: the end of the working day 60 minutes before by default, at a time Monday to Friday.</summary>
    private static ChecklistSchedule ScheduleOf(JsonElement s)
    {
        var kind = OptionalEnum<ChecklistScheduleKind>(s, "kind") ?? throw ToolException.Invalid($"schedule.kind is one of {string.Join(", ", Schedules)}.");
        var offset = Has(s, "offsetMinutes") ? IntOf(s, "offsetMinutes") : kind == ChecklistScheduleKind.WorkdayEnd ? ChecklistTimes.DefaultEndOffset : 0;
        var weekdays = OptionalEnums<DayOfWeek>(s, "weekdays");
        if (kind == ChecklistScheduleKind.AtTime && weekdays is not { Count: > 0 })
        {
            weekdays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
        }
        return new ChecklistSchedule(kind, offset, OptionalText(s, "time", 8), weekdays, Has(s, "dayOfMonth") ? IntOf(s, "dayOfMonth") : null);
    }

    /// <summary>
    /// The assignment's whole form (§6): what is given, else what it has now; for a new one the settings' defaults (the service's). 0 minutes
    /// of a reminder or an escalation is none.
    /// </summary>
    private static async Task<object> AssignmentSetAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var checklist = IdOf(args, "checklistId");
        if (!await db.Checklists.AnyAsync(c => c.Id == checklist, ct))
        {
            throw ToolException.NotFound("checklist");
        }
        var now = OptionalId(args, "assignmentId") is { } existing
            ? await db.ChecklistAssignments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == existing && a.ChecklistId == checklist, ct) ?? throw ToolException.NotFound("assignment")
            : null;
        var name = OptionalText(args, "name", MaxAssignmentName);
        var assignee = OptionalEnum<ChecklistAssignee>(args, "assignedTo");
        var schedule = ObjectOf(args, "schedule") is { } s ? ScheduleOf(s) : null;
        if (now is null && (name is null || assignee is null || schedule is null))
        {
            throw ToolException.Invalid("A new assignment needs name, assignedTo and schedule.");
        }
        var standInUser = OptionalId(args, "standInUserId");
        var standInGroup = OptionalId(args, "standInGroupId");
        if (standInUser is not null && standInGroup is not null)
        {
            throw ToolException.Invalid("One stand-in: a user or a group.");
        }
        var keepStandIn = OptionalBool(args, "clearStandIn") != true && standInUser is null && standInGroup is null;
        int? Minutes(string field) => Has(args, field) ? IntOf(args, field) : null;
        var (due, remind, escalate) = (Minutes("dueAfterMinutes"), Minutes("remindBeforeMinutes"), Minutes("escalateAfterMinutes"));
        var atDayEnd = OptionalBool(args, "dueAtEndOfDay") ?? (due is null && now is not null && now.DueAfterMinutes is null);
        var noReminder = remind == 0 || (remind is null && now is not null && now.RemindBeforeMinutes is null);
        var noEscalation = escalate == 0 || (escalate is null && now is not null && now.EscalateAfterMinutes is null);
        var request = new ChecklistAssignmentRequest(
            name ?? now!.Name,
            assignee ?? now!.Assignee,
            assignee is not null ? OptionalId(args, "assigneeId") : OptionalId(args, "assigneeId") ?? now?.AssigneeId,
            schedule ?? ChecklistSchedule.Parse(now!.Schedule),
            Enabled: OptionalBool(args, "enabled") ?? now?.Enabled ?? true,
            StandInUserId: keepStandIn ? now?.StandInUserId : standInUser,
            StandInGroupId: keepStandIn ? now?.StandInGroupId : standInGroup,
            DueAfterMinutes: atDayEnd ? null : due ?? now?.DueAfterMinutes,
            DueAtDayEnd: atDayEnd,
            RemindBeforeMinutes: noReminder ? null : remind ?? now?.RemindBeforeMinutes,
            NoReminder: noReminder,
            EscalateAfterMinutes: noEscalation ? null : escalate ?? now?.EscalateAfterMinutes,
            NoEscalation: noEscalation,
            AlsoOnClosedDays: OptionalBool(args, "alsoOnClosedDays") ?? now?.AlsoOnClosedDays ?? false,
            ContinuesFromId: OptionalBool(args, "clearContinuesFrom") == true ? null : OptionalId(args, "continuesFromId") ?? now?.ContinuesFromId,
            AlertLevel: OptionalEnum<ChecklistAlertLevel>(args, "sensorLevel") ?? now?.AlertLevel,
            SensorHostId: OptionalBool(args, "sensorOnPnmt") == true ? null : OptionalId(args, "sensorHostId") ?? now?.SensorHostId);
        var service = ctx.Services.GetRequiredService<ChecklistAssignmentService>();
        // The tool's two events: which one this call is.
        AuditScope.Current?.UseEvent(now is null ? AuditEvents.ChecklistAssignmentCreated : AuditEvents.ChecklistAssignmentChanged);
        var saved = now is null ? await service.CreateAsync(checklist, request, ct) : await service.UpdateAsync(checklist, now.Id, request, ct);
        ctx.Summary = now is null ? "created a checklist's assignment" : "changed a checklist's assignment";
        return new { AssignmentId = saved.Id, Created = now is null, Checklist = await Reads(ctx, db).DetailAsync(checklist, ctx, ct) };
    }

    private static async Task<object> AssignmentRemoveAsync(JsonElement args, ToolContext ctx, PnmtdDbContext db, CancellationToken ct)
    {
        var checklist = IdOf(args, "checklistId");
        var id = IdOf(args, "assignmentId");
        var a = await db.ChecklistAssignments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ChecklistId == checklist, ct)
            ?? throw ToolException.NotFound("assignment");
        var kept = await db.ChecklistRuns.CountAsync(r => r.AssignmentId == id && r.State != ChecklistRunState.Waiting, ct);
        await ctx.Services.GetRequiredService<ChecklistAssignmentService>().DeleteAsync(checklist, id, ct);
        ctx.Summary = $"removed the assignment {a.Name}";
        return new { Removed = a.Name, RunsKept = kept, Checklist = await Reads(ctx, db).DetailAsync(checklist, ctx, ct) };
    }
}
