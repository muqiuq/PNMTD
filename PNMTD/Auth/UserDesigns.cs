namespace PNMTD.Auth;

/// <summary>
/// The designs a person may choose for the admin UI (docs/user-designs-plan.md §4, §5), in the picker's order, without Default (stored
/// as null). <c>PNMTD.WebUI/src/design/catalogue.ts</c> holds the same, and a test compares them.
/// </summary>
public static class UserDesigns
{
    /// <summary>The id the picker sends for Default.</summary>
    public const string Default = "default";

    public static readonly IReadOnlyList<string> Ids =
    [
        "panag-classic", "dark", "high-contrast", "high-contrast-dark", "slay", "switzerland", "terminal", "brasil", "atomic-age", "wtf",
        "suse", "win95", "winxp", "ubuntu", "amiga", "aqua", "solaris-cde", "blueprint", "game-boy-pocket", "peach-melba",
    ];

    /// <summary>What is stored for <paramref name="id"/>: null for Default (null, empty, <c>default</c>), else the id; <paramref name="known"/> false for any other.</summary>
    public static string? Normalize(string? id, out bool known)
    {
        var trimmed = id?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed == Default)
        {
            known = true;
            return null;
        }
        known = Ids.Contains(trimmed, StringComparer.Ordinal);
        return known ? trimmed : null;
    }
}
