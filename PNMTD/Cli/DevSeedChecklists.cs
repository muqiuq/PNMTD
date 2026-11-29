using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Cli;

/// <summary>
/// The seed's checklists (docs/checklists-plan.md §4, §5): <i>Morning check</i> (Monitoring, Backups, Tickets, Server room with a
/// temperature) in two revisions, <i>Evening check</i>, <i>Server room weekly</i> linked to a location and a host, <i>Onboarding</i>
/// when needed, and one imported from the <i>Patch day checklist</i> page; runs when needed, done and done with problems, one in
/// progress. Operators get Checklists: Run (§10.1). The assignments and their scheduled runs are the assignments' seed. On an empty
/// table only.
/// </summary>
internal static class DevSeedChecklists
{
    private sealed record Item(string Text, ChecklistItemKind Kind = ChecklistItemKind.Check, bool Required = true, bool Na = false, string? Unit = null,
        decimal? Min = null, decimal? Max = null, ChecklistPhoto Photo = ChecklistPhoto.None, string? Help = null, string? HelpPage = null);

    private sealed record Section(string Title, Item[] Items, string? Help = null);

    private static readonly Section[] Morning =
    [
        new("Monitoring", [
            new("Dashboard: nothing red that wasn't red yesterday", Help: "Compare with the evening check's handover note."),
            new("Night's alarms read", Na: true),
            new("Decisions inbox empty or assigned"),
        ]),
        new("Backups", [
            new("Last night's backups succeeded", Help: "The *backup* sensors of every server are green; a retry at 06:00 counts."),
            new("Offsite copy done", Na: true, Help: "Only on weekdays: the copy runs Monday to Friday."),
        ]),
        new("Tickets", [
            new("New tickets triaged"),
            new("Escalations answered"),
        ]),
        new("Server room", [
            new("Temperature", ChecklistItemKind.Value, Unit: "°C", Min: 18, Max: 26, Help: "The display by the door of Cage B."),
            new("UPS on mains, no alarm"),
            new("Rack doors closed", Required: false, Photo: ChecklistPhoto.Optional),
        ], "Only on days someone is in the data centre: otherwise not applicable."),
    ];

    private static readonly Section[] Evening =
    [
        new("Monitoring", [new("Dashboard checked, what's red noted in the handover"), new("Maintenance windows for the night set", Na: true)]),
        new("Backups", [new("Tonight's backup jobs scheduled")]),
        new("Tickets", [new("Open tickets handed over"), new("Tickets waiting for us", ChecklistItemKind.Text, Required: false)]),
        new("Server room", [new("Doors locked", Na: true)]),
    ];

    private static readonly Section[] Weekly =
    [
        new("Climate", [
            new("Temperature", ChecklistItemKind.Value, Unit: "°C", Min: 18, Max: 26),
            new("Humidity", ChecklistItemKind.Value, Unit: "%", Min: 30, Max: 60),
        ]),
        new("Power", [
            new("UPS self-test passed", HelpPage: "Rack B4 layout"),
            new("UPS battery replacement date", ChecklistItemKind.Text, Required: false),
        ]),
        new("Racks", [
            new("Cabling tidy, nothing unlabelled", HelpPage: "Rack B4 layout"),
            new("Rack front", Photo: ChecklistPhoto.Required, Help: "One photo of the front of Rack B4, doors open."),
        ]),
        new("Fire safety", [new("Extinguisher checked and sealed", Na: true)]),
    ];

    private static readonly Section[] Onboarding =
    [
        new("Accounts", [new("Directory account"), new("Mailbox"), new("VPN profile")]),
        new("Hardware", [new("Laptop handed over", ChecklistItemKind.Text, Help: "The asset tag, e.g. NB-0412."), new("Phone", Na: true)]),
        new("Access", [new("Badge"), new("Keys", Na: true)]),
        new("Introduction", [new("Tour of the wiki and PNMT"), new("Availability plan explained")]),
    ];

    public static string Seed(PnmtdDbContext db, DateTime now)
    {
        if (db.Checklists.Any())
        {
            return "Checklists exist already: left as they are.";
        }
        // docs/checklists-plan.md §10.1: the dev seed gives Run to its users.
        if (db.Groups.FirstOrDefault(g => g.NormalizedName == "operators") is { } operators
            && !db.Set<GroupRightEntity>().Any(r => r.GroupId == operators.Id && r.Area == Area.Checklists))
        {
            db.Set<GroupRightEntity>().Add(new GroupRightEntity { GroupId = operators.Id, Area = Area.Checklists, Level = Level.Run });
        }
        var users = db.Users.AsNoTracking().Where(u => u.IsActive).ToList();
        UserEntity? User(string username) => users.FirstOrDefault(u => u.NormalizedUsername == username);
        var admin = users.Where(u => u.IsAdmin && u.NormalizedUsername != "philipp").OrderBy(u => u.CreatedAt).FirstOrDefault();
        var anna = User("anna") ?? admin;
        var ben = User("ben") ?? admin;
        var pages = db.KbPages.AsNoTracking().Select(p => new { p.Id, p.Number, p.Title, p.Content }).ToList();
        var hosts = db.Hosts.AsNoTracking().Select(h => new { h.Id, h.Name }).ToList();
        var locations = db.Locations.AsNoTracking().Select(l => new { l.Id, l.Name }).ToList();
        var responsibilities = db.Responsibilities.AsNoTracking().Select(r => new { r.Id, r.Name }).ToList();
        Guid? PageId(string? title) => title is null ? null : pages.FirstOrDefault(p => p.Title == title)?.Id;

        ChecklistContent Content(Section[] sections, IReadOnlySet<string>? known = null) => ChecklistRules.Build(
            sections.Select(s => new ChecklistSectionRequest(null, s.Title, s.Help, s.Items.Select(i => new ChecklistItemRequest(null, i.Text, i.Help,
                PageId(i.HelpPage), i.Kind, i.Required, i.Na, i.Unit, i.Min, i.Max, i.Photo)).ToList())).ToList(), known ?? new HashSet<string>());

        var made = new List<string>();
        (ChecklistEntity Checklist, ChecklistRevisionEntity Revision) Add(string name, string summary, string description, UserEntity? owner, string color,
            ChecklistContent content, DateTime at)
        {
            var c = new ChecklistEntity
            {
                Id = Guid.NewGuid(), Name = name, NormalizedName = ChecklistService.Normalize(name), Summary = summary, Description = description,
                PlainText = Knowledge.MarkdownText.Read(description).PlainText, OwnerId = owner?.Id, Color = color, CreatedAt = at, CreatedBy = admin?.Id,
                CreatedByName = admin?.DisplayName ?? "PNMT", UpdatedAt = at, UpdatedBy = admin?.Id, UpdatedByName = admin?.DisplayName ?? "PNMT",
            };
            db.Checklists.Add(c);
            made.Add(name);
            return (c, Revise(c, content, at, admin));
        }
        ChecklistRevisionEntity Revise(ChecklistEntity c, ChecklistContent content, DateTime at, UserEntity? by)
        {
            var revision = new ChecklistRevisionEntity
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, Number = c.RevisionNumber + 1, Content = content.Write(), CreatedAt = at, CreatedBy = by?.Id,
                CreatedByName = by?.DisplayName ?? "PNMT",
            };
            db.ChecklistRevisions.Add(revision);
            c.CurrentRevisionId = revision.Id;
            c.RevisionNumber = revision.Number;
            c.UpdatedAt = at;
            c.UpdatedByName = revision.CreatedByName;
            return revision;
        }
        void Link(ChecklistEntity c, Guid? page = null, Guid? host = null, Guid? location = null, Guid? responsibility = null)
        {
            if (page is null && host is null && location is null && responsibility is null)
            {
                return;
            }
            db.ChecklistLinks.Add(new ChecklistLinkEntity
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, PageId = page, HostId = host, LocationId = location, ResponsibilityId = responsibility,
                CreatedAt = c.CreatedAt, CreatedBy = admin?.Id, CreatedByName = admin?.DisplayName ?? "PNMT",
            });
        }

        // Morning check: made 30 days ago, revised 10 days ago (the tickets' escalations reworded, the room's humidity added).
        var morningFirst = Content(Morning);
        var (morning, morningR1) = Add("Morning check", "The day's responsible, at the start of the working day",
            """
            Filled by **the day's responsible** at the start of the working day, due within the hour.

            Read the evening's handover note first: what was red then needn't be reported again.
            """, anna, "#2f8fd8", morningFirst, now.AddDays(-30));
        var revised = Morning.Select(s => s.Title switch
        {
            "Tickets" => s with { Items = [s.Items[0], new("Escalations answered or handed on")] },
            "Server room" => s with { Items = [s.Items[0], new("Humidity", ChecklistItemKind.Value, Required: false, Unit: "%", Min: 30, Max: 60), .. s.Items[1..]] },
            _ => s,
        }).ToArray();
        // The same keys for the same items, by position, as the editor keeps them.
        var morningSecond = Rekey(Content(revised, ChecklistRules.Keys([morningFirst])), morningFirst);
        var morningR2 = Revise(morning, morningSecond, now.AddDays(-10), anna);
        Link(morning, responsibility: responsibilities.FirstOrDefault(r => r.Name == "Backup")?.Id);
        Link(morning, page: PageId("Rack B4 layout"));

        var (evening, eveningR1) = Add("Evening check", "The day's responsible, an hour before the end of the working day",
            "Filled by **the day's responsible** an hour before the end of the working day. Its handover note opens the next morning's check.",
            ben, "#7a5af8", Content(Evening), now.AddDays(-30));

        var (weekly, weeklyR1) = Add("Server room weekly", "A walk through Cage B on Mondays",
            "Once a week, on Mondays: the climate, the UPS, the racks and the fire safety of **Cage B**.", ben, "#2e9d5b", Content(Weekly), now.AddDays(-21));
        Link(weekly, location: locations.FirstOrDefault(l => l.Name == "Cage B")?.Id);
        Link(weekly, host: hosts.FirstOrDefault(h => h.Name == "ups-01")?.Id);
        Link(weekly, page: PageId("Rack B4 layout"));

        var (onboarding, onboardingR1) = Add("Onboarding", "A new colleague's first day, when needed",
            "Started when someone joins. Whoever fills it hands over the laptop and walks them through the wiki and PNMT.", admin, "#d9a400",
            Content(Onboarding), now.AddDays(-14));

        // Imported from the Patch day checklist page (§4.3), as Import from a page does it.
        (ChecklistEntity Checklist, ChecklistRevisionEntity Revision)? patch = null;
        if (pages.FirstOrDefault(p => p.Title == "Patch day checklist") is { } patchPage && ChecklistImport.Read(patchPage.Content) is { Count: > 0 } imported)
        {
            patch = Add("Patch day checklist", "The second Tuesday of the month, in order", $"From [KB-{patchPage.Number} Patch day checklist](/pnmt-admin/kb/{patchPage.Number}).",
                anna, "#e5484d", ChecklistRules.Build(imported, new HashSet<string>()), now.AddDays(-45));
            Link(patch.Value.Checklist, page: patchPage.Id);
        }

        // --- runs when needed (§5) -----------------------------------------------------------------------------------------
        var runs = 0;
        void Run(ChecklistEntity c, ChecklistRevisionEntity revision, DateTime started, UserEntity? who, Func<ChecklistItem, (ChecklistItemOutcome? Outcome, string? Value, string? Comment)> fill,
            bool complete = true, string? handover = null, Guid? host = null, Guid? location = null)
        {
            var content = ChecklistContent.Read(revision.Content);
            var run = new ChecklistRunEntity
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, RevisionId = revision.Id, State = ChecklistRunState.InProgress, OpensAt = started,
                AssigneeUserId = who?.Id, AssigneeName = who?.DisplayName, StartedAt = started, StartedBy = who?.Id, StartedByName = who?.DisplayName,
                HostId = host, LocationId = location, CreatedAt = started, UpdatedAt = started,
            };
            var at = started;
            var problems = 0;
            foreach (var item in content.Items)
            {
                var (outcome, value, comment) = fill(item);
                if (outcome is null && value is null && comment is null)
                {
                    continue;
                }
                at = at.AddMinutes(2);
                problems += outcome == ChecklistItemOutcome.Problem ? 1 : 0;
                db.ChecklistRunItems.Add(new ChecklistRunItemEntity
                {
                    Id = Guid.NewGuid(), RunId = run.Id, ItemKey = item.Key, Outcome = outcome, Value = value, Comment = comment, ByUserId = who?.Id,
                    ByName = who?.DisplayName, At = at,
                });
            }
            if (complete)
            {
                run.State = problems > 0 ? ChecklistRunState.DoneWithProblems : ChecklistRunState.Done;
                run.CompletedAt = at.AddMinutes(1);
                run.CompletedBy = who?.Id;
                run.CompletedByName = who?.DisplayName;
                run.HandoverNote = handover;
            }
            run.UpdatedAt = at.AddMinutes(1);
            db.ChecklistRuns.Add(run);
            runs++;
        }
        (ChecklistItemOutcome?, string?, string?) Done(ChecklistItem i) => i.Kind switch
        {
            ChecklistItemKind.Value => (ChecklistItemOutcome.Done, i.Unit == "%" ? "44" : "22.5", null),
            ChecklistItemKind.Text => i.Required ? (ChecklistItemOutcome.Done, "NB-0412", null) : (null, null, null),
            _ => i.Required || i.NotApplicableAllowed ? (ChecklistItemOutcome.Done, null, null) : (null, null, null),
        };
        var today = now.Date;
        Run(morning, morningR1, today.AddDays(-12).AddHours(7), anna, Done);
        Run(morning, morningR2, today.AddDays(-2).AddHours(7), ben, Done, handover: "Quiet night. The offsite copy ran late but finished.");
        Run(morning, morningR2, today.AddDays(-1).AddHours(7), anna, i => i.Text switch
        {
            "Temperature" => (ChecklistItemOutcome.Problem, "28.5", "Air conditioning unit 2 off; Facilities called"),
            "Offsite copy done" => (ChecklistItemOutcome.NotApplicable, null, "Saturday: no offsite copy"),
            _ => Done(i),
        }, handover: "Cage B is warm (28.5 °C): Facilities come at 10:00. Keep an eye on the temperature sensors.");
        Run(evening, eveningR1, today.AddDays(-1).AddHours(16), ben, i => i.Text switch
        {
            "Tickets waiting for us" => (ChecklistItemOutcome.Done, "#4812 (printer), #4815 (VPN)", null),
            _ => Done(i),
        }, handover: "The AC in Cage B runs again since 11:30; 23 °C now. #4815 needs an answer in the morning.");
        Run(weekly, weeklyR1, today.AddDays(-7).AddHours(10), ben, i => i.Text switch
        {
            "Rack front" => (null, null, null),
            "Humidity" => (ChecklistItemOutcome.Done, "41", null),
            _ => Done(i),
        }, location: locations.FirstOrDefault(l => l.Name == "Cage B")?.Id);
        // Today's onboarding, in progress: its accounts done.
        var accounts = ChecklistContent.Read(onboardingR1.Content).Sections[0].Key;
        Run(onboarding, onboardingR1, today.AddHours(9), ben, i => i.SectionKey == accounts ? Done(i) : (null, null, null), complete: false);
        if (patch is { } p)
        {
            Run(p.Checklist, p.Revision, today.AddDays(-20).AddHours(17), anna, Done, handover: "All patched; app-05 needed a second reboot.");
        }
        db.SaveChanges();
        return $"Checklists: {string.Join(", ", made)}; {runs} runs when needed.";
    }

    /// <summary>A revision's keys made the first's where the item's place and text match it or the section is the same: the editor keeps them.</summary>
    private static ChecklistContent Rekey(ChecklistContent next, ChecklistContent before)
    {
        var sections = next.Sections.Select(s => before.Sections.FirstOrDefault(b => b.Title == s.Title) is { } b ? s with { Key = b.Key } : s).ToList();
        var sectionKeys = next.Sections.Zip(sections).ToDictionary(x => x.First.Key, x => x.Second.Key);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var items = next.Items.Select(i =>
        {
            var section = sectionKeys[i.SectionKey];
            var same = before.Items.FirstOrDefault(b => b.Text == i.Text && b.SectionKey == section)
                ?? (i.Text == "Escalations answered or handed on" ? before.Items.FirstOrDefault(b => b.Text == "Escalations answered") : null);
            var key = same is not null && used.Add(same.Key) ? same.Key : i.Key;
            return i with { Key = key, SectionKey = section };
        }).ToList();
        return new ChecklistContent(sections, items);
    }
}
