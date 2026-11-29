using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Logics;

/// <summary>
/// A stand-in for the actions (docs/logic-plan.md §4.3): it records every call and answers what the test says, <i>done</i> by default. A
/// board action "sends" one message; withdrawing gives one result per board action that withdraws; escalation answers <i>done</i> up to
/// <see cref="EscalationSteps"/>, then <i>skipped</i> (the chain has no further step).
/// </summary>
internal sealed class FakeLogicRunner : ILogicActionRunner
{
    public sealed record Call(string Method, Guid LogicId, Guid RunId, int Index, int Step, LogicActionKind Kind, bool Test, int? Count, int Code,
        Guid? EventId, int StartSteps);

    public ConcurrentQueue<Call> Calls { get; } = new();

    /// <summary>The outcome of an action of <i>Then</i> by its index; null: done.</summary>
    public Func<LogicActionContext, int, LogicStepResult?>? OnRun { get; set; }

    /// <summary>Called before each action of <i>Then</i> returns: a test stops the host here.</summary>
    public Action<LogicActionContext, int>? BeforeReturn { get; set; }

    public int EscalationSteps { get; set; } = 2;

    public void Reset()
    {
        Calls.Clear();
        OnRun = null;
        BeforeReturn = null;
        EscalationSteps = 2;
    }

    public IReadOnlyList<Call> Of(Guid logicId) => Calls.Where(c => c.LogicId == logicId).ToList();

    private void Record(string method, LogicActionContext c, int index, int step, LogicActionKind kind, int startSteps = 0) =>
        Calls.Enqueue(new Call(method, c.LogicId, c.RunId, index, step, kind, c.Test, c.Count, c.Event.Code, c.Event.EventId, startSteps));

    public static LogicStepResult Result(LogicActionKind kind, int index, LogicStepOutcome outcome, string detail) =>
        new() { Index = index, Kind = kind, Outcome = outcome, Detail = detail, At = Clock.UtcNow };

    public Task<LogicStepResult> RunAsync(LogicActionContext context, LogicAction action, int index, CancellationToken ct)
    {
        Record("run", context, index, 0, action.Kind);
        BeforeReturn?.Invoke(context, index);
        ct.ThrowIfCancellationRequested();
        var result = OnRun?.Invoke(context, index) ?? Result(action.Kind, index, LogicStepOutcome.Done, $"{action.Kind} sent");
        if (action.Kind == LogicActionKind.BoardMessage)
        {
            result = result with { BoardMessageIds = [Guid.NewGuid()] };
        }
        return Task.FromResult(result);
    }

    public Task<LogicStepResult> RunEndAsync(LogicActionContext context, LogicAction action, int index, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct)
    {
        Record("end", context, index, 0, action.Kind, start.Count);
        return Task.FromResult(Result(action.Kind, index, LogicStepOutcome.Done, "resolved"));
    }

    public Task<IReadOnlyList<LogicStepResult>> WithdrawAsync(LogicActionContext context, LogicDefinition definition, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct)
    {
        Record("withdraw", context, -1, 0, LogicActionKind.BoardMessage, start.Count);
        IReadOnlyList<LogicStepResult> results = definition.Actions.Select((a, i) => (a, i))
            .Where(x => x.a.Kind == LogicActionKind.BoardMessage && x.a.WithdrawWhenOver)
            .Select(x => Result(LogicActionKind.BoardMessage, x.i, LogicStepOutcome.Done, "withdrawn")).ToList();
        return Task.FromResult(results);
    }

    public Task<LogicStepResult> EscalateAsync(LogicActionContext context, LogicAction action, int index, int step, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct)
    {
        Record("escalate", context, index, step, action.Kind, start.Count);
        return Task.FromResult(step <= EscalationSteps
            ? Result(action.Kind, index, LogicStepOutcome.Done, $"step {step} told")
            : Result(action.Kind, index, LogicStepOutcome.Skipped, "The chain has no further step."));
    }

    public Task<LogicStepPreview> PreviewAsync(LogicActionContext context, LogicAction action, int index, bool end, CancellationToken ct)
    {
        Record(end ? "preview-end" : "preview", context, index, 0, action.Kind);
        return Task.FromResult(new LogicStepPreview(index, action.Kind, true, $"would {(end ? "end with" : "send")} {action.Kind}", "title", "text", [], []));
    }
}

/// <summary>What the engine's tests share: an app with the fake runner, sensors, logics and events written straight to the database, and cleanup.</summary>
internal static class EngineFixtures
{
    public static TestApp App(FakeLogicRunner runner, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var all = new Dictionary<string, string?> { ["Logic:Nudge"] = "false" };
        foreach (var (k, v) in settings ?? new Dictionary<string, string?>())
        {
            all[k] = v;
        }
        return new TestApp(settings: all, services: s =>
        {
            s.RemoveAll<ILogicActionRunner>();
            s.AddSingleton<ILogicActionRunner>(runner);
        });
    }

    public static DateTimeOffset WholeSeconds(DateTimeOffset t) => new(t.UtcTicks - t.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    public static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    public static async Task<(Guid Host, Guid Sensor)> SensorAsync(TestApp app, SensorType type = SensorType.SIMPLE, Importance? importance = null,
        Guid? hostId = null, string? name = null)
    {
        await using var db = app.NewDb();
        var host = hostId ?? Guid.NewGuid();
        if (hostId is null)
        {
            db.Hosts.Add(new HostEntity { Id = host, Name = Unique("engine-host"), Enabled = true, Created = Clock.UtcNow });
        }
        var sensor = new SensorEntity
        {
            Id = Guid.NewGuid(), ParentId = host, Type = type, Name = name ?? Unique("engine-sensor"), Enabled = true, Created = Clock.UtcNow,
            Importance = importance, Interval = 60, GracePeriod = 60,
        };
        sensor.SetNewSecretToken();
        db.Sensors.Add(sensor);
        await db.SaveChangesAsync();
        return (host, sensor.Id);
    }

    public static async Task<Guid> LogicAsync(TestApp app, LogicDefinition definition, LogicMode mode = LogicMode.WhileItLasts, string? name = null,
        bool enabled = true, int position = 0)
    {
        await using var db = app.NewDb();
        var n = name ?? Unique("engine-logic");
        var logic = new LogicEntity
        {
            Id = Guid.NewGuid(), Name = n, NormalizedName = n.ToUpperInvariant(), Enabled = enabled, Position = position, Mode = mode,
            Definition = LogicDefinitions.Write(definition), CreatedAt = Clock.UtcNow, UpdatedAt = Clock.UtcNow,
        };
        db.Logics.Add(logic);
        await db.SaveChangesAsync();
        app.Services.GetRequiredService<LogicCatalog>().Invalidate();
        return logic.Id;
    }

    public static LogicDefinition Definition(Guid sensorId, string? codes = null, LogicCodeKind kind = LogicCodeKind.NotOk,
        LogicChange change = LogicChange.Starts, params LogicAction[] actions) => new()
    {
        Trigger = new LogicTrigger { Scope = new LogicScope { SensorIds = [sensorId] }, Codes = codes, CodeKind = kind, Change = change },
        Actions = actions.Length > 0 ? actions : [new LogicAction { Kind = LogicActionKind.Pushover, Who = new LogicWho() }],
    };

    public static LogicAction Board(bool withdraw = true) => new() { Kind = LogicActionKind.BoardMessage, BoardIds = [Guid.NewGuid()], WithdrawWhenOver = withdraw };

    public static LogicAction Push(LogicIfNobody ifNobody = LogicIfNobody.Warn, int? escalate = null) =>
        new() { Kind = LogicActionKind.Pushover, Who = new LogicWho { IfNobody = ifNobody }, EscalateEveryMinutes = escalate };

    public static LogicAction ResolvedPush() => new() { Kind = LogicActionKind.Pushover, Who = new LogicWho { Kind = LogicWhoKind.Same } };

    /// <summary>An event at <paramref name="at"/> (now by default), and with <paramref name="handOver"/> its hand-over, as the notification task writes it.</summary>
    public static async Task<Guid> EventAsync(TestApp app, Guid sensorId, int code, string? message = null, DateTime? at = null, bool handOver = true,
        int rulesFired = 0, int reached = 0, string source = "test")
    {
        await using var db = app.NewDb();
        var e = new EventEntity { Id = Guid.NewGuid(), SensorId = sensorId, Code = code, Message = message, Created = at ?? Clock.UtcNow, Source = source };
        db.Events.Add(e);
        if (handOver)
        {
            db.LogicHandoffs.Add(new LogicHandoffEntity
            {
                EventId = e.Id, SensorId = sensorId, EventCode = code, EventCreated = e.Created, HandedAt = Clock.UtcNow,
                RulesFired = (short)rulesFired, Reached = (short)reached,
            });
        }
        await db.SaveChangesAsync();
        return e.Id;
    }

    public static async Task<List<LogicRunEntity>> RunsAsync(TestApp app, Guid logicId)
    {
        await using var db = app.NewDb();
        return await db.LogicRuns.AsNoTracking().Where(r => r.LogicId == logicId).OrderBy(r => r.StartedAt).ThenBy(r => r.EventCreated).ToListAsync();
    }

    /// <summary>Everything a test made: its logics (with their runs), its sensors' events and hand-overs, its hosts and sensors.</summary>
    public static async Task CleanAsync(TestApp app, IEnumerable<Guid> logics, IEnumerable<Guid> hosts)
    {
        var logicIds = logics.ToList();
        var hostIds = hosts.ToList();
        await using var db = app.NewDb();
        await db.LogicRuns.Where(r => logicIds.Contains(r.LogicId)).ExecuteDeleteAsync();
        await db.Logics.Where(l => logicIds.Contains(l.Id)).ExecuteDeleteAsync();
        var sensorIds = await db.Sensors.Where(s => hostIds.Contains(s.ParentId)).Select(s => s.Id).ToListAsync();
        var eventIds = await db.Events.Where(e => sensorIds.Contains(e.SensorId)).Select(e => e.Id).ToListAsync();
        await db.LogicHandoffs.Where(h => sensorIds.Contains(h.SensorId)).ExecuteDeleteAsync();
        await db.LogicEventOrigins.Where(o => eventIds.Contains(o.EventId)).ExecuteDeleteAsync();
        await db.NotificationRuleEvents.Where(n => eventIds.Contains(n.Event.Id)).ExecuteDeleteAsync();
        await db.Events.Where(e => sensorIds.Contains(e.SensorId)).ExecuteDeleteAsync();
        await db.Sensors.Where(s => hostIds.Contains(s.ParentId)).ExecuteDeleteAsync();
        await db.Hosts.Where(h => hostIds.Contains(h.Id)).ExecuteDeleteAsync();
        app.Services.GetRequiredService<LogicCatalog>().Invalidate();
    }
}
