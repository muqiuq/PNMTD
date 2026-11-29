using PNMTD.Cookie.Lounge;

namespace PNMTD.Logics;

/// <summary>
/// The lounge as the actions see it (§4.7): posting a notice, its end line, and whether the room takes posts. A seam over
/// <see cref="LoungeNotices"/>, so the actions can be tested without the room.
/// </summary>
public interface ILogicLounge
{
    Task<LoungeNoticeResult> PostAsync(LoungeNotice notice, CancellationToken ct);

    /// <summary>A line under the notice; <see cref="LogicStepOutcome.Skipped"/> when an admin removed the notice or the lounge is closed.</summary>
    Task<LoungeNoticeResult> EndLineAsync(long noticeId, Guid runId, string text, CancellationToken ct);

    /// <summary>Null when the lounge takes posts; else why not ("the lounge is closed").</summary>
    Task<string?> ClosedAsync(CancellationToken ct);
}

/// <summary>The lounge's own notices (<see cref="LoungeNotices"/>), as the actions call them.</summary>
public sealed class LogicLounge(LoungeNotices notices) : ILogicLounge
{
    public Task<LoungeNoticeResult> PostAsync(LoungeNotice notice, CancellationToken ct) => notices.PostAsync(notice, ct);

    public Task<LoungeNoticeResult> EndLineAsync(long noticeId, Guid runId, string text, CancellationToken ct) => notices.EndLineAsync(noticeId, runId, text, ct);

    public Task<string?> ClosedAsync(CancellationToken ct) => notices.ClosedAsync(ct);
}
