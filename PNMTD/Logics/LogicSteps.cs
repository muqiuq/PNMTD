using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// A run's steps (docs/logic-plan.md §4.3, §4.4, §7.3), for the task, the test and <i>End now</i>:
/// <list type="bullet">
/// <item><b>The actions</b> one after another, only those without a result yet (after a restart, the missing ones: the one in flight at
///   the stop may run twice, the others never). Each result is saved as soon as it returns. Each action stands alone: one that throws is
///   recorded as failed with the reason, and the next runs.</item>
/// <item><b>The end</b>: the board messages withdrawn, then each end action without a result, saved the same way.</item>
/// <item><b>The outcome</b> of an <i>each time</i> run from its steps: <i>failed</i> when one failed, else <i>nobody</i> when one reached
///   nobody, else <i>done</i>. Skipped (the lounge closed, a reference gone) is not a problem.</item>
/// </list>
/// Results come back with the index, kind, escalation step and time set here, whatever the runner filled in.
/// </summary>
public static class LogicSteps
{
    public const int MaxDetail = 500;

    /// <summary>The actions of <i>Then</i> that have no result on the run yet, in order.</summary>
    public static async Task<List<LogicStepResult>> RunActionsAsync(PnmtdDbContext db, ILogicActionRunner runner, LogicRunEntity run,
        LogicDefinition definition, LogicActionContext context, CancellationToken ct)
    {
        var steps = LogicRunItems.Steps(run.Steps);
        for (var i = 0; i < definition.Actions.Count; i++)
        {
            var index = i;
            if (steps.Any(s => s.Step == 0 && s.Index == index))
            {
                continue;
            }
            var action = definition.Actions[index];
            var result = await CallAsync(() => runner.RunAsync(context, action, index, ct), action.Kind, index, 0, ct);
            steps.Add(result);
            run.Steps = LogicRunItems.Write(steps);
            await db.SaveChangesAsync(ct);
        }
        return steps;
    }

    /// <summary>Whether a run's actions all have a result.</summary>
    public static bool ActionsDone(LogicRunEntity run, LogicDefinition definition)
    {
        var steps = LogicRunItems.Steps(run.Steps);
        return Enumerable.Range(0, definition.Actions.Count).All(i => steps.Any(s => s.Step == 0 && s.Index == i));
    }

    /// <summary>
    /// The end (§4.4): withdraws the run's board messages (once: when the end has no result yet), then each end action without a result.
    /// End actions reach <i>the same people</i> from all of the run's steps, its escalation's included (U14: <i>resolved</i> to all who were told).
    /// </summary>
    public static async Task RunEndAsync(PnmtdDbContext db, ILogicActionRunner runner, LogicRunEntity run, LogicDefinition definition,
        LogicActionContext context, CancellationToken ct)
    {
        var start = LogicRunItems.Steps(run.Steps);
        var end = LogicRunItems.Steps(run.EndSteps);
        if (end.Count == 0 && definition.Actions.Any(a => a.Kind == LogicActionKind.BoardMessage && a.WithdrawWhenOver))
        {
            var board = definition.Actions.Select((a, i) => (a, i)).First(x => x.a.Kind == LogicActionKind.BoardMessage && x.a.WithdrawWhenOver).i;
            IReadOnlyList<LogicStepResult> withdrawn;
            try
            {
                withdrawn = await runner.WithdrawAsync(context, definition, start, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                withdrawn = [Failure(LogicActionKind.BoardMessage, board, 0, $"Withdrawing failed: {e.Message}")];
            }
            end.AddRange(withdrawn.Select(w => Normalize(w, LogicActionKind.BoardMessage, w.Index, 0)));
            run.EndSteps = LogicRunItems.Write(end);
            await db.SaveChangesAsync(ct);
        }
        for (var i = 0; i < definition.EndActions.Count; i++)
        {
            var index = i;
            var action = definition.EndActions[index];
            if (end.Any(s => s.Index == index && s.Kind == action.Kind && s.Kind != LogicActionKind.BoardMessage))
            {
                continue;
            }
            var result = action.Kind == LogicActionKind.BoardMessage
                ? Normalize(new LogicStepResult { Outcome = LogicStepOutcome.Skipped, Detail = "A board message is not an end action: the board action withdraws it." },
                    action.Kind, index, 0)
                : await CallAsync(() => runner.RunEndAsync(context, action, index, start, ct), action.Kind, index, 0, ct);
            end.Add(result);
            run.EndSteps = LogicRunItems.Write(end);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>One call of the runner: its result, or <i>failed</i> with the exception's message. A stop of the host is no failure.</summary>
    public static async Task<LogicStepResult> CallAsync(Func<Task<LogicStepResult>> call, LogicActionKind kind, int index, int step, CancellationToken ct)
    {
        try
        {
            return Normalize(await call(), kind, index, step);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return Failure(kind, index, step, e.Message);
        }
    }

    private static LogicStepResult Failure(LogicActionKind kind, int index, int step, string why) => new()
    {
        Index = index, Kind = kind, Outcome = LogicStepOutcome.Failed, Detail = LogicTexts.Cut(why, MaxDetail), At = Clock.UtcNow, Step = step,
    };

    private static LogicStepResult Normalize(LogicStepResult result, LogicActionKind kind, int index, int step) => result with
    {
        Index = index,
        Kind = kind,
        Step = step,
        At = result.At == default ? Clock.UtcNow : result.At,
        Detail = LogicTexts.Cut(result.Detail ?? "", MaxDetail),
    };

    /// <summary>An <i>each time</i> run's state from its actions' results.</summary>
    public static LogicRunState Outcome(IEnumerable<LogicStepResult> steps)
    {
        var start = steps.Where(s => s.Step == 0).ToList();
        return start.Any(s => s.Outcome == LogicStepOutcome.Failed) ? LogicRunState.Failed
            : start.Any(s => s.Outcome == LogicStepOutcome.Nobody) ? LogicRunState.Nobody
            : LogicRunState.Done;
    }

    /// <summary>The run's line for a failed or nobody outcome: the first such step's kind and reason.</summary>
    public static string? Why(IEnumerable<LogicStepResult> steps)
    {
        var bad = steps.FirstOrDefault(s => s.Outcome == LogicStepOutcome.Failed) ?? steps.FirstOrDefault(s => s.Outcome == LogicStepOutcome.Nobody);
        return bad is null ? null : LogicTexts.Cut($"{bad.Kind} {(bad.Outcome == LogicStepOutcome.Failed ? "failed" : "reached nobody")}: {bad.Detail}", MaxDetail);
    }

    /// <summary>The escalating action (§4.5): the first Pushover or e-mail action with <see cref="LogicAction.EscalateEveryMinutes"/>.</summary>
    public static (LogicAction Action, int Index)? Escalating(LogicDefinition definition) =>
        definition.Actions.Select((a, i) => (a, i))
            .Where(x => x.a.Kind is LogicActionKind.Pushover or LogicActionKind.Email && x.a.EscalateEveryMinutes is > 0)
            .Select(x => ((LogicAction, int)?)(x.a, x.i)).FirstOrDefault();

    /// <summary>Updates the logic's last run (§8.1): its time and state when it starts, its state when it changes while it is still the last.</summary>
    public static Task StartedAsync(PnmtdDbContext db, LogicRunEntity run, CancellationToken ct) => run.Test ? Task.CompletedTask
        : db.Logics.Where(l => l.Id == run.LogicId)
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.LastRunAt, run.StartedAt).SetProperty(l => l.LastOutcome, run.State), ct);

    public static Task ChangedAsync(PnmtdDbContext db, LogicRunEntity run, CancellationToken ct) => run.Test ? Task.CompletedTask
        : db.Logics.Where(l => l.Id == run.LogicId && l.LastRunAt == run.StartedAt)
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.LastOutcome, run.State), ct);

    /// <summary>Whole microseconds, as PostgreSQL keeps them: a time written and compared again stays equal.</summary>
    public static DateTime Micro(DateTime utc) => new(utc.Ticks - utc.Ticks % 10, DateTimeKind.Utc);
}
