using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Checklists;

/// <summary>Checklists, revisions, assignments, runs and answers inserted directly (docs/checklists-plan.md §11), as the checklist core writes them.</summary>
internal static class ChecklistFixtures
{
    public static ChecklistSection Section(string key, string title) => new(key, title, null);

    public static ChecklistItem Check(string key, string section, string text, Guid? helpPage = null) =>
        new(key, section, text, null, helpPage, ChecklistItemKind.Check, true, false, null, null, null, ChecklistPhoto.None);

    public static ChecklistItem Value(string key, string section, string text, string unit, decimal? min, decimal? max) =>
        new(key, section, text, null, null, ChecklistItemKind.Value, true, false, unit, min, max, ChecklistPhoto.None);

    public static ChecklistItem Answer(string key, string section, string text) =>
        new(key, section, text, null, null, ChecklistItemKind.Text, false, false, null, null, null, ChecklistPhoto.None);

    public static string Content(IEnumerable<ChecklistSection> sections, params ChecklistItem[] items) => new ChecklistContent([.. sections], items).Write();

    /// <summary>A checklist with its revisions, the last one current.</summary>
    public static async Task<(ChecklistEntity Checklist, List<ChecklistRevisionEntity> Revisions)> ChecklistAsync(PnmtdDbContext db, string name,
        string? summary, params string[] contents)
    {
        var now = Clock.UtcNow;
        var c = new ChecklistEntity
        {
            Id = Guid.NewGuid(), Name = name, NormalizedName = ChecklistService.Normalize(name), Summary = summary, Description = "The **routine**.",
            PlainText = "The routine.", RevisionNumber = contents.Length, CreatedAt = now, CreatedByName = "test", UpdatedAt = now, UpdatedByName = "test",
        };
        db.Checklists.Add(c);
        var revisions = contents.Select((content, i) => new ChecklistRevisionEntity
        {
            Id = Guid.NewGuid(), ChecklistId = c.Id, Number = i + 1, Content = content, CreatedAt = now.AddDays(i - contents.Length), CreatedByName = "test",
        }).ToList();
        db.ChecklistRevisions.AddRange(revisions);
        c.CurrentRevisionId = revisions[^1].Id;
        await db.SaveChangesAsync();
        return (c, revisions);
    }

    public static ChecklistAssignmentEntity Assignment(Guid checklist, string name, bool enabled = true, DateTime? created = null) => new()
    {
        Id = Guid.NewGuid(), ChecklistId = checklist, Name = name, Enabled = enabled, Assignee = ChecklistAssignee.DayResponsible,
        Schedule = """{"kind":"WorkdayStart","offsetMinutes":0}""", DueAfterMinutes = 60, RemindBeforeMinutes = 15, EscalateAfterMinutes = 30,
        CreatedAt = created ?? Clock.UtcNow, UpdatedAt = Clock.UtcNow,
    };

    /// <summary>A run of an occurrence (or, without an assignment, one started when needed at <paramref name="opens"/>).</summary>
    public static ChecklistRunEntity Run(Guid checklist, Guid revision, Guid? assignment, DateOnly day, TimeOnly opens, ChecklistRunState state,
        bool late = false, string? assignee = "Anna Muster", string? completedBy = null, string? handover = null, string? key = null)
    {
        var at = Clock.ToUtc(day.ToDateTime(opens));
        var started = state is ChecklistRunState.Waiting or ChecklistRunState.Open or ChecklistRunState.Skipped ? (DateTime?)null : at.AddMinutes(5);
        var completed = state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems ? at.AddMinutes(late ? 90 : 30) : (DateTime?)null;
        return new ChecklistRunEntity
        {
            Id = Guid.NewGuid(), ChecklistId = checklist, RevisionId = revision, AssignmentId = assignment,
            OccurrenceDate = assignment is null ? null : day, OccurrenceKey = assignment is null ? null : key ?? day.ToString("yyyy-MM-dd"),
            OpensAt = assignment is null ? null : at, DueAt = assignment is null ? null : at.AddHours(1), WindowEndsAt = assignment is null ? null : at.AddHours(8),
            AssigneeName = assignee, AssigneeAs = assignee is null ? null : "responsible", State = state, StartedAt = started ?? (assignment is null ? at : null),
            StartedByName = started is null ? null : assignee, CompletedAt = completed, CompletedByName = completed is null ? null : completedBy ?? assignee,
            Late = late, HandoverNote = handover, CreatedAt = assignment is null ? at : at.AddDays(-1), UpdatedAt = at,
        };
    }

    public static ChecklistRunItemEntity Answered(Guid run, string key, ChecklistItemOutcome? outcome, string? value = null, string? comment = null,
        string by = "Anna Muster", Guid? byUser = null) => new()
    {
        Id = Guid.NewGuid(), RunId = run, ItemKey = key, Outcome = outcome, Value = value, Comment = comment, ByName = by, ByUserId = byUser, At = Clock.UtcNow,
    };
}
