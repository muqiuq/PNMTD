using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;
using PNMTD.Services.Events;

namespace PNMTD.Logics;

/// <summary>
/// The system sensor <i>Logic</i> (docs/logic-plan.md §7.5) on the host PNMT, created with the first logic and written on a change only, as
/// <see cref="Rollouts.RolloutSensor"/> is. It judges each enabled logic's <b>last run that did something</b>: a run that only waited,
/// ended before its wait, didn't meet a condition or fell in the cooldown neither makes nor clears a problem, so a failure stays until
/// the logic's next real run goes well (or the logic is switched off).
/// <list type="bullet">
/// <item><b>220</b> (<see cref="PNMTStatusCodes.SYSTEM_OK"/>): every such run went well.</item>
/// <item><b>939</b> (<see cref="PNMTStatusCodes.LOGIC_WARNING"/>): a run reached nobody (<i>if nobody is available: warn</i>), an action
///   or end action failed, the logic was throttled, a chain looped or went too deep, or an event was too old to act on. The message names
///   each logic and what went wrong.</item>
/// <item><b>439</b> (<see cref="PNMTStatusCodes.LOGIC_FAILED"/>): the same, when one of them reached nobody with <i>if nobody is
///   available: fail</i>. <i>Nothing</i> makes no problem; <i>the same people</i> of an end action follows its start and makes none either.</item>
/// </list>
/// Its own events are never handed over to logic (§6).
/// </summary>
public sealed class LogicSensor(IDbContextFactory<PnmtdDbContext> dbs, SystemSensors sensors)
{
    public const string Quiet = "Every logic's last run went well.";
    public const string NoneOn = "No logic is on.";

    /// <summary>States that did nothing: they neither make nor clear a problem.</summary>
    public static readonly LogicRunState[] Neutral = [LogicRunState.Waiting, LogicRunState.EndedBeforeWait, LogicRunState.NotMet, LogicRunState.Cooldown];

    private readonly SemaphoreSlim gate = new(1, 1);
    private (int Code, string Message)? written;

    public async Task RefreshAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            var (code, message) = await StateAsync(db, ct);
            if (written == (code, message))
            {
                return;
            }
            if (written is null)
            {
                // Since the start: nothing before the first logic, and nothing the sensor says already.
                if (!await db.Logics.AnyAsync(ct))
                {
                    return;
                }
                if (await sensors.LastAsync(SystemSensorKeys.Logic, ct) is { } last && last.Code == code && last.Message == message)
                {
                    written = (code, message);
                    return;
                }
            }
            await sensors.WriteAsync(SystemSensorKeys.Logic, code, message, ct);
            written = (code, message);
        }
        finally
        {
            gate.Release();
        }
    }

    public static async Task<(int Code, string Message)> StateAsync(PnmtdDbContext db, CancellationToken ct)
    {
        var logics = await db.Logics.AsNoTracking().Where(l => l.Enabled).OrderBy(l => l.Position).ThenBy(l => l.Name)
            .Select(l => new { l.Id, l.Name }).ToListAsync(ct);
        if (logics.Count == 0)
        {
            return (PNMTStatusCodes.SYSTEM_OK, NoneOn);
        }
        var ids = logics.Select(l => l.Id).ToArray();
        var neutral = Neutral.Select(s => (int)s).ToArray();
        var lastIds = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT ON (r."LogicId") r."Id" AS "Value"
            FROM logic_runs r
            WHERE r."LogicId" = ANY({ids}) AND NOT r."Test" AND NOT (r."State" = ANY({neutral}))
            ORDER BY r."LogicId", r."StartedAt" DESC
            """).ToListAsync(ct);
        var runs = await db.LogicRuns.AsNoTracking().Where(r => lastIds.Contains(r.Id)).ToDictionaryAsync(r => r.LogicId, ct);
        var lines = new List<string>();
        var fail = false;
        foreach (var logic in logics)
        {
            if (!runs.TryGetValue(logic.Id, out var run))
            {
                continue;
            }
            var problems = Problems(run);
            if (problems.Count == 0)
            {
                continue;
            }
            fail |= problems.Any(p => p.Fail);
            lines.Add($"Logic \"{logic.Name}\": {string.Join("; ", problems.Select(p => p.What).Distinct())}.");
        }
        if (lines.Count == 0)
        {
            return (PNMTStatusCodes.SYSTEM_OK, Quiet);
        }
        return (fail ? PNMTStatusCodes.LOGIC_FAILED : PNMTStatusCodes.LOGIC_WARNING, LogicTexts.Cut(string.Join(" ", lines), 1900));
    }

    /// <summary>What went wrong in a run, each with whether it fails the sensor (§5.2 <i>fail</i>) or warns.</summary>
    public static IReadOnlyList<(bool Fail, string What)> Problems(LogicRunEntity run)
    {
        var problems = new List<(bool, string)>();
        switch (run.State)
        {
            case LogicRunState.Throttled:
                problems.Add((false, "throttled (too many runs in the last hour)"));
                break;
            case LogicRunState.Loop:
                problems.Add((false, run.Detail ?? "a loop"));
                break;
            case LogicRunState.TooDeep:
                problems.Add((false, run.Detail ?? "a chain too deep"));
                break;
            case LogicRunState.TooOld:
                problems.Add((false, "an event was too old to act on"));
                break;
        }
        var definition = LogicDefinitionShape.Read(run.Definition);
        var steps = LogicRunItems.Steps(run.Steps);
        var end = LogicRunItems.Steps(run.EndSteps);
        foreach (var step in steps)
        {
            var action = step.Index >= 0 && step.Index < definition.Actions.Count ? definition.Actions[step.Index] : null;
            Add(problems, step, action, false);
        }
        foreach (var step in end)
        {
            var actions = step.Kind == LogicActionKind.BoardMessage ? definition.Actions : definition.EndActions;
            var action = step.Index >= 0 && step.Index < actions.Count ? actions[step.Index] : null;
            Add(problems, step, action, step.Kind != LogicActionKind.BoardMessage);
        }
        if (run.State == LogicRunState.Failed && steps.Count == 0)
        {
            problems.Add((false, $"failed: {run.Detail ?? "an error"}"));
        }
        return problems;
    }

    private static void Add(List<(bool, string)> problems, LogicStepResult step, LogicAction? action, bool end)
    {
        var what = $"{(end ? "the end action " : "")}{Kind(step.Kind)}";
        var detail = string.IsNullOrWhiteSpace(step.Detail) ? "" : $" ({step.Detail.TrimEnd('.')})";
        if (step.Outcome == LogicStepOutcome.Failed)
        {
            problems.Add((false, $"{what} failed{detail}"));
        }
        else if (step.Outcome == LogicStepOutcome.Nobody)
        {
            var who = action?.Who;
            if (who is { Kind: LogicWhoKind.Same } || who?.IfNobody == LogicIfNobody.Nothing)
            {
                return;
            }
            problems.Add((who?.IfNobody == LogicIfNobody.Fail, $"{what} reached nobody{detail}"));
        }
    }

    private static string Kind(LogicActionKind kind) => kind switch
    {
        LogicActionKind.BoardMessage => "board message",
        LogicActionKind.LoungeMessage => "lounge message",
        LogicActionKind.Pushover => "Pushover",
        LogicActionKind.Email => "e-mail",
        LogicActionKind.Address => "address",
        LogicActionKind.SensorEvent => "event on a sensor",
        LogicActionKind.Acknowledge => "acknowledge",
        LogicActionKind.ChecklistRun => "checklist run",
        LogicActionKind.RedmineTicket => "Redmine ticket",
        LogicActionKind.LoungeLine => "lounge line",
        _ => kind.ToString(),
    };
}
