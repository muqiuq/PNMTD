using System.Security.Claims;

namespace PNMTD.Auth;

/// <summary>
/// Who a request acts for (docs/fix-run1-plan.md §4.2): the signed-in user's id, username and display name, or nobody. The one reading
/// of the claims that <see cref="Audit.AuditWho"/>, <see cref="Locations.LocationActor"/> and <see cref="Services.Domain.UdpViews"/> use.
/// </summary>
public readonly record struct Actor(Guid? Id, string? Username, string? DisplayName)
{
    public static readonly Actor Nobody = new(null, null, null);

    public static Actor Of(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
        {
            return Nobody;
        }
        return new Actor(user.UserId(), user.Identity.Name is { Length: > 0 } name ? name : null,
            user.FindFirst(SessionClaims.DisplayName)?.Value is { Length: > 0 } display ? display : null);
    }

    public static Actor Of(HttpContext? http) => Of(http?.User);

    public static Actor Of(IHttpContextAccessor accessor) => Of(accessor.HttpContext);

    /// <summary>The display name, else the username; null for nobody.</summary>
    public string? Name => DisplayName ?? Username;

    /// <summary>"Anna Muster (amuster)", or the username alone when the display name is missing or the same.</summary>
    public string? Label => Username is null ? DisplayName
        : DisplayName is null || string.Equals(DisplayName, Username, StringComparison.Ordinal) ? Username
        : $"{DisplayName} ({Username})";
}
