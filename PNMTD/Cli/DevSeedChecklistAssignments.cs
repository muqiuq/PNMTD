using System.Globalization;
using PNMTD.Api.V1.Contracts;
using PNMTD.Checklists;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Cli;

/// <summary>
/// The seed's assignments and their runs (docs/checklists-plan.md §6.2, §8.3), after the checklists (DevSeedChecklists) and before the
/// boards, whose <i>Checklists today</i> shows them: <i>Morning</i> on the morning check and <i>Evening</i> on the evening check for the
/// day's responsible (the first admin, as DevSeedCookie plans them), <i>Weekly walk</i> on the server room's checklist for the first admin,
/// and the last 30 days' runs (done, late, done with problems, missed, skipped on closed days, with values and handover notes). Today's
/// morning run is open for the plan's responsible, so the dashboard line and <i>Today</i> show it. The sensors are the scheduler's, at the
/// app's first round.
/// </summary>
internal static class DevSeedChecklistAssignments
{
    private static readonly string[] Notes =
    [
        "web-03 restarted twice in the afternoon; keep an eye on its load.",
        "The backup of nas-01 is slow since the disk swap; Veeam support is on it (ticket #9).",
        "Nothing special. The printer on 2 is out of toner, ordered.",
        "Firewall update planned for Thursday 18:00, announced.",
        "Tape library reported a cleaning cartridge warning; replaced it.",
    ];

    public static string Seed(PnmtdDbContext db, DateTime now)
    {
        if (db.ChecklistAssignments.Any())
        {
            return "Checklist assignments exist already: left as they are.";
        }
        var admin = db.Users.Where(u => u.IsAdmin).OrderBy(u => u.Username).FirstOrDefault();
        if (admin is null)
        {
            return "No admin: no checklist assignments seeded.";
        }
        var checklists = db.Checklists.Where(c => c.ArchivedAt == null && c.CurrentRevisionId != null).OrderBy(c => c.Name).ToList();
        ChecklistEntity? Named(string word) => checklists.FirstOrDefault(c => c.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
        var morning = Named("morning") ?? checklists.FirstOrDefault();
        var evening = Named("evening") ?? morning;
        var walk = Named("server room") ?? Named("weekly") ?? morning;
        if (morning is null || evening is null || walk is null)
        {
            return "No checklists: no assignments seeded.";
        }
        var created = now.AddDays(-45);
        ChecklistAssignmentEntity Assignment(ChecklistEntity c, string name, ChecklistAssignee assignee, Guid? assigneeId, ChecklistSchedule schedule, int? due) =>
            new()
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, Name = name, Enabled = true, Assignee = assignee, AssigneeId = assigneeId, Schedule = schedule.ToJson(),
                DueAfterMinutes = due, RemindBeforeMinutes = 15, EscalateAfterMinutes = 30, AlertLevel = ChecklistAlertLevel.Warning, CreatedAt = created,
                UpdatedAt = created,
            };
        var morningAssignment = Assignment(morning, "Morning", ChecklistAssignee.DayResponsible, null, new ChecklistSchedule(ChecklistScheduleKind.WorkdayStart), 60);
        var eveningAssignment = Assignment(evening, "Evening", ChecklistAssignee.DayResponsible, null,
            new ChecklistSchedule(ChecklistScheduleKind.WorkdayEnd, ChecklistTimes.DefaultEndOffset), null);
        var walkAssignment = Assignment(walk, "Weekly walk", ChecklistAssignee.Person, admin.Id,
            new ChecklistSchedule(ChecklistScheduleKind.Weekly, 0, "10:00", [DayOfWeek.Monday]), 120);
        db.ChecklistAssignments.AddRange(morningAssignment, eveningAssignment, walkAssignment);

        // The plan: the first admin responsible on the working days of the last 30 (DevSeedCookie plans the next two weeks).
        var settings = Availability.AvailabilitySettings.Parse(db.AvailabilitySettings.Select(s => s.Json).FirstOrDefault());
        var calendar = settings.Calendar();
        var today = DateOnly.FromDateTime(Clock.ToLocal(now));
        for (var day = today.AddDays(-30); day < today; day = day.AddDays(1))
        {
            if (calendar.PeriodsOn(day).Count > 0 && !db.AvailabilityDays.Any(d => d.Date == day))
            {
                db.AvailabilityDays.Add(new AvailabilityDayEntity { Date = day, ResponsibleId = admin.Id, ChangedAt = now, ChangedBy = "seed" });
            }
        }

        var random = new Random(31);
        var runs = 0;
        var contents = db.ChecklistRevisions.Where(r => r.Id == morning.CurrentRevisionId || r.Id == evening.CurrentRevisionId || r.Id == walk.CurrentRevisionId)
            .ToDictionary(r => r.Id, r => ChecklistContent.Read(r.Content));
        void Run(ChecklistEntity c, ChecklistAssignmentEntity a, ChecklistOccurrence o, ChecklistRunState state, bool late, string? note, bool problem)
        {
            var run = new ChecklistRunEntity
            {
                Id = Guid.NewGuid(), ChecklistId = c.Id, RevisionId = c.CurrentRevisionId!.Value, AssignmentId = a.Id, OccurrenceDate = o.Date, OccurrenceKey = o.Key,
                OpensAt = o.OpensAt, DueAt = o.Closed ? null : o.DueAt, WindowEndsAt = o.Closed ? null : o.WindowEndsAt, State = state, Late = late,
                CreatedAt = o.OpensAt.AddDays(-1), UpdatedAt = o.WindowEndsAt, RemindersSent = state == ChecklistRunState.Missed || late ? 3 : 1,
            };
            if (o.Closed)
            {
                run.Reason = o.ClosedReason;
            }
            else
            {
                run.AssigneeUserId = admin.Id;
                run.AssigneeName = admin.DisplayName;
                run.AssigneeAs = a.Assignee == ChecklistAssignee.DayResponsible ? "responsible" : null;
            }
            if (state is ChecklistRunState.Done or ChecklistRunState.DoneWithProblems)
            {
                var started = o.OpensAt.AddMinutes(random.Next(2, 25));
                var completed = late ? o.DueAt.AddMinutes(random.Next(10, 90)) : started.AddMinutes(random.Next(5, 30));
                run.StartedAt = started;
                run.StartedBy = admin.Id;
                run.StartedByName = admin.DisplayName;
                run.CompletedAt = completed;
                run.CompletedBy = admin.Id;
                run.CompletedByName = admin.DisplayName;
                run.HandoverNote = note;
                // Every required item answered (a Value item with its number, a Text item with its answer); with a problem, the backups'.
                var items = (contents.GetValueOrDefault(c.CurrentRevisionId!.Value) ?? ChecklistContent.Empty).Items.Where(i => i.Required).ToList();
                var failed = Math.Max(0, items.FindIndex(i => i.Text.Contains("backup", StringComparison.OrdinalIgnoreCase)));
                for (var i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    var isProblem = problem && i == failed;
                    db.ChecklistRunItems.Add(new ChecklistRunItemEntity
                    {
                        Id = Guid.NewGuid(), RunId = run.Id, ItemKey = item.Key, Outcome = isProblem ? ChecklistItemOutcome.Problem : ChecklistItemOutcome.Done,
                        Value = Value(item, random), Comment = isProblem ? "nas-01's job failed: see the Veeam console" : null, ByUserId = admin.Id,
                        ByName = admin.DisplayName, At = started.AddMinutes(i + 1),
                    });
                }
            }
            db.ChecklistRuns.Add(run);
            runs++;
        }
        // Every state within the 30 days, whatever today is: the n-th working occurrence of each assignment decides.
        var counts = new Dictionary<Guid, int>();
        for (var day = today.AddDays(-30); day < today; day = day.AddDays(1))
        {
            foreach (var (c, a) in new[] { (morning, morningAssignment), (evening, eveningAssignment), (walk, walkAssignment) })
            {
                if (ChecklistTimes.On(ChecklistSchedule.Parse(a.Schedule), day, calendar, a.DueAfterMinutes, a.AlsoOnClosedDays,
                        d => settings.Holidays.FirstOrDefault(h => h.Date == d)?.Name) is not { } o)
                {
                    continue;
                }
                if (o.Closed)
                {
                    Run(c, a, o, ChecklistRunState.Skipped, false, null, false);
                    continue;
                }
                var n = counts[a.Id] = counts.GetValueOrDefault(a.Id) + 1;
                var roll = random.Next(100);
                var (state, late, problem) = n switch
                {
                    _ when n % 11 == 3 => (ChecklistRunState.Missed, false, false),
                    _ when n % 6 == 4 => (ChecklistRunState.DoneWithProblems, false, true),
                    _ when n % 7 == 2 => (ChecklistRunState.Done, true, false),
                    _ => (ChecklistRunState.Done, false, false),
                };
                var note = a == eveningAssignment && state != ChecklistRunState.Missed ? Notes[random.Next(Notes.Length)]
                    : a == morningAssignment && roll % 5 == 0 && state != ChecklistRunState.Missed ? "Morning was quiet; handed the backup question to storage." : null;
                Run(c, a, o, state, late, note, problem);
            }
        }

        // Today's morning run, open for the plan's responsible (or the first admin on a closed day), due within the next hours: the
        // dashboard line and Today show it.
        var dayEnd = Clock.ToUtc(today.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var dueToday = now.AddHours(3) < dayEnd ? now.AddHours(3) : dayEnd;
        var open = new ChecklistRunEntity
        {
            Id = Guid.NewGuid(), ChecklistId = morning.Id, RevisionId = morning.CurrentRevisionId!.Value, AssignmentId = morningAssignment.Id, OccurrenceDate = today,
            OccurrenceKey = ChecklistTimes.Key(today), OpensAt = now.AddMinutes(-10), DueAt = dueToday, WindowEndsAt = dueToday > dayEnd ? dueToday : dayEnd,
            State = ChecklistRunState.Open, AssigneeUserId = admin.Id, AssigneeName = admin.DisplayName, AssigneeAs = "responsible", CreatedAt = now.AddHours(-12),
            UpdatedAt = now.AddMinutes(-10), RemindersSent = 1,
        };
        db.ChecklistRuns.Add(open);
        runs++;
        Audit.AuditLog.Record(db, Audit.AuditEvents.ChecklistAssignmentCreated, $"{morning.Name}: assignment Morning created: the day's responsible, at the start of the working day",
            Audit.AuditWho.Cli, ChecklistAssignmentService.Target(morning));
        db.SaveChanges();
        return $"Seeded 3 checklist assignments and {runs} runs over the last 30 days, today's morning run open.";
    }

    /// <summary>A Value item's number within its range (one decimal), a Text item's answer; none for a check.</summary>
    private static string? Value(ChecklistItem item, Random random) => item.Kind switch
    {
        ChecklistItemKind.Value when item.Min is { } min && item.Max is { } max =>
            Math.Round(min + (max - min) * (decimal)(0.25 + random.NextDouble() / 2), 1).ToString(CultureInfo.InvariantCulture),
        ChecklistItemKind.Value => "1",
        ChecklistItemKind.Text => "Nothing to note",
        _ => null,
    };
}
