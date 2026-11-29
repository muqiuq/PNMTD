using System.Net;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Tests.Api.V1;

namespace PNMTD.Tests.Checklists;

/// <summary>What the checklists' tests share: a checklist of every kind of item, made through the API, and their cleanup by id.</summary>
internal static class ChecklistTestData
{
    /// <summary>Monitoring (two checks, one allowing N/A) and Server room (a temperature 18–26 °C, an optional answer, a required photo).</summary>
    public static readonly object[] Sections =
    [
        new
        {
            title = "Monitoring",
            items = new object[]
            {
                new { text = "Dashboard all green" },
                new { text = "Night's alarms read", notApplicableAllowed = true },
            },
        },
        new
        {
            title = "Server room",
            help = "The key is in the cabinet.",
            items = new object[]
            {
                new { text = "Temperature", kind = "Value", unit = "°C", min = 18, max = 26 },
                new { text = "Tape label", kind = "Text", required = false },
                new { text = "Rack front", photo = "Required", required = false },
            },
        },
    ];

    public static async Task<ChecklistDetail> CreateAsync(HttpClient client, List<Guid> created, string? name = null, object? sections = null,
        string description = "")
    {
        using var response = await client.PostJsonAsync("/api/v1/checklists", new { name = name ?? V1.Unique("Morning check"), description, sections = sections ?? Sections });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        var c = await response.ReadAsync<ChecklistDetail>();
        created.Add(c.Id);
        return c;
    }

    /// <summary>The detail's sections and items as a save sends them back, changed by <paramref name="change"/>.</summary>
    public static List<ChecklistSectionRequest> Requests(ChecklistDetail c, Func<ChecklistItemView, ChecklistItemRequest?>? change = null) =>
        c.Sections.Select(s => new ChecklistSectionRequest(s.Key, s.Title, s.Help, s.Items
            .Select(i => change is null ? Request(i) : change(i))
            .OfType<ChecklistItemRequest>().ToList())).ToList();

    public static ChecklistItemRequest Request(ChecklistItemView i) =>
        new(i.Key, i.Text, i.Help, i.HelpPage?.Id, i.Kind, i.Required, i.NotApplicableAllowed, i.Unit, i.Min, i.Max, i.Photo);

    public static string Key(ChecklistDetail c, string text) => c.Sections.SelectMany(s => s.Items).Single(i => i.Text == text).Key;

    public static string Key(ChecklistRunDetail r, string text) => r.Sections.SelectMany(s => s.Items).Single(i => i.Text == text).Key;

    public static ChecklistRunItemView Item(ChecklistRunDetail r, string text) => r.Sections.SelectMany(s => s.Items).Single(i => i.Text == text);

    /// <summary>Runs first: they hold on to their revisions.</summary>
    public static async Task DeleteAsync(PnmtdDbContext db, IReadOnlyCollection<Guid> checklists)
    {
        var ids = checklists.ToList();
        await db.ChecklistRuns.Where(r => ids.Contains(r.ChecklistId)).ExecuteDeleteAsync();
        await db.Checklists.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
    }

    /// <summary>An assignment's run, as the scheduler makes it (step 3): for an occurrence, due at <paramref name="due"/>.</summary>
    public static async Task<Guid> ScheduledRunAsync(TestApp app, Guid checklistId, Guid? assignee, DateTime due, ChecklistRunState state = ChecklistRunState.Open)
    {
        await using var db = app.NewDb();
        var c = await db.Checklists.SingleAsync(x => x.Id == checklistId);
        var assignment = new ChecklistAssignmentEntity
        {
            Id = Guid.NewGuid(), ChecklistId = checklistId, Name = V1.Unique("Morning"), Assignee = ChecklistAssignee.Person, AssigneeId = assignee,
            Schedule = "{}", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        db.ChecklistAssignments.Add(assignment);
        var day = DateOnly.FromDateTime(PNMTD.Lib.Helper.Clock.ToLocal(due));
        var run = new ChecklistRunEntity
        {
            Id = Guid.NewGuid(), ChecklistId = checklistId, RevisionId = c.CurrentRevisionId!.Value, AssignmentId = assignment.Id, OccurrenceDate = day,
            OccurrenceKey = day.ToString("yyyy-MM-dd"), OpensAt = due.AddHours(-1), DueAt = due, WindowEndsAt = due.AddHours(8), AssigneeUserId = assignee,
            AssigneeName = assignee is null ? null : "test-viewer", State = state, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
        };
        db.ChecklistRuns.Add(run);
        await db.SaveChangesAsync();
        return run.Id;
    }
}
