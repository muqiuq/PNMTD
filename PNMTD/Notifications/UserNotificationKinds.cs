using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Notifications;

/// <summary>
/// Something a person can be told about their own work (docs/knowledge-base-extensions-plan.md §10.1): its key, its label and help on
/// <i>Account → Notifications</i>, the right the recipient must hold when it is sent, and whether e-mail is on by default.
/// </summary>
public sealed record UserNotificationKind(string Key, string Label, string Help, Area Area, Level Level, bool EmailByDefault,
    Func<IConfiguration, bool>? Available = null)
{
    /// <summary>Whether the deployment has the kind now: the licences' only while <c>Licenses__Enabled</c> is on (docs/licences-plan.md §13.2).</summary>
    public bool IsAvailable(IConfiguration configuration) => Available?.Invoke(configuration) ?? true;

    /// <summary>
    /// Whether someone with these rights may get it: <see cref="Level"/> <c>None</c> needs no right, as a checklist run's assignee fills it
    /// without one (docs/checklists-plan.md §10.1).
    /// </summary>
    public bool AllowedFor(UserRights rights) => Level == Level.None || rights.Has(Area, Level);

    /// <summary>
    /// Whether <i>Account → Notifications</i> offers it: a kind of <see cref="Level"/> <c>None</c> to whoever can get one, someone with any
    /// level of its area or <paramref name="concerned"/> (for the checklists: in the availability plan, or a run was theirs).
    /// </summary>
    public bool OfferedTo(UserRights rights, bool concerned) =>
        Level == Level.None ? rights.IsAdmin || rights.Levels.ContainsKey(Area) || concerned : rights.Has(Area, Level);
}

/// <summary>The catalog, in code: adding a kind needs no migration and no column on <c>users</c>.</summary>
public static class UserNotificationKinds
{
    public const string KbLiked = "kb.liked";
    public const string KbUsed = "kb.used";

    // Licences & services (docs/licences-plan.md §5.5): the owner's notices, and the ones about items nobody owns.
    public const string LicenseWarning = "license.warning";
    public const string LicenseReview = "license.review";
    public const string LicenseUnowned = "license.unowned";

    // Checklists (docs/checklists-plan.md §7.1): one's own runs, which one fills without a right, and the owner's problems.
    public const string ChecklistOpens = "checklist.opens";
    public const string ChecklistDueSoon = "checklist.due";
    public const string ChecklistOverdue = "checklist.overdue";
    public const string ChecklistProblem = "checklist.problem";

    public static readonly IReadOnlyList<UserNotificationKind> All =
    [
        new(KbLiked, "Someone liked a page I wrote", "Pages you created or edited.", Area.KnowledgeBase, Level.View, true),
        new(KbUsed, "Someone used a page I wrote to solve a problem", "Pages you created or edited, with the note they wrote, if any.",
            Area.KnowledgeBase, Level.View, true),
        new(LicenseWarning, "Licences and services I own: warnings",
            "When one of yours goes bad (it is about to expire, its cancellation deadline is near, it expired, its end of life is near or has passed, more seats are used than bought), a reminder a few days before the date, and when it renewed by itself.",
            Area.Licenses, Level.View, true, Licenses.LicenseSetup.Enabled),
        new(LicenseReview, "Licences and services I own: reviews due", "When a review of one of yours falls due.",
            Area.Licenses, Level.View, true, Licenses.LicenseSetup.Enabled),
        new(LicenseUnowned, "Licences and services nobody owns: warnings",
            "The same warnings, for the licences and services without an owner: for whoever looks after the contracts.",
            Area.Licenses, Level.Edit, false, Licenses.LicenseSetup.Enabled),
        new(ChecklistOpens, "A checklist of mine opens", "When a run of a checklist you are to fill opens, with its deadline.",
            Area.Checklists, Level.None, false),
        new(ChecklistDueSoon, "A checklist of mine is due soon", "A reminder before the deadline of a run you are to fill, unless it is done.",
            Area.Checklists, Level.None, true),
        new(ChecklistOverdue, "A checklist is overdue", "At the deadline of a run you are to fill, and when you are next in line after someone else's deadline passed.",
            Area.Checklists, Level.None, true),
        new(ChecklistProblem, "A checklist I own has a problem", "When a run of a checklist you own is done with problems, with the problems.",
            Area.Checklists, Level.View, true),
    ];

    public static UserNotificationKind? Find(string key) => All.FirstOrDefault(k => k.Key == key);
}

/// <summary>A batch of one kind for one person (§10.4): the rows that go out as one e-mail.</summary>
public sealed record UserNotificationBatch(UserNotificationKind Kind, Guid UserId, string UserName, Guid? SubjectId, IReadOnlyList<UserNotificationEntity> Rows);

/// <summary>
/// A batch's e-mail: <see cref="Purpose"/> names it in the notification log; <see cref="Because"/> tells the person why they got it
/// (<i>you wrote or edited KB-42</i>).
/// </summary>
public sealed record RenderedNotification(string Subject, string Body, string Purpose, string Because);

/// <summary>Writes a kind's e-mail from a batch and the subject as it is now; null when there is nothing left to say.</summary>
public interface IUserNotificationRenderer
{
    string Kind { get; }

    Task<RenderedNotification?> RenderAsync(PnmtdDbContext db, UserNotificationBatch batch, string? baseUrl, CancellationToken ct);
}
