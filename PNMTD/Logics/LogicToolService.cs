using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Tools;

namespace PNMTD.Logics;

/// <summary>
/// Logic for MCP and Cookie (docs/logic-plan.md §10), reading only: <c>logics_list</c>, <c>logic_get</c> (with whom each action reaches today)
/// and <c>logic_runs</c>. So Cookie can answer "why did Ben get a Pushover at 03:12?", and a case's brief can say what a logic already did.
/// Nothing here creates, changes, switches, tests or ends a logic. What people wrote (names, descriptions, texts) and what devices sent
/// (events' messages) comes wrapped as untrusted; people's names through the masker; a notification address always masked.
/// </summary>
public sealed class LogicToolService(PnmtdDbContext db, IOptionsMonitor<LogicOptions> options, LogicPeople people)
{
    private readonly LogicQueries queries = new(db, options);

    public static string LogicPath(Guid id) => $"logic/{id}";

    // --- logics_list -----------------------------------------------------------------------------------------------------------------

    public async Task<object> ListAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var paging = Paging.From(args);
        var words = ToolArgs.OptionalText(args, "query", 200);
        var enabled = ToolArgs.OptionalBool(args, "enabled");
        var sensor = ToolArgs.OptionalId(args, "sensorId");
        var problems = ToolArgs.OptionalBool(args, "problems") == true;
        var all = await queries.ListAsync(false, ct);
        IReadOnlyList<Guid>? covering = null;
        if (sensor is { } s)
        {
            var info = await db.Sensors.AsNoTracking().Where(x => x.Id == s).Select(x => new { x.ParentId, Importance = x.Importance ?? x.Parent.Importance })
                .SingleOrDefaultAsync(ct) ?? throw ToolException.NotFound("sensor");
            var named = await db.LogicReferences.AsNoTracking().Where(r => r.Kind == LogicReferenceKind.Sensor && r.TargetId == s).Select(r => r.LogicId)
                .ToListAsync(ct);
            covering = all.Where(l => named.Contains(l.Id) || LogicGraph.Covers(l.Definition.Trigger.Scope, s, info.ParentId, info.Importance)).Select(l => l.Id).ToList();
        }
        var list = all.Where(l => (words is null || l.Name.Contains(words, StringComparison.OrdinalIgnoreCase)
                || (l.Description?.Contains(words, StringComparison.OrdinalIgnoreCase) ?? false))
            && (enabled is null || l.Enabled == enabled) && (covering is null || covering.Contains(l.Id)) && (!problems || l.Problems.Count > 0)).ToList();
        var page = paging.Slice(list);
        ctx.Summary = $"{page.Items.Count} of {list.Count} logics";
        return new
        {
            Items = page.Items.Select(l => new
            {
                l.Id, Name = ctx.Untrusted("logic name", l.Name, 100), Description = ctx.UntrustedOrNull("logic description", l.Description, 300), l.Enabled,
                Mode = l.Mode.ToString(), When = When(ctx, l.Definition, l.Names), Then = Kinds(l.Definition.Actions),
                WhenItsOver = l.Definition.EndActions.Count == 0 ? null : Kinds(l.Definition.EndActions), l.OpenNow,
                LastRun = l.LastRun is { } r ? new { r.Id, State = r.State.ToString(), r.At } : null, l.Runs24h,
                Problems = l.Problems.Count == 0 ? null : l.Problems.Select(p => ctx.Privacy.Mask(p)).ToList(), Url = ctx.Link(LogicPath(l.Id)),
            }),
            page.NextCursor, page.Total,
        };
    }

    // --- logic_get -------------------------------------------------------------------------------------------------------------------

    public async Task<object> GetAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var id = await LogicIdAsync(args, ct);
        var l = await queries.GetAsync(id, false, ct);
        ctx.Target("Logic", l.Id, l.Name);
        ctx.Summary = $"logic {l.Name}";
        var d = l.Definition;
        var names = l.Names.ToDictionary(n => (n.Kind, n.Id));
        return new
        {
            l.Id, Name = ctx.Untrusted("logic name", l.Name, 100), Description = ctx.UntrustedOrNull("logic description", l.Description, 1000), l.Enabled,
            l.Position, Mode = l.Mode.ToString(),
            When = new
            {
                Sensors = When(ctx, d, l.Names),
                Codes = LogicCodes.Describe(d.Trigger),
                Change = d.Trigger.Change == LogicChange.Starts ? "when it starts (the event before didn't match)" : "every matching event",
                Message = d.Trigger.Message is { } m ? new { Mode = m.Mode.ToString(), Text = ctx.Untrusted("logic message filter", m.Text, 500) } : null,
                NotificationRules = d.Trigger.Notified switch
                {
                    LogicNotified.NobodyReached => "only if none reached anybody",
                    LogicNotified.SomebodyReached => "only if one reached somebody",
                    _ => "whatever they did",
                },
                d.DuringRollouts,
            },
            OnlyIf = d.Conditions.Count == 0 ? null : d.Conditions.Select(c => Condition(c, names)).ToList(),
            d.WaitMinutes, d.CooldownMinutes,
            Then = await ActionsAsync(ctx, d.Actions, names, end: false, ct),
            WhenItsOver = d.EndActions.Count == 0 ? null : await ActionsAsync(ctx, d.EndActions, names, end: true, ct),
            l.OpenNow, LastRun = l.LastRun is { } r ? new { r.Id, State = r.State.ToString(), r.At } : null, l.Runs24h,
            Problems = l.Problems.Count == 0 ? null : l.Problems.Select(p => ctx.Privacy.Mask(p)).ToList(),
            ReactsTo = l.ReactsTo.Count == 0 ? null : l.ReactsTo.Select(b => Brief(ctx, b)).ToList(),
            ReactedBy = l.ReactedBy.Count == 0 ? null : l.ReactedBy.Select(b => Brief(ctx, b)).ToList(),
            CreatedBy = Person(ctx, l.CreatedByName), l.CreatedAt, UpdatedBy = Person(ctx, l.UpdatedByName), l.UpdatedAt,
            Url = ctx.Link(LogicPath(l.Id)),
        };
    }

    private async Task<Guid> LogicIdAsync(JsonElement args, CancellationToken ct)
    {
        if (ToolArgs.OptionalId(args, "id") is { } id)
        {
            return await db.Logics.AnyAsync(l => l.Id == id, ct) ? id : throw ToolException.NotFound("logic");
        }
        if (ToolArgs.OptionalText(args, "name", 100) is { Length: > 0 } name)
        {
            var normalized = LogicValidator.Normalized(name);
            return await db.Logics.AsNoTracking().Where(l => l.NormalizedName == normalized).Select(l => (Guid?)l.Id).SingleOrDefaultAsync(ct)
                ?? throw ToolException.NotFound("logic");
        }
        throw ToolException.Invalid("The logic's id or its name.");
    }

    private async Task<List<object>> ActionsAsync(ToolContext ctx, IReadOnlyList<LogicAction> actions,
        IReadOnlyDictionary<(LogicReferenceKind, Guid), LogicRefName> names, bool end, CancellationToken ct)
    {
        var list = new List<object>();
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            list.Add(new
            {
                Index = i, Kind = a.Kind.ToString(), What = LogicValidator.What(a.Kind),
                Title = ctx.UntrustedOrNull("logic text", a.Title, 200), Text = ctx.UntrustedOrNull("logic text", a.Text, 2000),
                Boards = a.Kind == LogicActionKind.BoardMessage ? a.AllBoards ? new List<string> { "all boards that show messages" } : a.BoardIds.Select(b => Name(names, LogicReferenceKind.Board, b)).ToList() : null,
                BoardKind = a.Kind is LogicActionKind.BoardMessage or LogicActionKind.LoungeMessage ? a.BoardKind?.ToString() : null,
                Seconds = a.Kind == LogicActionKind.BoardMessage ? a.Seconds : null,
                WithdrawWhenOver = a.Kind == LogicActionKind.BoardMessage ? a.WithdrawWhenOver : (bool?)null,
                Who = LogicReferences.HasWho(a.Kind) && a.Who is { } who ? Who(ctx, who, names) : null,
                WhoToday = !end && LogicReferences.HasWho(a.Kind) && a.Who is { Kind: not LogicWhoKind.Same } today ? await TodayAsync(ctx, today, a.Kind, ct) : null,
                Priority = a.Kind == LogicActionKind.Pushover ? a.Priority.ToString() : null,
                a.EscalateEveryMinutes,
                Address = a.Kind == LogicActionKind.Address ? a.Address : null,
                Sensor = a.Kind == LogicActionKind.SensorEvent && a.SensorId is { } s ? Name(names, LogicReferenceKind.Sensor, s) : null,
                Code = a.Kind == LogicActionKind.SensorEvent ? a.Code : null,
                PassThrough = a.Kind == LogicActionKind.SensorEvent ? a.PassThrough : (bool?)null,
                Checklist = a.Kind == LogicActionKind.ChecklistRun && a.ChecklistId is { } c ? Name(names, LogicReferenceKind.Checklist, c) : null,
                DueMinutes = a.Kind == LogicActionKind.ChecklistRun ? a.DueMinutes : null,
                ProjectId = a.Kind == LogicActionKind.RedmineTicket ? a.ProjectId : null,
                TrackerId = a.Kind == LogicActionKind.RedmineTicket ? a.TrackerId : null,
                ForVoices = a.Kind == LogicActionKind.LoungeMessage ? a.ForVoices : (bool?)null,
            });
        }
        return list;
    }

    /// <summary>
    /// Whom the action reaches today, as the editor's preview says it (§8.2), names masked; when it can't be told now, why, and the rest of the
    /// logic still comes back.
    /// </summary>
    private async Task<object> TodayAsync(ToolContext ctx, LogicWho who, LogicActionKind kind, CancellationToken ct)
    {
        try
        {
            var preview = await people.PreviewAsync(new LogicWhoRequest(who, kind), ct);
            return new
            {
                Now = ctx.Privacy.Mask(preview.Now), IfNot = preview.IfNot is null ? null : ctx.Privacy.Mask(preview.IfNot),
                Steps = preview.Steps.Select(s => new
                {
                    s.As, s.Reached, People = s.People.Select(p => new { Name = ctx.Privacy.Mask(p.Name), p.Available, Why = p.Why is null ? null : ctx.Privacy.Mask(p.Why) }),
                }),
            };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new { Unavailable = "Whom it reaches today can't be told right now." };
        }
    }

    private static object Who(ToolContext ctx, LogicWho who, IReadOnlyDictionary<(LogicReferenceKind, Guid), LogicRefName> names) => new
    {
        Kind = who.Kind.ToString(),
        Name = who.Kind switch
        {
            LogicWhoKind.Responsibility when who.Id is { } r => Name(names, LogicReferenceKind.Responsibility, r),
            LogicWhoKind.Person when who.Id is { } p => ctx.Privacy.Mask(Name(names, LogicReferenceKind.User, p)),
            LogicWhoKind.Group when who.Id is { } g => Name(names, LogicReferenceKind.Group, g),
            LogicWhoKind.DayResponsible => "the day's responsible",
            LogicWhoKind.Same => "the same people the run reached",
            _ => null,
        },
        Fallbacks = who.Kind == LogicWhoKind.Same ? (bool?)null : who.Fallbacks,
        Hours = who.Kind == LogicWhoKind.Same ? null : who.Hours.ToString(),
        StandIn = who.StandInUserId is { } u ? ctx.Privacy.Mask(Name(names, LogicReferenceKind.User, u))
            : who.StandInGroupId is { } sg ? Name(names, LogicReferenceKind.Group, sg) : null,
        IfNobody = who.Kind == LogicWhoKind.Same ? null : who.IfNobody.ToString(),
    };

    private static object Condition(LogicCondition c, IReadOnlyDictionary<(LogicReferenceKind, Guid), LogicRefName> names) => c.Kind switch
    {
        LogicConditionKind.Time => new
        {
            Kind = "Time", When = c.When?.ToString(), Weekdays = c.Weekdays?.Select(w => w.ToString()).ToList(), c.From, c.To,
        },
        LogicConditionKind.Sensor => new
        {
            Kind = "Sensor", Sensor = c.SensorId is { } s ? Name(names, LogicReferenceKind.Sensor, s) : null, c.Is, State = c.State?.ToString(),
        } as object,
        LogicConditionKind.HowOften => new { Kind = "HowOften", Times = c.Count, c.WithinMinutes, c.PerSensor },
        _ => new { Kind = "HowMany", c.AtLeast, State = c.State?.ToString() },
    };

    /// <summary>The trigger's sensors in words: "every sensor from High up", "hosts web-01, web-02", "sensors ups-01/battery, …; except …".</summary>
    private static string When(ToolContext ctx, LogicDefinition d, IReadOnlyList<LogicRefName> names)
    {
        var scope = d.Trigger.Scope;
        var byId = names.ToDictionary(n => (n.Kind, n.Id));
        string Sensor(Guid id) => byId.TryGetValue((LogicReferenceKind.Sensor, id), out var n) ? n.Detail is { } host ? $"{host}/{n.Name}" : n.Name : LogicRunItems.Deleted;
        var parts = new List<string>();
        if (scope.Everything)
        {
            parts.Add(scope.ImportanceAtLeast is { } min ? $"every sensor from importance {min} up" : "every sensor");
        }
        if (scope.HostIds.Count > 0)
        {
            parts.Add("the sensors of hosts " + string.Join(", ", scope.HostIds.Take(20).Select(h => Name(byId, LogicReferenceKind.Host, h))) + More(scope.HostIds.Count));
        }
        if (scope.SensorIds.Count > 0)
        {
            parts.Add("sensors " + string.Join(", ", scope.SensorIds.Take(20).Select(Sensor)) + More(scope.SensorIds.Count));
        }
        var text = string.Join("; ", parts);
        if (scope.ExcludeSensorIds.Count > 0)
        {
            text += "; except " + string.Join(", ", scope.ExcludeSensorIds.Take(20).Select(Sensor)) + More(scope.ExcludeSensorIds.Count);
        }
        return ctx.Untrusted("logic scope", $"{text}; codes {LogicCodes.Describe(d.Trigger)}", 2000);
    }

    private static string More(int count) => count > 20 ? $" and {count - 20} more" : "";

    private static string Name(IReadOnlyDictionary<(LogicReferenceKind, Guid), LogicRefName> names, LogicReferenceKind kind, Guid id) =>
        names.TryGetValue((kind, id), out var n) ? n.Name : LogicRunItems.Deleted;

    private static List<string> Kinds(IReadOnlyList<LogicAction> actions) => actions.Select(a => LogicValidator.What(a.Kind)).ToList();

    private static object Brief(ToolContext ctx, LogicBrief b) => new { b.Id, Name = ctx.Untrusted("logic name", b.Name, 100), b.Enabled };

    private static string? Person(ToolContext ctx, string? name) => string.IsNullOrEmpty(name) ? null : ctx.Privacy.Mask(name);

    // --- logic_runs ------------------------------------------------------------------------------------------------------------------

    public async Task<object> RunsAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var paging = Paging.From(args);
        var query = paging.Query(new LogicRunQuery
        {
            LogicId = ToolArgs.OptionalId(args, "logicId"),
            SensorId = ToolArgs.OptionalId(args, "sensorId"),
            States = ToolArgs.OptionalEnums<LogicRunState>(args, "states"),
            From = ToolArgs.OptionalTime(args, "from"),
            To = ToolArgs.OptionalTime(args, "to"),
            Tests = ToolArgs.OptionalBool(args, "tests") == true,
        });
        var page = await queries.RunsAsync(query, ct);
        ctx.Summary = $"{page.Items.Count} of {page.TotalCount} logic runs";
        return Paging.Of(page, r => (object)new
        {
            RunId = r.Id, Logic = new { Id = r.LogicId, Name = ctx.Untrusted("logic name", r.LogicName, 100) }, r.HostId, Host = r.HostName, r.SensorId,
            Sensor = r.SensorName, r.EventCode, EventMessage = ctx.UntrustedOrNull("event message", r.EventMessage, 500), r.EventCreated,
            State = r.State.ToString(), Detail = r.Detail is null ? null : ctx.Privacy.Mask(r.Detail), r.Test, r.StartedAt, r.DueAt, r.EndedAt, r.Matches,
            r.EscalationStep, Chain = r.Chain.Count > 1 ? r.Chain.Select(c => Brief(ctx, c)).ToList() : null,
            Steps = r.Steps.Select(s => Step(ctx, s)).ToList(), EndSteps = r.EndSteps.Count == 0 ? null : r.EndSteps.Select(s => Step(ctx, s)).ToList(),
        });
    }

    /// <summary>What an action did: its outcome and why, who it reached as what (never the address), what it made.</summary>
    private static object Step(ToolContext ctx, LogicStepResult s) => new
    {
        s.Index, Kind = s.Kind.ToString(), Outcome = s.Outcome.ToString(), Detail = s.Detail.Length == 0 ? null : ctx.Privacy.Mask(s.Detail), s.At,
        EscalationStep = s.Step == 0 ? (int?)null : s.Step,
        Reached = s.Deliveries.Count == 0 ? null : s.Deliveries.Select(x => new { Person = ctx.Privacy.Mask(x.Person), x.Channel, x.As, x.Ok }).ToList(),
        BoardMessages = s.BoardMessageIds.Count == 0 ? (int?)null : s.BoardMessageIds.Count, s.LoungeMessageId, s.EventId, s.TicketId, s.ChecklistRunId,
        Removed = s.Removed ? true : (bool?)null,
    };
}
