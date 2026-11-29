using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Boards;
using PNMTD.Cookie.Lounge;
using PNMTD.Lib.Helper;

namespace PNMTD.Logics;

public sealed partial class LogicActionRunner
{
    /// <summary>
    /// A board message (§4.3) through <see cref="BoardMessageService.SendAsync"/>, with the source Logic and the run's id: one message per
    /// board, so a board that is off, has messages off or 10 open (409) fails for itself and the others still get it. <i>All boards</i> are
    /// the ones that show messages now. Done when every board got it; Failed when one refused (the others' messages are on the result);
    /// Skipped when every board chosen was deleted.
    /// </summary>
    private async Task<LogicStepResult> BoardAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BoardMessageService>();
        var boards = (await service.TargetsAsync(ct)).ToDictionary(b => b.Id);
        var ids = Targets(action, boards);
        if (ids.Count == 0)
        {
            return action.AllBoards
                ? Result(index, action, LogicStepOutcome.Failed, "Board: no board shows messages.")
                : Result(index, action, LogicStepOutcome.Skipped, "Board: no board chosen.");
        }
        var title = Title(c, action, end, LogicTextTarget.Board, BoardMessageService.MaxTitle);
        var text = Text(c, action, end, LogicTextTarget.Board, BoardMessageService.MaxText);
        var seconds = Seconds(action, service.MaxSeconds, c.Test);
        var kind = action.BoardKind ?? BoardMessageKind.Alert;
        var sender = new BoardMessageSender(BoardMessageSource.Logic, null, $"Logic: {c.LogicName}", Who(c));
        var sent = new List<Guid>();
        var parts = new List<string>();
        var failed = 0;
        foreach (var id in ids)
        {
            if (!boards.TryGetValue(id, out var board))
            {
                parts.Add("a deleted board (skipped)");
                continue;
            }
            try
            {
                var item = await service.SendAsync(new BoardMessageRequest
                {
                    BoardIds = [id], Kind = kind, Title = title, Text = text.Length == 0 ? null : text, Seconds = seconds,
                }, sender, ct, c.RunId);
                sent.Add(item.Id);
                parts.Add($"{board.Name} ✓");
            }
            catch (ApiException e)
            {
                failed++;
                parts.Add($"{board.Name} ✗ ({Clause(e.Message)})");
            }
        }
        var outcome = failed > 0 ? LogicStepOutcome.Failed : sent.Count > 0 ? LogicStepOutcome.Done : LogicStepOutcome.Skipped;
        return Result(index, action, outcome, $"Board: {string.Join(", ", parts)}") with { BoardMessageIds = sent };
    }

    /// <summary>The boards a board action goes to: those chosen, or every board that shows messages now.</summary>
    private static List<Guid> Targets(LogicAction action, IReadOnlyDictionary<Guid, BoardMessageService.Target> boards) => action.AllBoards
        ? boards.Values.Where(b => b.Enabled && b.ShowsMessages).Select(b => b.Id).ToList()
        : action.BoardIds.Distinct().ToList();

    /// <summary>How long a box stays: 10 s to Boards:MessageMaxMinutes, an hour by default, a test's at most 60 s (§8.3).</summary>
    public static int Seconds(LogicAction action, int maxSeconds, bool test)
    {
        var seconds = Math.Clamp(action.Seconds ?? Math.Min(DefaultSeconds, maxSeconds), BoardMessageService.MinSeconds, Math.Max(BoardMessageService.MinSeconds, maxSeconds));
        return test ? Math.Min(seconds, TestSeconds) : seconds;
    }

    /// <summary>
    /// When it's over (§4.4): this run's messages of board actions with <i>withdraw when it's over</i> that are still open, withdrawn on
    /// every board. One result per board action: Done when something was withdrawn, Skipped when they had all ended already.
    /// </summary>
    public async Task<IReadOnlyList<LogicStepResult>> WithdrawAsync(LogicActionContext context, LogicDefinition definition, IReadOnlyList<LogicStepResult> start,
        CancellationToken ct)
    {
        var groups = start.Where(r => r.Kind == LogicActionKind.BoardMessage && r.BoardMessageIds.Count > 0 && r.Index >= 0 && r.Index < definition.Actions.Count
                && definition.Actions[r.Index] is { Kind: LogicActionKind.BoardMessage, WithdrawWhenOver: true })
            .GroupBy(r => r.Index).ToList();
        if (groups.Count == 0)
        {
            return [];
        }
        var results = new List<LogicStepResult>();
        await using var scope = scopes.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BoardMessageService>();
        foreach (var group in groups)
        {
            var action = definition.Actions[group.Key];
            results.Add(await GuardAsync(action, group.Key, 0, ct, async () =>
            {
                var ids = group.SelectMany(r => r.BoardMessageIds).Distinct().ToList();
                var now = Clock.UtcNow;
                await using var db = await dbs.CreateDbContextAsync(ct);
                var open = await db.BoardMessages.AsNoTracking().Where(m => ids.Contains(m.Id) && m.WithdrawnAt == null && m.EndsAt > now)
                    .OrderBy(m => m.SentAt).Select(m => m.Id).ToListAsync(ct);
                var withdrawn = new List<Guid>();
                var names = new List<string>();
                foreach (var id in open)
                {
                    try
                    {
                        var item = await service.WithdrawAsync(id, null, $"Logic: {context.LogicName}", Who(context), ct);
                        withdrawn.Add(id);
                        names.AddRange(item.Boards.Select(b => b.Name));
                    }
                    catch (ApiException)
                    {
                        // Ended or withdrawn by hand meanwhile.
                    }
                }
                return withdrawn.Count > 0
                    ? Result(group.Key, action, LogicStepOutcome.Done, $"Board: withdrawn from {string.Join(", ", names.Distinct())}") with { BoardMessageIds = withdrawn }
                    : Result(group.Key, action, LogicStepOutcome.Skipped, "Board: nothing to withdraw, the messages ended already.");
            }));
        }
        return results;
    }

    /// <summary>
    /// A notice in the lounge (§4.7), plain text, its kind Information by default: posted by <see cref="ILogicLounge.PostAsync"/>, whose
    /// outcome it is (Skipped while the lounge is closed, Failed when the hour is full).
    /// </summary>
    private async Task<LogicStepResult> LoungeAsync(LogicActionContext c, LogicAction action, int index, bool end, CancellationToken ct)
    {
        var title = Title(c, action, end, LogicTextTarget.Lounge, MaxLoungeTitle);
        var text = Text(c, action, end, LogicTextTarget.Lounge, LoungeService.MaxMessageChars);
        var kind = action.BoardKind ?? BoardMessageKind.Information;
        var posted = await lounge.PostAsync(new LoungeNotice(c.LogicId, c.LogicName, c.RunId, c.Event.SensorId, kind, title, text, action.ForVoices, c.Test), ct);
        var detail = posted.Outcome == LogicStepOutcome.Done
            ? $"Lounge: {kind} \"{title}\"{(action.ForVoices ? ", the voices may take it up" : "")}"
            : $"Lounge: {Clause(posted.Detail)}";
        return Result(index, action, posted.Outcome, detail) with { LoungeMessageId = posted.MessageId };
    }

    /// <summary>
    /// When it's over (§4.7): a line under the notice the run posted. Skipped without a notice, while the lounge is closed, and with
    /// <see cref="LogicStepResult.Removed"/> when an admin removed the notice.
    /// </summary>
    private async Task<LogicStepResult> LoungeLineAsync(LogicActionContext c, LogicAction action, int index, IReadOnlyList<LogicStepResult> start, CancellationToken ct)
    {
        var notices = start.Where(r => r.Kind == LogicActionKind.LoungeMessage && r.LoungeMessageId is not null && !r.Removed)
            .Select(r => r.LoungeMessageId!.Value).Distinct().ToList();
        if (notices.Count == 0)
        {
            return Result(index, action, LogicStepOutcome.Skipped, "Lounge: the run posted no notice to add a line under.");
        }
        if (await lounge.ClosedAsync(ct) is { } closed)
        {
            return Result(index, action, LogicStepOutcome.Skipped, $"Lounge: {Clause(closed)}.");
        }
        var text = Text(c, action, true, LogicTextTarget.Lounge, LoungeService.MaxMessageChars);
        long? line = null;
        var removed = false;
        var failed = new List<string>();
        foreach (var notice in notices)
        {
            var r = await lounge.EndLineAsync(notice, c.RunId, text, ct);
            switch (r.Outcome)
            {
                case LogicStepOutcome.Done:
                    line ??= r.MessageId;
                    break;
                case LogicStepOutcome.Skipped:
                    removed = true;
                    break;
                default:
                    failed.Add(Clause(r.Detail));
                    break;
            }
        }
        if (failed.Count > 0)
        {
            return Result(index, action, LogicStepOutcome.Failed, $"Lounge: {string.Join("; ", failed)}") with { LoungeMessageId = line, Removed = removed };
        }
        return line is not null
            ? Result(index, action, LogicStepOutcome.Done, $"Lounge: \"{text}\" under the notice") with { LoungeMessageId = line, Removed = removed }
            : Result(index, action, LogicStepOutcome.Skipped, "Lounge: the notice was removed, so no line under it.") with { Removed = true };
    }
}
