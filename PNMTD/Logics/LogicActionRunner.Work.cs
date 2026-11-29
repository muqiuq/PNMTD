using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Checklists;
using PNMTD.Models.Db;
using PNMTD.Redmine;

namespace PNMTD.Logics;

public sealed partial class LogicActionRunner
{
    /// <summary>
    /// A run of a checklist (§4.3, U8) for whoever <see cref="LogicPeople"/> resolves (no contact detail needed), open, due in
    /// <see cref="LogicAction.DueMinutes"/>, for the sensor's host, through <see cref="ChecklistRunService.OpenForAsync"/>. With nobody
    /// available the run still starts, for nobody (anyone with <i>Checklists: Run</i> may fill it), and the outcome is Nobody. Skipped
    /// for a checklist gone or archived, or a who whose reference is gone.
    /// </summary>
    private async Task<LogicStepResult> ChecklistRunAsync(LogicActionContext c, LogicAction action, int index, CancellationToken ct)
    {
        if (action.ChecklistId is not { } checklistId)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Checklist: none chosen.");
        }
        var who = action.Who ?? new LogicWho();
        if (who.Kind == LogicWhoKind.Same)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Checklist: the same people is for Pushover and e-mail only.");
        }
        await using var db = await dbs.CreateDbContextAsync(ct);
        var checklist = await db.Checklists.AsNoTracking().Where(x => x.Id == checklistId).Select(x => x.Name).SingleOrDefaultAsync(ct);
        if (checklist is null)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Checklist: the checklist was removed.");
        }
        var chain = await people.ChainAsync(who, LogicActionKind.ChecklistRun, c.UtcNow, ct);
        if (chain.Missing is { } missing)
        {
            return Result(index, action, LogicStepOutcome.Skipped, $"Checklist: {missing}.");
        }
        var reach = LogicPeople.Reach(chain);
        var due = action.DueMinutes is { } minutes and > 0 ? c.UtcNow.AddMinutes(minutes) : (DateTime?)null;
        ChecklistRunFor @for;
        string forWhom;
        if (reach is null)
        {
            @for = new ChecklistRunFor(null, null, null, "nobody", due, c.Event.HostId, Named(c), Who(c));
            forWhom = $"for nobody: {LogicPeople.Nobody(chain)}";
        }
        else
        {
            var users = reach.People;
            var name = reach.Step.GroupId is not null ? reach.Step.GroupName ?? $"{users.Count} people"
                : users.Count == 1 ? users[0].Name : $"{users.Count} people";
            var plain = who.Kind == LogicWhoKind.Person && reach.Step.As == "person";
            @for = new ChecklistRunFor(users.Count == 1 ? users[0].Id : null, reach.Step.GroupId, name, plain ? null : reach.Step.As, due, c.Event.HostId,
                Named(c), Who(c));
            var passed = LogicPeople.Passed(chain, 0, reach.Index);
            forWhom = $"for {LogicPeople.Who(chain, reach.Step, users)}" + (passed.Count > 0 ? $" ({string.Join(", ", passed)})" : "");
        }
        ChecklistRunEntity run;
        await using (var scope = scopes.CreateAsyncScope())
        {
            try
            {
                run = await scope.ServiceProvider.GetRequiredService<ChecklistRunService>().OpenForAsync(checklistId, @for, ct);
            }
            catch (ApiException e) when (e.Status == StatusCodes.Status404NotFound || e.Code == ChecklistErrors.Archived)
            {
                return Result(index, action, LogicStepOutcome.Skipped, $"Checklist: {Clause(e.Message)}.");
            }
            catch (ApiException e)
            {
                return Result(index, action, LogicStepOutcome.Failed, $"Checklist: {Clause(e.Message)}.");
            }
        }
        var deliveries = reach?.People.Select(p => new LogicDelivery(p.Id, p.Name, "checklist", "", reach.Step.As, true)).ToList() ?? [];
        var dueText = action.DueMinutes is { } d and > 0 ? $", due in {d} min" : "";
        return Result(index, action, reach is null ? LogicStepOutcome.Nobody : LogicStepOutcome.Done, $"Checklist: {checklist}, {forWhom}{dueText}")
            with { ChecklistRunId = run.Id, Deliveries = deliveries };
    }

    /// <summary>
    /// A Redmine ticket (§4.3, U5, U11) through Redmine's one write queue (<see cref="RedmineWorker.CreateTicketAsync"/>): the project, the
    /// tracker, the subject and the text. Waited for up to <c>Redmine__WaitSeconds</c>: its number then, else Done as queued, without it.
    /// Failed when Redmine can't be written to, or refuses.
    /// </summary>
    private async Task<LogicStepResult> TicketAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        if (action.ProjectId is not { } project)
        {
            return Result(index, action, LogicStepOutcome.Failed, "Redmine: no project chosen.");
        }
        var o = redmineOptions.CurrentValue;
        if (!o.CanWrite)
        {
            return Result(index, action, LogicStepOutcome.Failed,
                o.Enabled ? "Redmine: PNMT may not write to Redmine (Redmine__WriteApiKey isn't set)." : "Redmine: Redmine isn't set up.");
        }
        var subject = Title(c, action, end, LogicTextTarget.Ticket, MaxTicketSubject);
        var text = Text(c, action, end, LogicTextTarget.Ticket, MaxTicketText);
        var named = Named(c);
        var ticket = redmine.CreateTicketAsync(project, action.TrackerId, subject, text, RedmineLane.Write, $"{named}: new ticket in project {project}", named);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var wait = Task.Delay(TimeSpan.FromSeconds(Math.Clamp(o.WaitSeconds, 1, 120)), waiting.Token);
        var first = await Task.WhenAny(ticket, wait);
        await waiting.CancelAsync();
        if (first != ticket)
        {
            ct.ThrowIfCancellationRequested();
            Observe(ticket, $"the ticket of {named}");
            return Result(index, action, LogicStepOutcome.Done, $"Redmine: \"{subject}\" queued for project {project}; its number isn't known yet.");
        }
        try
        {
            var id = await ticket;
            return Result(index, action, LogicStepOutcome.Done, id is { } n ? $"Redmine: ticket #{n} in project {project}" : $"Redmine: ticket created in project {project}")
                with { TicketId = id };
        }
        catch (RedmineException e)
        {
            return Result(index, action, LogicStepOutcome.Failed, $"Redmine: {Clause(e.Message)}.");
        }
    }
}
