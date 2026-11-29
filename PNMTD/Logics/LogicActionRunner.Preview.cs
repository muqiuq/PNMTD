using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Boards;
using PNMTD.Cookie.Lounge;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

public sealed partial class LogicActionRunner
{
    /// <summary>
    /// The dry run (§8.3): what the action would do now, sending nothing: whether it can, and why not; a line that says what; the texts as
    /// they would go; who it would reach now; the boards. For end actions (<paramref name="end"/>) <i>the same people</i> are the people the
    /// run reaches.
    /// </summary>
    public async Task<LogicStepPreview> PreviewAsync(LogicActionContext context, LogicAction action, int index, bool end, CancellationToken ct)
    {
        try
        {
            return action.Kind switch
            {
                LogicActionKind.BoardMessage => await BoardPreviewAsync(context, action, index, end, ct),
                LogicActionKind.LoungeMessage or LogicActionKind.LoungeLine => await LoungePreviewAsync(context, action, index, end, ct),
                LogicActionKind.Pushover or LogicActionKind.Email => await PeoplePreviewAsync(context, action, index, end, ct),
                LogicActionKind.Address => AddressPreview(context, action, index, end),
                LogicActionKind.SensorEvent => await SensorEventPreviewAsync(context, action, index, end, ct),
                LogicActionKind.Acknowledge => await AcknowledgePreviewAsync(context, action, index, end, ct),
                LogicActionKind.ChecklistRun => await ChecklistPreviewAsync(context, action, index, ct),
                LogicActionKind.RedmineTicket => TicketPreview(context, action, index, end),
                _ => Preview(index, action, false, $"Unknown action {action.Kind}."),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "The dry run of logic action {Index} ({Kind}) failed", index, action.Kind);
            return Preview(index, action, false, $"{KindName(action.Kind)}: {e.Message}");
        }
    }

    private static LogicStepPreview Preview(int index, LogicAction action, bool possible, string summary, string? title = null, string? text = null,
        IReadOnlyList<LogicDelivery>? deliveries = null, IReadOnlyList<string>? boards = null) =>
        new(index, action.Kind, possible, LogicTexts.Cut(summary, MaxDetail), title, text, deliveries ?? [], boards ?? []);

    private async Task<LogicStepPreview> BoardPreviewAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BoardMessageService>();
        var boards = (await service.TargetsAsync(ct)).ToDictionary(b => b.Id);
        var title = Title(c, action, end, LogicTextTarget.Board, BoardMessageService.MaxTitle);
        var text = Text(c, action, end, LogicTextTarget.Board, BoardMessageService.MaxText);
        var seconds = Seconds(action, service.MaxSeconds, c.Test);
        var kind = action.BoardKind ?? BoardMessageKind.Alert;
        var ids = Targets(action, boards);
        if (ids.Count == 0)
        {
            return Preview(index, action, false, action.AllBoards ? "No board shows messages." : "No board chosen.", title, text);
        }
        var now = Clock.UtcNow;
        await using var db = await dbs.CreateDbContextAsync(ct);
        var open = await db.BoardMessages.AsNoTracking().Where(m => m.WithdrawnAt == null && m.EndsAt > now).Select(m => m.BoardIds).ToListAsync(ct);
        var names = new List<string>();
        var problems = new List<string>();
        foreach (var id in ids)
        {
            if (!boards.TryGetValue(id, out var board))
            {
                problems.Add("a board was deleted");
            }
            else if (!board.Enabled)
            {
                problems.Add($"{board.Name} is switched off");
            }
            else if (!board.ShowsMessages)
            {
                problems.Add($"{board.Name} doesn't show messages");
            }
            else if (open.Count(o => o.Contains(id)) >= BoardMessageService.MaxOpenPerBoard)
            {
                problems.Add($"{board.Name} has {BoardMessageService.MaxOpenPerBoard} open messages");
            }
            else
            {
                names.Add(board.Name);
            }
        }
        var summary = names.Count > 0 ? $"{kind} on {string.Join(", ", names)} for {BoardMessageService.Duration(seconds)}" : $"{kind} on no board";
        if (problems.Count > 0)
        {
            summary += $"; not on: {string.Join(", ", problems)}";
        }
        return Preview(index, action, problems.Count == 0, summary, title, text.Length == 0 ? null : text, boards: names);
    }

    private async Task<LogicStepPreview> LoungePreviewAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var closed = await lounge.ClosedAsync(ct);
        if (action.Kind == LogicActionKind.LoungeLine)
        {
            var line = Text(c, action, true, LogicTextTarget.Lounge, LoungeService.MaxMessageChars);
            return end
                ? Preview(index, action, closed is null, closed is null ? "A line under the lounge notice this run posted" : $"Skipped: {Clause(closed)}", text: line)
                : Preview(index, action, false, "A line under the lounge notice is an end action.");
        }
        var title = Title(c, action, end, LogicTextTarget.Lounge, MaxLoungeTitle);
        var text = Text(c, action, end, LogicTextTarget.Lounge, LoungeService.MaxMessageChars);
        var kind = action.BoardKind ?? BoardMessageKind.Information;
        var summary = closed is null
            ? $"{kind} notice in the lounge{(action.ForVoices ? ", the voices may take it up" : ", the voices leave it")}"
            : $"Skipped: {Clause(closed)}";
        return Preview(index, action, closed is null, summary, title, text);
    }

    private async Task<LogicStepPreview> PeoplePreviewAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var channel = Channel(action);
        var title = Title(c, action, end, LogicTextTarget.Person, MaxPushTitle);
        var text = Text(c, action, end, LogicTextTarget.Person, action.Kind == LogicActionKind.Pushover ? MaxPushText : MaxMailText);
        var who = action.Who ?? new LogicWho();
        if (who.Kind == LogicWhoKind.Same)
        {
            return end
                ? Preview(index, action, true, $"{channel}: the people the run reaches", title, text)
                : Preview(index, action, false, $"{channel}: the same people is for end actions only.", title, text);
        }
        var chain = await people.ChainAsync(who, action.Kind, c.UtcNow, ct);
        if (chain.Missing is { } missing)
        {
            return Preview(index, action, false, $"{channel}: {missing}.", title, text);
        }
        var reach = LogicPeople.Reach(chain);
        if (reach is null)
        {
            return Preview(index, action, false, $"{channel}: nobody: {LogicPeople.Nobody(chain)}", title, text);
        }
        var passed = LogicPeople.Passed(chain, 0, reach.Index);
        var named = reach.Step.GroupId is not null ? $"{reach.Step.GroupName ?? "a group"}: {LogicPeople.Names(reach.People)}" : LogicPeople.Names(reach.People);
        var label = LogicPeople.Label(who, reach.Step);
        var summary = passed.Count > 0 ? $"{channel}: {named} ({label}: {string.Join(", ", passed)})"
            : who.Kind == LogicWhoKind.Person && reach.Step.As == "person" ? $"{channel}: {named}" : $"{channel}: {named} ({label})";
        var deliveries = reach.People.Select(p => new LogicDelivery(p.Id, p.Name, LogicPeople.ChannelName(action.Kind)!, LogicPeople.Shown(p.Recipient!),
            reach.Step.As, true)).ToList();
        return Preview(index, action, true, summary, title, text, deliveries);
    }

    private LogicStepPreview AddressPreview(LogicActionContext c, LogicAction action, int index, bool end)
    {
        var address = action.Address?.Trim();
        var title = Title(c, action, end, LogicTextTarget.Person, MaxPushTitle);
        var text = Text(c, action, end, LogicTextTarget.Person, MaxMailText);
        if (NotificationProviders.Match(address) is not { } provider)
        {
            return Preview(index, action, false, "Address: it matches no provider.", title, text);
        }
        var shown = LogicPeople.Shown(address!);
        return Preview(index, action, true, $"Address: {shown} ({provider})", title, text, [new LogicDelivery(null, "", provider, shown, null, true)]);
    }

    private async Task<LogicStepPreview> SensorEventPreviewAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var message = Text(c, action, end, LogicTextTarget.SensorEvent, MaxEventMessage);
        if (c.Test)
        {
            message = LogicTexts.Cut(TestPrefix + message, MaxEventMessage);
        }
        if (action.SensorId is not { } sensorId || action.Code is not { } code)
        {
            return Preview(index, action, false, "Event: no sensor or code chosen.", text: message);
        }
        await using var db = await dbs.CreateDbContextAsync(ct);
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == sensorId).Select(s => new { s.Name, s.Type, Host = s.Parent.Name }).SingleOrDefaultAsync(ct);
        if (sensor is null)
        {
            return Preview(index, action, false, "Event: the sensor was removed.", text: message);
        }
        if (sensor.Type != SensorType.SIMPLE)
        {
            return Preview(index, action, false, $"Event: {sensor.Host} / {sensor.Name} isn't a Simple sensor.", text: message);
        }
        var through = action.PassThrough && !c.Test ? ", passed through to logic" : "";
        return Preview(index, action, true, $"Event: {code} ({LogicTexts.State(code)}) on {sensor.Host} / {sensor.Name}{through}", text: message);
    }

    private async Task<LogicStepPreview> AcknowledgePreviewAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var sensorId = c.Event.SensorId;
        await using var db = await dbs.CreateDbContextAsync(ct);
        var sensor = await db.Sensors.AsNoTracking().Where(s => s.Id == sensorId)
            .Select(s => new { s.Name, s.Type, s.Acknowledgeable, s.AcknowledgeCode, s.AcknowledgeMessage, Host = s.Parent.Name }).SingleOrDefaultAsync(ct);
        if (sensor is null)
        {
            return Preview(index, action, false, "Acknowledge: the sensor was removed.");
        }
        var name = $"{sensor.Host} / {sensor.Name}";
        var note = Note(c, action);
        if (sensor.Acknowledgeable && (sensor.Type.CanAcknowledge() || sensor.Type.AcknowledgeableAsMade()))
        {
            var message = $"{sensor.AcknowledgeMessage} by {Named(c)}" + (note is null ? "" : $": {note}");
            var last = await db.Events.AsNoTracking().Where(e => e.SensorId == sensorId).OrderByDescending(e => e.Created).Select(e => (int?)e.Code).FirstOrDefaultAsync(ct);
            // A dry run on a sample judges the sample's code: the sensor itself may be OK by now.
            var code = c.Event.EventId is null ? c.Event.Code : last;
            return code is { } was && !StatusCodeRules.IsSuccess(was)
                ? Preview(index, action, true, $"Acknowledge: {name} with {sensor.AcknowledgeCode}", text: message)
                : Preview(index, action, false, $"Acknowledge: {name} is OK, there would be nothing to acknowledge.", text: message);
        }
        if (alarms.Writes(sensor.Type))
        {
            var open = await Alarms.SensorAlarmService.OpenCountAsync(db, sensorId, ct);
            return open > 0
                ? Preview(index, action, true, $"Acknowledge: {name}, {(open == 1 ? "its open alarm" : $"its {open} open alarms")}", text: note)
                : Preview(index, action, false, $"Acknowledge: {name} has no open alarm.", text: note);
        }
        return Preview(index, action, false, $"Acknowledge: {name} can't be acknowledged.");
    }

    private async Task<LogicStepPreview> ChecklistPreviewAsync(LogicActionContext c, LogicAction action, int index, CancellationToken ct)
    {
        if (action.ChecklistId is not { } checklistId)
        {
            return Preview(index, action, false, "Checklist: none chosen.");
        }
        await using var db = await dbs.CreateDbContextAsync(ct);
        var checklist = await db.Checklists.AsNoTracking().Where(x => x.Id == checklistId).Select(x => new { x.Name, x.ArchivedAt, x.CurrentRevisionId })
            .SingleOrDefaultAsync(ct);
        if (checklist is null)
        {
            return Preview(index, action, false, "Checklist: the checklist was removed.");
        }
        if (checklist.ArchivedAt is not null || checklist.CurrentRevisionId is null)
        {
            return Preview(index, action, false, $"Checklist: {checklist.Name} is {(checklist.ArchivedAt is not null ? "archived" : "empty")}.");
        }
        var who = action.Who ?? new LogicWho();
        if (who.Kind == LogicWhoKind.Same)
        {
            return Preview(index, action, false, "Checklist: the same people is for Pushover and e-mail only.");
        }
        var chain = await people.ChainAsync(who, LogicActionKind.ChecklistRun, c.UtcNow, ct);
        if (chain.Missing is { } missing)
        {
            return Preview(index, action, false, $"Checklist: {missing}.");
        }
        var reach = LogicPeople.Reach(chain);
        var due = action.DueMinutes is { } d and > 0 ? $", due in {d} min" : "";
        if (reach is null)
        {
            return Preview(index, action, false, $"Checklist: a run of {checklist.Name} for nobody ({LogicPeople.Nobody(chain)}){due}");
        }
        var deliveries = reach.People.Select(p => new LogicDelivery(p.Id, p.Name, "checklist", "", reach.Step.As, true)).ToList();
        return Preview(index, action, true, $"Checklist: a run of {checklist.Name} for {LogicPeople.Who(chain, reach.Step, reach.People)}{due}",
            deliveries: deliveries);
    }

    private LogicStepPreview TicketPreview(LogicActionContext c, LogicAction action, int index, bool end)
    {
        var subject = Title(c, action, end, LogicTextTarget.Ticket, MaxTicketSubject);
        var text = Text(c, action, end, LogicTextTarget.Ticket, MaxTicketText);
        var o = redmineOptions.CurrentValue;
        if (action.ProjectId is not { } project)
        {
            return Preview(index, action, false, "Redmine: no project chosen.", subject, text);
        }
        if (!o.CanWrite)
        {
            return Preview(index, action, false, o.Enabled ? "Redmine: PNMT may not write to Redmine." : "Redmine: Redmine isn't set up.", subject, text);
        }
        return Preview(index, action, true, $"Redmine: a ticket in project {project}{(action.TrackerId is { } t ? $", tracker {t}" : "")}", subject, text);
    }
}
