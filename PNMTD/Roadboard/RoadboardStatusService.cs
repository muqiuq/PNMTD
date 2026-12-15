using Microsoft.EntityFrameworkCore;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Models.Db;

namespace PNMTD.Roadboard;

/// <summary>Who sets the status line through <see cref="RoadboardStatusService.SetByCookieAsync"/>: Cookie with its decision, case and approver.</summary>
public sealed record RoadStatusByCookie(long? DecisionId, Guid? CaseId, Guid? ApprovedById, string? ApprovedByName, AuditWho Who);

/// <summary>
/// The status line (docs/roadboard-plan.md §8): one value, empty most of the time. A person with <i>Roadboard: Message</i> sets and clears
/// it; Cookie sets it through its action, never over a person's line that hasn't ended, and its own lines end within 24 hours.
/// </summary>
public sealed class RoadboardStatusService(PnmtdDbContext db, IHttpContextAccessor accessor)
{
    public static readonly TimeSpan CookieDefault = TimeSpan.FromHours(4);
    public static readonly TimeSpan CookieMax = TimeSpan.FromHours(24);

    public static readonly RoadStatusItem Empty = new(null, BoardMessageKind.Information, null, RoadStatusSource.Person, null, null);

    /// <summary>The line as phones show it: empty when it has no text, or its end has passed.</summary>
    public async Task<RoadStatusItem> CurrentAsync(CancellationToken ct)
    {
        var row = await db.RoadboardStatus.AsNoTracking().SingleOrDefaultAsync(s => s.Id == RoadboardStatusEntity.SingletonId, ct);
        return Item(row);
    }

    public static RoadStatusItem Item(RoadboardStatusEntity? row) =>
        row?.Text is null || row.Until is { } until && until <= Clock.UtcNow
            ? Empty
            : new RoadStatusItem(row.Text, row.Kind, row.Until, row.Source, row.SetAt, row.SetByName);

    public async Task<RoadStatusDetail> DetailAsync(CancellationToken ct)
    {
        var history = await db.AuditLog.AsNoTracking()
            .Where(a => a.EventType == AuditEvents.RoadboardStatusSet || a.EventType == AuditEvents.RoadboardStatusCleared)
            .OrderByDescending(a => a.CreatedAt).Take(20)
            .Select(a => new RoadStatusChange(a.CreatedAt, a.Actor == AuditActor.Cookie ? "Cookie" : a.Username, a.Detail ?? a.EventType)).ToListAsync(ct);
        return new RoadStatusDetail(await CurrentAsync(ct), history);
    }

    private static string Text(string? text)
    {
        var line = string.Join(' ', (text ?? "").Replace("\0", "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        new ApiValidator().Check(line.Length is > 0 and <= RoadboardStatusEntity.MaxText, "text", $"1 to {RoadboardStatusEntity.MaxText} characters.")
            .ThrowIfInvalid();
        return line;
    }

    /// <summary>A person's line (§8.2): replaces any line, Cookie's included.</summary>
    public async Task<RoadStatusItem> SetAsync(RoadStatusRequest request, CancellationToken ct)
    {
        var text = Text(request.Text);
        new ApiValidator()
            .Check(Enum.IsDefined(request.Kind), "kind", "Alert, warning, maintenance, information or success.")
            .Check(request.Until is null || request.Until > Clock.UtcNow, "until", "An end in the future, or none.")
            .ThrowIfInvalid();
        var user = accessor.HttpContext?.User;
        var row = await RowAsync(ct);
        row.Text = text;
        row.Kind = request.Kind;
        row.Until = request.Until is { } u ? Clock.AsUtc(u) : null;
        row.Source = RoadStatusSource.Person;
        row.SetAt = Clock.UtcNow;
        row.SetBy = user?.UserId();
        row.SetByName = user?.FindFirst(SessionClaims.DisplayName)?.Value ?? user?.Identity?.Name;
        row.DecisionId = null;
        row.CaseId = null;
        row.ApprovedById = null;
        row.ApprovedByName = null;
        AuditLog.Target(AuditTarget.Of(AuditTargets.Roadboard, "status", "Status line"));
        AuditLog.Summary($"{request.Kind}: \"{text}\"{Ends(row.Until)}");
        await db.SaveChangesAsync(ct);
        return Item(row);
    }

    public async Task ClearAsync(CancellationToken ct)
    {
        var row = await RowAsync(ct);
        var was = row.Text;
        row.Text = null;
        row.Until = null;
        row.SetAt = Clock.UtcNow;
        row.SetBy = accessor.HttpContext?.User.UserId();
        row.SetByName = accessor.HttpContext?.User.Identity?.Name;
        AuditLog.Target(AuditTarget.Of(AuditTargets.Roadboard, "status", "Status line"));
        AuditLog.Summary(was is null ? "cleared (it was empty)" : $"cleared: \"{was}\"");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Cookie's line (§8.3): refused over a person's line that hasn't ended; ends within 24 hours (4 h when not given). An <i>all clear</i>
    /// (Success) from the case that set the line replaces it for an hour. Audited with Cookie as the actor.
    /// </summary>
    public async Task<RoadStatusItem> SetByCookieAsync(string text, BoardMessageKind kind, TimeSpan? duration, RoadStatusByCookie by, CancellationToken ct)
    {
        var line = Text(text);
        var row = await RowAsync(ct);
        var current = Item(row);
        if (current.Text is not null && current.Source == RoadStatusSource.Person)
        {
            throw ApiException.Conflict("person_status", "A person's status line is up; Cookie doesn't replace it.");
        }
        var length = kind == BoardMessageKind.Success && row.Source == RoadStatusSource.Cookie && row.CaseId == by.CaseId && by.CaseId is not null
            ? TimeSpan.FromHours(1)
            : duration is { } d && d > TimeSpan.Zero ? (d > CookieMax ? CookieMax : d) : CookieDefault;
        row.Text = line;
        row.Kind = kind;
        row.Until = Clock.UtcNow + length;
        row.Source = RoadStatusSource.Cookie;
        row.SetAt = Clock.UtcNow;
        row.SetBy = null;
        row.SetByName = "Cookie";
        row.DecisionId = by.DecisionId;
        row.CaseId = by.CaseId;
        row.ApprovedById = by.ApprovedById;
        row.ApprovedByName = by.ApprovedByName;
        AuditLog.Record(db, AuditEvents.RoadboardStatusSet,
            $"{kind}: \"{line}\"{Ends(row.Until)}" + (by.ApprovedByName is { } approver ? $"; approved by {approver}" : ""), by.Who,
            AuditTarget.Of(AuditTargets.Roadboard, "status", "Status line"));
        await db.SaveChangesAsync(ct);
        return Item(row);
    }

    private async Task<RoadboardStatusEntity> RowAsync(CancellationToken ct)
    {
        var row = await db.RoadboardStatus.SingleOrDefaultAsync(s => s.Id == RoadboardStatusEntity.SingletonId, ct);
        if (row is null)
        {
            db.RoadboardStatus.Add(row = new RoadboardStatusEntity());
        }
        return row;
    }

    private static string Ends(DateTime? until) => until is { } u ? $", until {Clock.ToLocal(u):dd.MM.yyyy HH:mm}" : ", until cleared";
}
