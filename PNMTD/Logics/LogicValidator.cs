using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Boards;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

/// <summary>The limits a definition is checked against: actions per logic (end actions included) and a board message's longest time.</summary>
public sealed record LogicLimits(int MaxActions, int MaxBoardSeconds)
{
    public static readonly LogicLimits Default = new(10, 1440 * 60);
}

/// <summary>A request as the validator passed it: the name trimmed, its normalized form, the description, and the definition normalized.</summary>
public sealed record LogicFields(string Name, string NormalizedName, string? Description, bool Enabled, LogicMode Mode, LogicDefinition Definition);

/// <summary>
/// Checks a logic before it is saved (docs/logic-plan.md §4, §8.2, §9.1): the name and description, the definition part by part (the trigger,
/// the conditions, each action's fields for its kind and its place, the timing by mode, the texts' placeholders), that every object it names
/// exists, and that the person saving it holds each action's right. Field errors are one 400 <c>validation_failed</c> with the JSON paths
/// (<c>definition.actions[0].boardIds</c>); a missing right is 403 <c>action_right</c>, naming the action. The structural part needs no
/// database (<see cref="CheckDefinition"/>), so the test and the task can use it too.
/// </summary>
public sealed class LogicValidator(PnmtdDbContext db, BoardMessageService boards, Microsoft.Extensions.Options.IOptionsMonitor<LogicOptions> options)
{
    public const int MaxName = 100;
    public const int MaxDescription = 1000;
    public const int MaxTitle = 200;
    public const int MaxText = 2000;
    public const int MaxMessageFilter = 500;
    public const int MaxConditions = 20;
    public const int MaxIds = 1000;
    public const int MaxBoards = 50;
    public const int MaxWaitMinutes = 240;
    public const int MaxCooldownMinutes = 10_080;
    public const int MaxWithinMinutes = 10_080;
    public const int MinEscalateMinutes = 5;
    public const int MaxEscalateMinutes = 240;
    public const int MaxDueMinutes = 1440;
    public const int MaxAddress = 500;

    /// <summary>The regular expression's timeout (§4.1), as the mail rules have it.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public LogicLimits Limits => new(Math.Clamp(options.CurrentValue.MaxActions, 1, 100), boards.MaxSeconds);

    /// <summary>
    /// The whole request (§8.2): 400 with every field's error (the definition and its references), then 403 <c>action_right</c> for an action
    /// whose right <paramref name="actor"/> lacks. The name's uniqueness and the cycle check are the service's, under its lock.
    /// </summary>
    public async Task<LogicFields> ValidateAsync(LogicRequest request, LogicActor actor, CancellationToken ct)
    {
        var name = Clean(request.Name)?.Trim() ?? "";
        var description = Clean(request.Description)?.Trim() is { Length: > 0 } d ? d : null;
        var definition = Normalize(request.Definition);
        var v = new ApiValidator()
            .Check(name.Length is >= 1 and <= MaxName, "name", $"1 to {MaxName} characters.")
            .Check(!name.Contains('\n') && !name.Contains('\r'), "name", "One line.")
            .Check(description is null || description.Length <= MaxDescription, "description", $"At most {MaxDescription} characters.")
            .Check(Enum.IsDefined(request.Mode), "mode", "While it lasts or each time.");
        CheckDefinition(v, request.Mode, definition, Limits);
        await CheckReferencesAsync(v, definition, ct);
        v.ThrowIfInvalid();
        CheckRights(definition, actor.Rights);
        return new LogicFields(name, Normalized(name), description, request.Enabled, request.Mode, definition);
    }

    /// <summary>A name compared regardless of case (<see cref="LogicEntity.NormalizedName"/>).</summary>
    public static string Normalized(string name) => name.Trim().ToUpperInvariant();

    // --- Normalizing ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A definition as it is stored: no null lists or parts (JSON may send <c>null</c> for any of them), texts without NUL (PostgreSQL's jsonb
    /// can't hold one), empty texts as none, the codes and addresses trimmed.
    /// </summary>
    public static LogicDefinition Normalize(LogicDefinition? definition)
    {
        var d = definition ?? new LogicDefinition();
        var trigger = d.Trigger ?? new LogicTrigger();
        var scope = trigger.Scope ?? new LogicScope();
        return d with
        {
            Trigger = trigger with
            {
                Scope = scope with
                {
                    SensorIds = [.. (scope.SensorIds ?? []).Distinct()],
                    HostIds = [.. (scope.HostIds ?? []).Distinct()],
                    ExcludeSensorIds = [.. (scope.ExcludeSensorIds ?? []).Distinct()],
                },
                Codes = Optional(trigger.Codes),
                Message = trigger.Message is { } m ? m with { Text = Clean(m.Text) ?? "" } : null,
            },
            Conditions = [.. (d.Conditions ?? []).Select(c => c ?? new LogicCondition()).Select(c => c with { From = Optional(c.From), To = Optional(c.To) })],
            Actions = [.. (d.Actions ?? []).Select(Normalize)],
            EndActions = [.. (d.EndActions ?? []).Select(Normalize)],
        };
    }

    private static LogicAction Normalize(LogicAction? action)
    {
        var a = action ?? new LogicAction();
        return a with
        {
            Title = Optional(a.Title, trim: false),
            Text = Optional(a.Text, trim: false),
            BoardIds = [.. (a.BoardIds ?? []).Distinct()],
            Address = Optional(a.Address),
        };
    }

    private static string? Clean(string? text) => text?.Replace("\0", "");

    private static string? Optional(string? text, bool trim = true) =>
        string.IsNullOrWhiteSpace(text) ? null : trim ? Clean(text)!.Trim() : Clean(text);

    // --- The definition --------------------------------------------------------------------------------------------------------------

    /// <summary>The definition's structure (§4), into <paramref name="v"/>: everything that needs no database. Expects a normalized definition.</summary>
    public static void CheckDefinition(ApiValidator v, LogicMode mode, LogicDefinition d, LogicLimits limits)
    {
        v.Check(d.V == 1, "definition.v", "Version 1.");
        CheckTrigger(v, d.Trigger);
        v.Check(d.Conditions.Count <= MaxConditions, "definition.conditions", $"At most {MaxConditions} conditions.");
        for (var i = 0; i < d.Conditions.Count; i++)
        {
            CheckCondition(v, d.Conditions[i], $"definition.conditions[{i}]");
        }
        var whileItLasts = mode == LogicMode.WhileItLasts;
        if (d.WaitMinutes is { } wait)
        {
            v.Check(whileItLasts, "definition.waitMinutes", "Waiting is for while it lasts.");
            v.Check(wait is >= 1 and <= MaxWaitMinutes, "definition.waitMinutes", $"1 to {MaxWaitMinutes} minutes.");
        }
        v.Check(d.CooldownMinutes is >= 0 and <= MaxCooldownMinutes, "definition.cooldownMinutes", $"0 to {MaxCooldownMinutes} minutes.");
        v.Check(!whileItLasts || d.CooldownMinutes == 0, "definition.cooldownMinutes", "A cooldown is for each time: while it lasts acts once anyway.");
        v.Check(whileItLasts || d.EndActions.Count == 0, "definition.endActions", "When it's over is for while it lasts.");
        v.Check(d.Actions.Count >= 1, "definition.actions", "At least one action.");
        v.Check(d.Actions.Count + d.EndActions.Count <= limits.MaxActions, "definition.actions",
            $"At most {limits.MaxActions} actions, those when it's over included.");
        var reachesPeople = d.Actions.Any(a => a.Kind is LogicActionKind.Pushover or LogicActionKind.Email);
        var lounge = d.Actions.Any(a => a.Kind == LogicActionKind.LoungeMessage);
        for (var i = 0; i < d.Actions.Count; i++)
        {
            CheckAction(v, d.Actions[i], $"definition.actions[{i}]", end: false, whileItLasts, limits, reachesPeople, lounge);
        }
        for (var i = 0; i < d.EndActions.Count; i++)
        {
            CheckAction(v, d.EndActions[i], $"definition.endActions[{i}]", end: true, whileItLasts, limits, reachesPeople, lounge);
        }
    }

    private static void CheckTrigger(ApiValidator v, LogicTrigger t)
    {
        var scope = t.Scope;
        v.Check(scope.Everything || scope.SensorIds.Count > 0 || scope.HostIds.Count > 0, "definition.trigger.scope", "Which sensors: some sensors, the sensors of hosts, or every sensor.");
        v.Check(scope.SensorIds.Count <= MaxIds, "definition.trigger.scope.sensorIds", $"At most {MaxIds} sensors.");
        v.Check(scope.HostIds.Count <= MaxIds, "definition.trigger.scope.hostIds", $"At most {MaxIds} hosts.");
        v.Check(scope.ExcludeSensorIds.Count <= MaxIds, "definition.trigger.scope.excludeSensorIds", $"At most {MaxIds} sensors.");
        Blanks(v, scope.SensorIds, "definition.trigger.scope.sensorIds", "Pick the sensor.");
        Blanks(v, scope.HostIds, "definition.trigger.scope.hostIds", "Pick the host.");
        Blanks(v, scope.ExcludeSensorIds, "definition.trigger.scope.excludeSensorIds", "Pick the sensor.");
        v.Check(scope.ImportanceAtLeast is not { } importance || Enum.IsDefined(importance), "definition.trigger.scope.importanceAtLeast", "An importance.");
        if (LogicCodes.HasList(t.Codes))
        {
            if (!LogicCodes.TryParse(t.Codes, out _, out var error))
            {
                v.Add("definition.trigger.codes", error!);
            }
        }
        else
        {
            v.Check(Enum.IsDefined(t.CodeKind), "definition.trigger.codeKind", "Any, OK, warning, failure or not OK.");
        }
        v.Check(Enum.IsDefined(t.Change), "definition.trigger.change", "When it starts, or every event.");
        v.Check(Enum.IsDefined(t.Notified), "definition.trigger.notified", "Whatever the notification rules did, none reached anybody, or one reached somebody.");
        if (t.Message is { } message)
        {
            v.Check(Enum.IsDefined(message.Mode), "definition.trigger.message.mode", "Contains or matches.");
            var text = message.Text;
            v.Check(text.Trim().Length > 0, "definition.trigger.message.text", "The text, or no message filter.");
            v.Check(text.Length <= MaxMessageFilter, "definition.trigger.message.text", $"At most {MaxMessageFilter} characters.");
            if (message.Mode == LogicMessageMode.Matches && text.Trim().Length > 0 && RegexError(text) is { } error)
            {
                v.Add("definition.trigger.message.text", $"Not a regular expression: {error}");
            }
        }
    }

    /// <summary>Why <paramref name="pattern"/> isn't a regular expression, or null when it compiles.</summary>
    public static string? RegexError(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }
    }

    private static void CheckCondition(ApiValidator v, LogicCondition c, string at)
    {
        if (!Enum.IsDefined(c.Kind))
        {
            v.Add($"{at}.kind", "Time, another sensor, how often or how many at once.");
            return;
        }
        switch (c.Kind)
        {
            case LogicConditionKind.Time:
                if (c.When is not { } when || !Enum.IsDefined(when))
                {
                    v.Add($"{at}.when", "In working hours, outside them, on a working day, on a closed day, or these weekdays and times.");
                    break;
                }
                if (when == LogicTimeWhen.Window)
                {
                    var from = Time(c.From);
                    var to = Time(c.To);
                    v.Check(from is not null, $"{at}.from", "A time, HH:mm.");
                    v.Check(to is not null, $"{at}.to", "A time, HH:mm.");
                    v.Check(from is null || to is null || from != to, $"{at}.to", "Another time than from (before from goes over midnight).");
                    v.Check(c.Weekdays is null || c.Weekdays.All(Enum.IsDefined), $"{at}.weekdays", "Weekdays.");
                }
                break;
            case LogicConditionKind.Sensor:
                v.Check(c.SensorId is not null, $"{at}.sensorId", "Which sensor.");
                v.Check(c.SensorId != Guid.Empty, $"{at}.sensorId", "Pick the sensor.");
                v.Check(c.State is { } state && Enum.IsDefined(state), $"{at}.state", "OK, warning, failure or not OK.");
                break;
            case LogicConditionKind.HowOften:
                v.Check(c.Count is >= 1 and <= 1000, $"{at}.count", "1 to 1000 times.");
                v.Check(c.WithinMinutes is >= 1 and <= MaxWithinMinutes, $"{at}.withinMinutes", $"1 to {MaxWithinMinutes} minutes.");
                break;
            case LogicConditionKind.HowMany:
                v.Check(c.AtLeast is >= 1 and <= MaxIds, $"{at}.atLeast", $"1 to {MaxIds} sensors.");
                v.Check(c.State is LogicSensorState.NotOk or LogicSensorState.Failure, $"{at}.state", "Not OK or failure.");
                break;
        }
    }

    private static TimeOnly? Time(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private static readonly LogicActionKind[] EndKinds =
        [LogicActionKind.Pushover, LogicActionKind.Email, LogicActionKind.Address, LogicActionKind.SensorEvent, LogicActionKind.LoungeLine];

    private static void CheckAction(ApiValidator v, LogicAction a, string at, bool end, bool whileItLasts, LogicLimits limits, bool reachesPeople,
        bool lounge)
    {
        if (!Enum.IsDefined(a.Kind))
        {
            v.Add($"{at}.kind", "Not an action.");
            return;
        }
        if (end && !EndKinds.Contains(a.Kind))
        {
            v.Add($"{at}.kind", "When it's over: Pushover, e-mail, an address, an event on a sensor, or a line under the lounge message.");
            return;
        }
        if (!end && a.Kind == LogicActionKind.LoungeLine)
        {
            v.Add($"{at}.kind", "A line under the lounge message is for when it's over.");
            return;
        }
        CheckTexts(v, a, at);
        if (LogicReferences.HasWho(a.Kind))
        {
            CheckWho(v, a.Who, $"{at}.who", end, a.Kind == LogicActionKind.ChecklistRun ? true : reachesPeople);
        }
        switch (a.Kind)
        {
            case LogicActionKind.BoardMessage:
                v.Check(a.AllBoards || a.BoardIds.Count > 0, $"{at}.boardIds", "One or more boards, or all boards that show messages.");
                v.Check(a.BoardIds.Count <= MaxBoards, $"{at}.boardIds", $"At most {MaxBoards} boards.");
                Blanks(v, a.BoardIds, $"{at}.boardIds", "Pick the board.");
                v.Check(a.BoardKind is { } kind && Enum.IsDefined(kind), $"{at}.boardKind", "Alert, warning, maintenance, information or success.");
                v.Check(a.Seconds is { } seconds && seconds >= BoardMessageService.MinSeconds && seconds <= limits.MaxBoardSeconds, $"{at}.seconds",
                    $"{BoardMessageService.MinSeconds} to {limits.MaxBoardSeconds} seconds.");
                break;
            case LogicActionKind.LoungeMessage:
                v.Check(a.BoardKind is { } notice && Enum.IsDefined(notice), $"{at}.boardKind", "Alert, warning, maintenance, information or success.");
                break;
            case LogicActionKind.Pushover:
                v.Check(Enum.IsDefined(a.Priority), $"{at}.priority", "By the sensor's importance, low, normal, high or emergency.");
                break;
            case LogicActionKind.Address:
                v.Check(a.Address is { Length: <= MaxAddress } address && NotificationProviders.Match(address) is not null, $"{at}.address",
                    "A Pushover address (pushover://…), an e-mail address or an http(s):// URL.");
                break;
            case LogicActionKind.SensorEvent:
                v.Check(a.SensorId is not null, $"{at}.sensorId", "Which Simple sensor.");
                v.Check(a.SensorId != Guid.Empty, $"{at}.sensorId", "Pick the sensor.");
                v.Check(a.Code is >= 0 and <= LogicCodes.Max, $"{at}.code", $"A code from 0 to {LogicCodes.Max}.");
                break;
            case LogicActionKind.ChecklistRun:
                v.Check(a.ChecklistId is not null, $"{at}.checklistId", "Which checklist.");
                v.Check(a.ChecklistId != Guid.Empty, $"{at}.checklistId", "Pick the checklist.");
                v.Check(a.DueMinutes is null or (>= 1 and <= MaxDueMinutes), $"{at}.dueMinutes", $"1 to {MaxDueMinutes} minutes.");
                break;
            case LogicActionKind.RedmineTicket:
                v.Check(a.ProjectId is > 0, $"{at}.projectId", "Which Redmine project.");
                v.Check(a.TrackerId is > 0, $"{at}.trackerId", "Which tracker.");
                break;
            case LogicActionKind.LoungeLine:
                v.Check(lounge, $"{at}.kind", "A line under the lounge message needs a lounge message in Then.");
                break;
        }
        if (a.EscalateEveryMinutes is { } every)
        {
            v.Check(!end && whileItLasts && a.Kind is LogicActionKind.Pushover or LogicActionKind.Email, $"{at}.escalateEveryMinutes",
                "Escalating is for Pushover and e-mail in Then, while it lasts.");
            v.Check(every is >= MinEscalateMinutes and <= MaxEscalateMinutes, $"{at}.escalateEveryMinutes",
                $"Every {MinEscalateMinutes} to {MaxEscalateMinutes} minutes.");
        }
    }

    private static void CheckTexts(ApiValidator v, LogicAction a, string at)
    {
        if (a.Title is { } title)
        {
            v.Check(title.Length <= MaxTitle, $"{at}.title", $"At most {MaxTitle} characters.");
            v.Check(!title.Contains('\n') && !title.Contains('\r'), $"{at}.title", "One line.");
            Placeholders(v, title, $"{at}.title");
        }
        if (a.Text is { } text)
        {
            v.Check(text.Length <= MaxText, $"{at}.text", $"At most {MaxText} characters.");
            Placeholders(v, text, $"{at}.text");
        }
    }

    private static void Placeholders(ApiValidator v, string template, string field)
    {
        foreach (var unknown in LogicTexts.Unknown(template))
        {
            v.Add(field, $"No placeholder {{{unknown}}}. These are: {string.Join(", ", LogicTexts.Placeholders.Select(p => "{" + p + "}"))}.");
        }
    }

    private static void CheckWho(ApiValidator v, LogicWho? who, string at, bool end, bool reachesPeople)
    {
        if (who is null)
        {
            v.Add(at, "Whom: the day's responsible, a responsibility, a person or a group.");
            return;
        }
        if (!Enum.IsDefined(who.Kind))
        {
            v.Add($"{at}.kind", "The day's responsible, a responsibility, a person or a group.");
            return;
        }
        if (who.Kind == LogicWhoKind.Same)
        {
            v.Check(end, $"{at}.kind", "The same people is for when it's over.");
            v.Check(!end || reachesPeople, $"{at}.kind", "The same people: Then has no Pushover or e-mail that reaches anybody.");
            return;
        }
        if (who.Kind is LogicWhoKind.Responsibility or LogicWhoKind.Person or LogicWhoKind.Group)
        {
            var what = who.Kind switch { LogicWhoKind.Responsibility => "responsibility", LogicWhoKind.Person => "person", _ => "group" };
            v.Check(who.Id is not null, $"{at}.id", $"Which {what}.");
            v.Check(who.Id != Guid.Empty, $"{at}.id", $"Pick the {what}.");
        }
        v.Check(who.StandInUserId is null || who.StandInGroupId is null, at, "One stand-in: a person or a group.");
        v.Check(who.Fallbacks || (who.StandInUserId is null && who.StandInGroupId is null), at, "A stand-in needs fallbacks on: off reaches the first one only.");
        v.Check(who.StandInUserId != Guid.Empty, $"{at}.standInUserId", "Pick the stand-in.");
        v.Check(who.StandInGroupId != Guid.Empty, $"{at}.standInGroupId", "Pick the stand-in.");
        v.Check(Enum.IsDefined(who.Hours), $"{at}.hours", "Any time, or working hours only.");
        v.Check(Enum.IsDefined(who.IfNobody), $"{at}.ifNobody", "Warn, fail or nothing.");
    }

    private static void Blanks(ApiValidator v, IReadOnlyList<Guid> ids, string field, string message) =>
        v.Check(!ids.Contains(Guid.Empty), field, message);

    // --- References ------------------------------------------------------------------------------------------------------------------

    /// <summary>That every object the definition names exists (§8.2): an active user, a checklist not archived, a Simple sensor to write to.</summary>
    public async Task CheckReferencesAsync(ApiValidator v, LogicDefinition d, CancellationToken ct)
    {
        var named = LogicReferences.Fields(d);
        if (named.Count == 0)
        {
            return;
        }
        HashSet<Guid> Ids(LogicReferenceKind kind) => named.Where(n => n.Kind == kind).Select(n => n.Id).ToHashSet();
        var sensorIds = Ids(LogicReferenceKind.Sensor);
        var hostIds = Ids(LogicReferenceKind.Host);
        var boardIds = Ids(LogicReferenceKind.Board);
        var userIds = Ids(LogicReferenceKind.User);
        var groupIds = Ids(LogicReferenceKind.Group);
        var responsibilityIds = Ids(LogicReferenceKind.Responsibility);
        var checklistIds = Ids(LogicReferenceKind.Checklist);
        var sensors = sensorIds.Count == 0 ? [] : await db.Sensors.AsNoTracking().Where(s => sensorIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Type }).ToDictionaryAsync(s => s.Id, s => s.Type, ct);
        var hosts = hostIds.Count == 0 ? [] : await db.Hosts.AsNoTracking().Where(h => hostIds.Contains(h.Id)).Select(h => h.Id).ToListAsync(ct);
        var boardRows = boardIds.Count == 0 ? [] : await db.Boards.AsNoTracking().Where(b => boardIds.Contains(b.Id)).Select(b => b.Id).ToListAsync(ct);
        var users = userIds.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.IsActive }).ToDictionaryAsync(u => u.Id, ct);
        var groups = groupIds.Count == 0 ? [] : await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).Select(g => g.Id).ToListAsync(ct);
        var responsibilities = responsibilityIds.Count == 0 ? []
            : await db.Responsibilities.AsNoTracking().Where(r => responsibilityIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        var checklists = checklistIds.Count == 0 ? [] : await db.Checklists.AsNoTracking().Where(c => checklistIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name, c.ArchivedAt }).ToDictionaryAsync(c => c.Id, ct);
        foreach (var n in named)
        {
            switch (n.Kind)
            {
                case LogicReferenceKind.Sensor:
                    if (!sensors.TryGetValue(n.Id, out var type))
                    {
                        v.Add(n.Field, "No such sensor.");
                    }
                    else if (type != SensorType.SIMPLE && (n.Field.StartsWith("definition.actions[", StringComparison.Ordinal)
                        || n.Field.StartsWith("definition.endActions[", StringComparison.Ordinal)))
                    {
                        v.Add(n.Field, "A logic writes events to Simple sensors only.");
                    }
                    break;
                case LogicReferenceKind.Host:
                    v.Check(hosts.Contains(n.Id), n.Field, "No such host.");
                    break;
                case LogicReferenceKind.Board:
                    v.Check(boardRows.Contains(n.Id), n.Field, "No such board.");
                    break;
                case LogicReferenceKind.User:
                    if (!users.TryGetValue(n.Id, out var user))
                    {
                        v.Add(n.Field, "No such user.");
                    }
                    else
                    {
                        v.Check(user.IsActive, n.Field, $"{user.DisplayName}'s account is deactivated.");
                    }
                    break;
                case LogicReferenceKind.Group:
                    v.Check(groups.Contains(n.Id), n.Field, "No such group.");
                    break;
                case LogicReferenceKind.Responsibility:
                    v.Check(responsibilities.Contains(n.Id), n.Field, "No such responsibility.");
                    break;
                case LogicReferenceKind.Checklist:
                    if (!checklists.TryGetValue(n.Id, out var checklist))
                    {
                        v.Add(n.Field, "No such checklist.");
                    }
                    else
                    {
                        v.Check(checklist.ArchivedAt is null, n.Field, $"{checklist.Name} is archived.");
                    }
                    break;
            }
        }
    }

    // --- Rights ----------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The right an action needs besides <i>Logic: Edit</i> (§4.3, §9.1), or null: Pushover, e-mail and addresses need Logic: Edit only, as
    /// notification rules need Monitoring: Edit only.
    /// </summary>
    public static (Area Area, Level Level)? RightOf(LogicActionKind kind) => kind switch
    {
        LogicActionKind.BoardMessage => (Area.Boards, Level.Message),
        LogicActionKind.LoungeMessage or LogicActionKind.LoungeLine => (Area.Lounge, Level.Use),
        LogicActionKind.SensorEvent => (Area.Monitoring, Level.Edit),
        LogicActionKind.Acknowledge => (Area.Monitoring, Level.Acknowledge),
        LogicActionKind.ChecklistRun => (Area.Checklists, Level.Edit),
        LogicActionKind.RedmineTicket => (Area.Redmine, Level.Manage),
        _ => null,
    };

    /// <summary>An action whose right is missing: its place, index and kind, and the right.</summary>
    public sealed record MissingRight(bool End, int Index, LogicActionKind Kind, Area Area, Level Level)
    {
        public string Field => $"definition.{(End ? "endActions" : "actions")}[{Index}]";

        public string Message =>
            $"{(End ? "When it's over" : "Then")}, action {Index + 1} ({What(Kind)}) needs {RightsCatalog.Of(Area).Label}: {Level}, which you don't have.";
    }

    /// <summary>The first action (Then, then when it's over) whose right <paramref name="rights"/> lacks, or null.</summary>
    public static MissingRight? FirstMissingRight(LogicDefinition d, UserRights rights)
    {
        foreach (var (list, end) in new[] { (d.Actions, false), (d.EndActions, true) })
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (RightOf(list[i].Kind) is { } right && !rights.Has(right.Area, right.Level))
                {
                    return new MissingRight(end, i, list[i].Kind, right.Area, right.Level);
                }
            }
        }
        return null;
    }

    /// <summary>403 <c>action_right</c> for the first action whose right is missing (§9.1): logic can't give a right one doesn't have.</summary>
    public static void CheckRights(LogicDefinition d, UserRights rights)
    {
        if (FirstMissingRight(d, rights) is { } missing)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, LogicErrors.ActionRight, missing.Message,
                extensions: new Dictionary<string, object?>
                {
                    ["field"] = missing.Field, ["action"] = missing.Kind.ToString(), ["index"] = missing.Index, ["end"] = missing.End,
                    ["area"] = missing.Area.ToString(), ["level"] = missing.Level.ToString(),
                });
        }
    }

    /// <summary>An action's kind in words: "a board message", "an event on a sensor".</summary>
    public static string What(LogicActionKind kind) => kind switch
    {
        LogicActionKind.BoardMessage => "a board message",
        LogicActionKind.LoungeMessage => "a lounge message",
        LogicActionKind.Pushover => "a Pushover",
        LogicActionKind.Email => "an e-mail",
        LogicActionKind.Address => "a notification address",
        LogicActionKind.SensorEvent => "an event on a sensor",
        LogicActionKind.Acknowledge => "acknowledging",
        LogicActionKind.ChecklistRun => "a checklist run",
        LogicActionKind.RedmineTicket => "a Redmine ticket",
        LogicActionKind.LoungeLine => "a line under the lounge message",
        _ => kind.ToString(),
    };
}

/// <summary>Logic's error codes (docs/logic-plan.md §13).</summary>
public static class LogicErrors
{
    public const string DuplicateName = "duplicate_name";
    public const string TooManyLogics = "too_many_logics";
    public const string ActionRight = "action_right";
    public const string Cycle = "logic_cycle";
    public const string EditConflict = "edit_conflict";
}
