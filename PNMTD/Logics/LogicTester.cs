using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Availability;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;
using PNMTD.Rollouts;
using PNMTD.Services.Events;

namespace PNMTD.Logics;

/// <summary>
/// The test (docs/logic-plan.md §8.3), of a saved or an unsaved definition, on an event of the last 7 days or a sample (a sensor, a code, a
/// message; no row).
/// <list type="bullet">
/// <item><b>The dry run</b> sends nothing: the scope and the gates, each part of the trigger with why, the chain's guards, for a saved logic
///   its open run, cooldown and rate guard, each condition with its result, and every action and end action as it would be now
///   (<see cref="ILogicActionRunner.PreviewAsync"/>). The conditions and previews are as of now, whatever the event's age.</item>
/// <item><b>Send for real</b> runs the actions with <see cref="LogicActionContext.Test"/> (the runner adds "[Test] ", keeps board messages to
///   60 s and writes events that never pass through), whether or not the trigger matched: it is for seeing the box and the push. Each
///   action's own right is checked for the sender, as a save checks it (§9.1). A saved logic gets a run marked <i>test</i> that never opens
///   and has no end; an unsaved definition has no logic for a run to belong to, so it gets none (<see cref="LogicTestResult.RunId"/> null).
///   Audited as <see cref="AuditEvents.LogicTestSent"/>.</item>
/// </list>
/// </summary>
public sealed class LogicTester(IDbContextFactory<PnmtdDbContext> dbs, ILogicActionRunner runner, AvailabilityPlan plan,
    Microsoft.Extensions.Options.IOptionsMonitor<LogicOptions> options)
{
    public const string Unsaved = "(unsaved)";

    /// <summary>The events the test offers at most.</summary>
    public const int MaxEvents = 200;

    public async Task<LogicTestResult> TestAsync(LogicTestRequest request, LogicActor actor, CancellationToken ct)
    {
        var definition = LogicDefinitionShape.Complete(request.Definition);
        var now = LogicSteps.Micro(Clock.UtcNow);
        await using var db = await dbs.CreateDbContextAsync(ct);
        var saved = request.LogicId is { } logicId
            ? await db.Logics.AsNoTracking().FirstOrDefaultAsync(l => l.Id == logicId, ct) ?? throw ApiException.NotFound("Logic")
            : null;
        var name = !string.IsNullOrWhiteSpace(request.Name) ? request.Name.Trim() : saved?.Name ?? Unsaved;
        var subject = await SubjectAsync(db, request, now, ct);
        var e = subject.Event;
        var checks = new List<LogicTestCheck>();

        var sensor = subject.Sensor;
        var host = sensor.Parent;
        var covered = LogicScopes.Covers(definition.Trigger.Scope, sensor.Id, host.Id, sensor.Importance ?? host.Importance);
        checks.Add(new LogicTestCheck("Scope", covered, covered
            ? $"The trigger covers {host.Name} / {sensor.Name}."
            : $"The trigger doesn't cover {host.Name} / {sensor.Name}."));
        checks.Add(new LogicTestCheck("Sensor", sensor.Enabled && !sensor.Ignore,
            !sensor.Enabled ? "The sensor is disabled." : sensor.Ignore ? "The sensor is ignored." : "The sensor is enabled."));
        checks.Add(new LogicTestCheck("Host", host.Enabled, host.Enabled ? "The host is enabled." : "The host is disabled."));
        if (RolloutQuiet.Covers(RolloutQuiet.Load(db, now), sensor.Id, e.Created))
        {
            checks.Add(new LogicTestCheck("Rollout", definition.DuringRollouts, definition.DuringRollouts
                ? "A rollout keeps the sensor quiet; the logic acts also during rollouts."
                : "A rollout keeps the sensor quiet: the logic waits until it is done."));
        }
        if (PreviousEvent.IsTimespan(sensor.Type))
        {
            var intermediate = PreviousEvent.IsTimespanIntermediate(sensor.Type, e.Code);
            checks.Add(new LogicTestCheck("Timespan", !intermediate, intermediate
                ? $"{e.Code} is not one of the timespan sensor's verdicts: only they count."
                : $"{e.Code} is the timespan sensor's verdict."));
        }

        var trigger = LogicMatcher.Match(definition.Trigger, e.Code, e.PreviousCode, e.Message, subject.Notified);
        checks.AddRange(trigger.Parts);

        if (subject.Chain.Length > 0)
        {
            var depth = options.CurrentValue.ChainDepth;
            var loop = saved is not null && subject.Chain.Contains(saved.Id);
            var deep = subject.Chain.Length >= depth;
            checks.Add(new LogicTestCheck("Chain", !loop && !deep, loop ? "The logic is already in the event's chain: it would record a loop."
                : deep ? $"The event's chain has {subject.Chain.Length} logics (Logic:MaxChainDepth {depth}): too deep."
                : $"The event was written by a logic with pass through ({subject.Chain.Length} in its chain)."));
        }

        if (saved is not null)
        {
            await SavedChecksAsync(db, saved, request.Mode, definition, sensor.Id, trigger, now, checks, ct);
        }
        if (request.Mode == LogicMode.WhileItLasts && definition.WaitMinutes is int wait && wait > 0)
        {
            checks.Add(new LogicTestCheck("Wait", true, $"It waits {wait} min, then checks the conditions; the conditions below are as of now."));
        }

        var calendar = await plan.CalendarAsync(ct);
        var conditions = await LogicConditions.CheckAsync(db, calendar, definition, saved?.Id, e, now, null, ct);
        checks.AddRange(conditions.Checks);

        var chain = saved is null ? subject.Chain : [.. subject.Chain, saved.Id];
        var preview = new LogicActionContext(saved?.Id ?? Guid.Empty, name, Guid.Empty, e, now, false, chain, conditions.Count, now);
        var actions = new List<LogicStepPreview>();
        for (var i = 0; i < definition.Actions.Count; i++)
        {
            actions.Add(await PreviewAsync(preview, definition.Actions[i], i, false, ct));
        }
        var endActions = new List<LogicStepPreview>();
        for (var i = 0; i < definition.EndActions.Count; i++)
        {
            endActions.Add(await PreviewAsync(preview, definition.EndActions[i], i, true, ct));
        }

        Guid? runId = null;
        if (request.Send)
        {
            runId = await SendAsync(db, saved, name, definition, subject, chain, conditions.Count, actor, now, ct);
        }
        return new LogicTestResult(checks.All(c => c.Ok), checks, actions, endActions, runId);
    }

    /// <summary>The events of the scope's sensors in the last 7 days, newest first.</summary>
    public async Task<IReadOnlyList<LogicTestEventItem>> EventsAsync(LogicTestEventsRequest request, CancellationToken ct)
    {
        var scope = request.Scope ?? new LogicScope();
        if (LogicScopes.IsEmpty(scope))
        {
            return [];
        }
        await using var db = await dbs.CreateDbContextAsync(ct);
        var since = Clock.UtcNow.AddDays(-7);
        var sensors = LogicScopes.Sensors(db, scope).Select(s => s.Id);
        return await db.Events.AsNoTracking().Where(x => x.Created >= since && sensors.Contains(x.SensorId))
            .OrderByDescending(x => x.Created).Take(Math.Clamp(request.Limit, 1, MaxEvents))
            .Select(x => new LogicTestEventItem(x.Id, x.SensorId, x.Sensor.Name, x.Sensor.Parent.Name, x.Code, x.Message, x.Created))
            .ToListAsync(ct);
    }

    /// <summary>The right each action needs (§4.3, §9.1), as saving checks it (<see cref="LogicValidator.RightOf"/>): sending a test checks them for the sender.</summary>
    public static (Area Area, Level Level) RightOf(LogicActionKind kind) => LogicValidator.RightOf(kind) ?? (Area.Logic, Level.Edit);

    private sealed record Subject(SensorEntity Sensor, LogicEvent Event, LogicNotifiedFacts? Notified, Guid[] Chain);

    /// <summary>The event to test on: a row (with the event before, its chain, and what the rules did) or a sample.</summary>
    private static async Task<Subject> SubjectAsync(PnmtdDbContext db, LogicTestRequest request, DateTime now, CancellationToken ct)
    {
        if (request.EventId is { } eventId)
        {
            var ev = await db.Events.AsNoTracking().Include(x => x.Sensor).ThenInclude(s => s.Parent).FirstOrDefaultAsync(x => x.Id == eventId, ct)
                ?? throw ApiException.NotFound("Event");
            var previous = await PreviousEvent.OfAsync(db, ev.SensorId, ev.Sensor.Type, ev.Id, ev.Created, ct);
            var chain = await db.LogicEventOrigins.AsNoTracking().Where(o => o.EventId == ev.Id).Select(o => o.Chain).FirstOrDefaultAsync(ct) ?? [];
            var handoff = await db.LogicHandoffs.AsNoTracking().FirstOrDefaultAsync(h => h.EventId == ev.Id, ct);
            LogicNotifiedFacts notified;
            if (handoff is not null)
            {
                notified = new LogicNotifiedFacts(handoff.RulesFired, handoff.Reached);
            }
            else
            {
                // No hand-over (no logic covered it then): the rules' records; a rule that acted reached somebody.
                var acted = await db.NotificationRuleEvents.AsNoTracking().CountAsync(n => n.Event.Id == ev.Id && !n.NoAction, ct);
                notified = new LogicNotifiedFacts(acted, acted);
            }
            var e = LogicEvents.Of(ev.Id, ev.Sensor, ev.Sensor.Parent, ev.Code, ev.Message, ev.Created, previous?.Code,
                await LogicEvents.NamesPeopleAsync(db, ev.Sensor, ct));
            return new Subject(ev.Sensor, e, notified, chain);
        }
        if (request.Sample is { } sample)
        {
            var sensor = await db.Sensors.AsNoTracking().Include(s => s.Parent).FirstOrDefaultAsync(s => s.Id == sample.SensorId, ct)
                ?? throw ApiException.NotFound("Sensor");
            var previous = await PreviousEvent.NewestAsync(db, sensor.Id, sensor.Type, ct);
            var message = sample.Message is { Length: > 2000 } text ? text[..2000] : sample.Message;
            var e = LogicEvents.Of(null, sensor, sensor.Parent, sample.Code, message, now, previous?.Code, await LogicEvents.NamesPeopleAsync(db, sensor, ct));
            return new Subject(sensor, e, null, []);
        }
        throw ApiException.BadRequest("Pick an event, or a sample: a sensor, a code and a message.");
    }

    /// <summary>For a saved logic: its open run on the sensor, its cooldown and its rate guard, as the task would meet them now.</summary>
    private async Task SavedChecksAsync(PnmtdDbContext db, LogicEntity saved, LogicMode mode, LogicDefinition definition, Guid sensorId,
        LogicTriggerResult trigger, DateTime now, List<LogicTestCheck> checks, CancellationToken ct)
    {
        if (mode == LogicMode.WhileItLasts)
        {
            var open = await db.LogicRuns.AsNoTracking().Where(r => r.LogicId == saved.Id && r.SensorId == sensorId && !r.Test
                && (r.State == LogicRunState.Waiting || r.State == LogicRunState.Open)).FirstOrDefaultAsync(ct);
            if (open is not null)
            {
                var since = Clock.ToLocal(open.StartedAt).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
                checks.Add(new LogicTestCheck("Open run", false, trigger.StillMatches
                    ? $"A run is {(open.State == LogicRunState.Waiting ? "waiting" : "open")} for this sensor since {since}: the event would count, not act."
                    : $"A run is {(open.State == LogicRunState.Waiting ? "waiting" : "open")} for this sensor since {since}: the event would close it."));
            }
        }
        if (mode == LogicMode.EachTime && definition.CooldownMinutes > 0)
        {
            var since = now.AddMinutes(-definition.CooldownMinutes);
            var last = await db.LogicRuns.AsNoTracking().Where(r => r.LogicId == saved.Id && r.SensorId == sensorId && !r.Test
                && LogicTask.Acted.Contains(r.State) && r.StartedAt > since).OrderByDescending(r => r.StartedAt).Select(r => (DateTime?)r.StartedAt)
                .FirstOrDefaultAsync(ct);
            checks.Add(new LogicTestCheck("Cooldown", last is null, last is { } at
                ? $"The last run for this sensor was at {Clock.ToLocal(at):HH:mm}: within the cooldown of {definition.CooldownMinutes} min."
                : $"No run for this sensor in the last {definition.CooldownMinutes} min."));
        }
        var hour = now.AddHours(-1);
        var max = Math.Max(1, options.CurrentValue.MaxRunsPerHour);
        var runs = await db.LogicRuns.CountAsync(r => r.LogicId == saved.Id && !r.Test && r.StartedAt > hour && LogicTask.Acted.Contains(r.State), ct);
        checks.Add(new LogicTestCheck("Rate", runs < max, runs < max
            ? $"{runs} runs with actions in the last hour (at most {max})."
            : $"{runs} runs with actions in the last hour: throttled (Logic:MaxRunsPerHour {max})."));
    }

    private async Task<LogicStepPreview> PreviewAsync(LogicActionContext context, LogicAction action, int index, bool end, CancellationToken ct)
    {
        try
        {
            return await runner.PreviewAsync(context, action, index, end, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return new LogicStepPreview(index, action.Kind, false, $"The preview failed: {e.Message}", null, null, [], []);
        }
    }

    /// <summary>Send for real (§8.3): the actions with <c>Test</c>, a test run for a saved logic, and the audit's entry.</summary>
    private async Task<Guid?> SendAsync(PnmtdDbContext db, LogicEntity? saved, string name, LogicDefinition definition, Subject subject, Guid[] chain,
        int? count, LogicActor actor, DateTime now, CancellationToken ct)
    {
        for (var i = 0; i < definition.Actions.Count; i++)
        {
            var (area, level) = RightOf(definition.Actions[i].Kind);
            if (!actor.Rights.Has(area, level))
            {
                throw new ApiException(StatusCodes.Status403Forbidden, "action_right",
                    $"Action {i + 1} ({definition.Actions[i].Kind}) needs {RightsCatalog.Of(area).Label}: {level}.",
                    extensions: new Dictionary<string, object?> { ["index"] = i, ["area"] = area.ToString(), ["level"] = level.ToString() });
            }
        }
        var e = subject.Event;
        LogicRunEntity? run = null;
        if (saved is not null)
        {
            run = new LogicRunEntity
            {
                Id = Guid.NewGuid(),
                LogicId = saved.Id,
                LogicName = LogicTexts.Cut(name, 100),
                SensorId = e.SensorId,
                HostId = e.HostId,
                EventId = e.EventId,
                EventCode = e.Code,
                EventMessage = e.Message is { } m ? LogicTexts.Cut(m, 500) : null,
                EventCreated = e.Created,
                // A test never opens (§8.3): it is done, or nobody, or failed, once its actions have run.
                State = LogicRunState.Done,
                Test = true,
                StartedAt = now,
                Chain = chain,
                Definition = LogicDefinitions.Write(definition),
            };
            db.LogicRuns.Add(run);
            await db.SaveChangesAsync(ct);
        }
        var context = new LogicActionContext(saved?.Id ?? Guid.Empty, name, run?.Id ?? Guid.NewGuid(), e, now, true, chain, count, now);
        List<LogicStepResult> steps;
        if (run is not null)
        {
            steps = await LogicSteps.RunActionsAsync(db, runner, run, definition, context, ct);
            run.State = LogicSteps.Outcome(steps);
            run.Detail = LogicSteps.Why(steps);
            run.EndedAt = LogicSteps.Micro(Clock.UtcNow);
        }
        else
        {
            steps = [];
            for (var i = 0; i < definition.Actions.Count; i++)
            {
                var index = i;
                var action = definition.Actions[index];
                steps.Add(await LogicSteps.CallAsync(() => runner.RunAsync(context, action, index, ct), action.Kind, index, 0, ct));
            }
        }
        var target = saved is not null ? AuditTarget.Of(AuditTargets.Logic, saved.Id, saved.Name) : AuditTarget.Of(AuditTargets.Logic, (string?)null, name);
        var outcome = string.Join(", ", steps.Select(s => $"{s.Kind} {s.Outcome.ToString().ToLowerInvariant()}"));
        AuditLog.Record(db, AuditEvents.LogicTestSent,
            $"Test of logic \"{name}\" sent for real on {e.HostName} / {e.SensorName} (code {e.Code}): {(outcome.Length > 0 ? outcome : "no actions")}",
            actor.Who, target);
        await db.SaveChangesAsync(ct);
        return run?.Id;
    }
}
