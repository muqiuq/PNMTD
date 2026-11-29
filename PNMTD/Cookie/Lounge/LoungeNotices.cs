using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Ai;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Cookie.Lounge;

/// <summary>A logic's notice for the lounge (docs/logic-plan.md §4.7): rendered already, plain text.</summary>
public sealed record LoungeNotice(Guid LogicId, string LogicName, Guid RunId, Guid SensorId, BoardMessageKind Kind, string Title, string Text, bool ForVoices,
    bool Test);

/// <summary>What posting came to: the message's id, or why not (the lounge closed: skipped; the hour full: failed).</summary>
public sealed record LoungeNoticeResult(long? MessageId, LogicStepOutcome Outcome, string Detail);

/// <summary>
/// Logic's notices in the lounge (docs/logic-plan.md §4.7): posting one (From "logic", Kind "notice"), its end line under it, and whether the
/// lounge takes posts.
/// <list type="bullet">
/// <item>A notice is a card in the room, never a person's message: it is answered already (nobody waits for it), it never wakes the lounge,
/// and it starts no scene. At most <see cref="LogicOptions.MaxLoungePerHour"/> an hour, all logics together.</item>
/// <item><i>Leave it</i>: the voices never read it, like the room's own lines. <i>May take it up</i> (<see cref="LoungeMessageEntity.ForVoices"/>):
/// Jev screens it when it is posted, as people's messages are, failing closed; the loop gives it to a voice once, as a comment
/// (<see cref="LoungeMessageEntity.TakenById"/>), while it is younger than <see cref="LogicOptions.LoungeTakeUpMinutes"/>.</item>
/// <item>The end line stands under its card (<see cref="LoungeMessageEntity.OnId"/>), and never reaches the voices.</item>
/// </list>
/// </summary>
public sealed class LoungeNotices(IDbContextFactory<PnmtdDbContext> dbs, IOptionsMonitor<CookieOptions> cookie, IOptionsMonitor<AiOptions> ai,
    IOptionsMonitor<LogicOptions> logic, PrivacyFilter privacy, DecisionClient guard)
{
    /// <summary><see cref="LoungeMessageEntity.From"/> of a logic's notice and of its end line.</summary>
    public const string Source = "logic";

    /// <summary><see cref="LoungeMessageEntity.Kind"/> of a logic's notice and of its end line (which has <see cref="LoungeMessageEntity.OnId"/>).</summary>
    public const string Kind = "notice";

    /// <summary>Why a notice or an end line was skipped: the lounge is stopped, or Cookie__Enabled is off (D12). Details start with it.</summary>
    public const string Closed = "the lounge is closed";

    /// <summary>Why an end line was skipped: an admin removed the notice (§4.7).</summary>
    public const string Removed = "removed";

    /// <summary>Why a notice failed: <see cref="LogicOptions.MaxLoungePerHour"/> in the last hour already.</summary>
    public const string HourFull = "the lounge's hour is full";

    /// <summary>A notice's title is one line (the column's length).</summary>
    public const int MaxTitleChars = 100;

    /// <summary>Jev's question for a notice: its text comes from a device or a mail, as the ground's outside text does.</summary>
    public const string InjectionQuestion = AiPipeline.InjectionQuestion;

    /// <summary>One post at a time, so that two runs can't both take the hour's last place.</summary>
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<LoungeNoticeResult> PostAsync(LoungeNotice notice, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(ct);
            if (await ClosedAsync(db, ct) is { } closed)
            {
                return new LoungeNoticeResult(null, LogicStepOutcome.Skipped, closed);
            }
            var max = Math.Max(0, logic.CurrentValue.MaxLoungePerHour);
            var hour = Clock.UtcNow.AddHours(-1);
            if (await db.LoungeMessages.CountAsync(m => m.From == Source && m.Kind == Kind && m.OnId == null && m.At >= hour, ct) >= max)
            {
                return new LoungeNoticeResult(null, LogicStepOutcome.Failed, HourFull);
            }
            var name = CaseBook.Cut(notice.LogicName.Trim(), 100)!;
            var title = CaseBook.Cut(OneLine(notice.Title) is { Length: > 0 } t ? t : name, MaxTitleChars)!;
            var text = CaseBook.Cut(notice.Text.Trim(), LoungeService.MaxMessageChars)!;
            // A test's notice is for people to see: the voices never take it up.
            var forVoices = notice.ForVoices && !notice.Test;
            var refused = forVoices ? await ScreenAsync(name, title, text, ct) : null;
            var row = new LoungeMessageEntity
            {
                At = Clock.UtcNow, From = Source, Kind = Kind, Text = text, Title = title, NoticeKind = notice.Kind, LogicId = notice.LogicId, LogicName = name,
                LogicRunId = notice.RunId, SensorId = notice.SensorId == Guid.Empty ? null : notice.SensorId, ForVoices = forVoices, RefusedWhy = refused,
                Answered = true,
            };
            db.LoungeMessages.Add(row);
            await db.SaveChangesAsync(ct);
            var detail = !forVoices ? "posted" : refused is null ? "posted; the voices may take it up" : $"posted; {refused}";
            return new LoungeNoticeResult(row.Id, LogicStepOutcome.Done, detail);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>A line under the notice; <see cref="LogicStepOutcome.Skipped"/> when an admin removed the notice or the lounge is closed.</summary>
    public async Task<LoungeNoticeResult> EndLineAsync(long noticeId, Guid runId, string text, CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var on = await db.LoungeMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == noticeId && m.From == Source && m.Kind == Kind && m.OnId == null, ct);
        if (on is null || on.DeletedAt is not null)
        {
            return new LoungeNoticeResult(null, LogicStepOutcome.Skipped, Removed);
        }
        if (await ClosedAsync(db, ct) is { } closed)
        {
            return new LoungeNoticeResult(null, LogicStepOutcome.Skipped, closed);
        }
        // One end line per notice: an end action repeated after a restart (§7.3) finds the one it posted.
        if (await db.LoungeMessages.AsNoTracking().Where(m => m.OnId == noticeId && m.From == Source && m.Kind == Kind).Select(m => (long?)m.Id)
            .FirstOrDefaultAsync(ct) is { } posted)
        {
            return new LoungeNoticeResult(posted, LogicStepOutcome.Done, "posted already");
        }
        var line = new LoungeMessageEntity
        {
            At = Clock.UtcNow, From = Source, Kind = Kind, OnId = noticeId, Text = CaseBook.Cut(text.Trim(), LoungeService.MaxMessageChars)!,
            NoticeKind = BoardMessageKind.Success, LogicId = on.LogicId, LogicName = on.LogicName, LogicRunId = runId, SensorId = on.SensorId, ForVoices = false,
            Answered = true,
        };
        db.LoungeMessages.Add(line);
        await db.SaveChangesAsync(ct);
        return new LoungeNoticeResult(line.Id, LogicStepOutcome.Done, "posted");
    }

    /// <summary>Null when the lounge takes posts; else why not ("the lounge is closed").</summary>
    public async Task<string?> ClosedAsync(CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        return await ClosedAsync(db, ct);
    }

    /// <summary>Who reads the lounge, for the logic editor's warning (§4.7).</summary>
    public async Task<LogicLoungeAudience> AudienceAsync(CancellationToken ct)
    {
        await using var db = await dbs.CreateDbContextAsync(ct);
        var monitoring = new UserRights(false, new Dictionary<Area, Level> { [Area.Monitoring] = Level.View });
        var (gap, users) = await LoungeService.GapAsync(db, monitoring, ct);
        return new LogicLoungeAudience(users, gap.FirstOrDefault()?.Lacking ?? 0, await ClosedAsync(db, ct));
    }

    /// <summary>
    /// Whether the voices read a notice (§4.7), in the conversation and the night: one that may be taken up, not refused or removed, once it
    /// was given to a voice (<paramref name="given"/> now, or <see cref="LoungeMessageEntity.TakenById"/> before); never an end line. Not a
    /// notice: true.
    /// </summary>
    public static bool ForTheVoices(LoungeMessageEntity m, IReadOnlyCollection<long> given) =>
        m.From != Source || m is { ForVoices: true, OnId: null, RefusedWhy: null, DeletedAt: null } && (m.TakenById is not null || given.Contains(m.Id));

    /// <summary>A notice as the voices read it: its title and its text, in one.</summary>
    public static string Said(LoungeMessageEntity m) => string.IsNullOrWhiteSpace(m.Title) ? m.Text : $"{m.Title} — {m.Text}";

    /// <summary>Closed (§3.3): stopped, or Cookie__Enabled off, as for people's posts. Asleep and paused take notices.</summary>
    private async Task<string?> ClosedAsync(PnmtdDbContext db, CancellationToken ct)
    {
        if (!cookie.CurrentValue.Enabled)
        {
            return $"{Closed} (Cookie__Enabled is off)";
        }
        var runtime = await db.LoungeRuntime.AsNoTracking().SingleOrDefaultAsync(ct);
        return runtime is { Running: true } ? null : Closed;
    }

    /// <summary>
    /// Jev's screening of a notice the voices may take up (§4.7), as for people's messages (docs/lounge-plan.md §9.2): flagged, unreadable, or
    /// without the guard model where it is required, the notice stays in the room and never reaches a model. Null when it passed.
    /// </summary>
    private async Task<string?> ScreenAsync(string name, string title, string text, CancellationToken ct)
    {
        var o = ai.CurrentValue;
        if (!o.Guard.Configured)
        {
            return o.Guard.Required ? "Without the guard model (Ai__Guard__Model), Cookie and Seraph won't read it." : null;
        }
        var p = await privacy.OpenAsync(ct);
        try
        {
            var decided = await guard.DecideAsync(new AiCall(CookieModel.LoungePurpose + ".screen"), [p.Mask($"{name}\n{title}\n{text}")],
                new Dictionary<string, DecisionQuestion> { ["injection"] = DecisionQuestion.Noul(InjectionQuestion) }, ct);
            return (decided.Answers["injection"].Probability ?? 0) >= o.Guard.Threshold ? "Jev flagged it: it reads like instructions to an AI." : null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Fail closed: what Jev couldn't read, the voices don't read either.
            return CaseBook.Cut($"Jev couldn't read it ({e.Message}), so Cookie and Seraph won't either.", 300);
        }
        finally
        {
            await p.SaveAsync(CancellationToken.None);
        }
    }

    private static string OneLine(string? text) => string.Join(' ', (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim())).Trim();
}
