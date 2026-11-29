using PNMTD.Api.V1.Contracts;

namespace PNMTD.Checklists;

/// <summary>
/// What a revision changed from the one before (docs/checklists-plan.md §4.2): sections and items added, removed, moved and reworded,
/// and items whose other fields changed. By key, so a reworded item is the same item. An item counts as moved when it changed section,
/// or when it is out of the longest subsequence of its section's items that kept their order; sections alike.
/// </summary>
public static class ChecklistRevisionDiff
{
    public static IReadOnlyList<ChecklistRevisionChange> Compare(ChecklistContent before, ChecklistContent after)
    {
        var changes = new List<ChecklistRevisionChange>();
        var oldSections = before.Sections.ToDictionary(s => s.Key);
        var newSections = after.Sections.ToDictionary(s => s.Key);
        string SectionName(string key) => newSections.GetValueOrDefault(key)?.Title ?? oldSections.GetValueOrDefault(key)?.Title ?? key;

        var keptSections = Kept(before.Sections.Select(s => s.Key).Where(newSections.ContainsKey).ToList(),
            after.Sections.Select(s => s.Key).Where(oldSections.ContainsKey).ToList());
        foreach (var s in after.Sections)
        {
            if (!oldSections.TryGetValue(s.Key, out var old))
            {
                changes.Add(new(ChecklistChangeKind.SectionAdded, $"Added the section {s.Title}"));
                continue;
            }
            if (old.Title != s.Title)
            {
                changes.Add(new(ChecklistChangeKind.SectionRenamed, $"Renamed the section {old.Title} to {s.Title}"));
            }
            if (old.Help != s.Help)
            {
                changes.Add(new(ChecklistChangeKind.SectionHelpChanged, $"Changed the help of {s.Title}"));
            }
            if (!keptSections.Contains(s.Key))
            {
                changes.Add(new(ChecklistChangeKind.SectionMoved, $"Moved the section {s.Title}"));
            }
        }
        changes.AddRange(before.Sections.Where(s => !newSections.ContainsKey(s.Key))
            .Select(s => new ChecklistRevisionChange(ChecklistChangeKind.SectionRemoved, $"Removed the section {s.Title}")));

        var oldItems = before.Items.ToDictionary(i => i.Key);
        var newItems = after.Items.ToDictionary(i => i.Key);
        // Per section, among the items that stayed in it: a section moved as a whole moves none of its items.
        var keptItems = after.Sections.SelectMany(s => Kept(
                before.Items.Where(i => i.SectionKey == s.Key && newItems.GetValueOrDefault(i.Key)?.SectionKey == s.Key).Select(i => i.Key).ToList(),
                after.Items.Where(i => i.SectionKey == s.Key && oldItems.GetValueOrDefault(i.Key)?.SectionKey == s.Key).Select(i => i.Key).ToList()))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var i in after.Items)
        {
            if (!oldItems.TryGetValue(i.Key, out var old))
            {
                changes.Add(new(ChecklistChangeKind.ItemAdded, $"Added {i.Text} to {SectionName(i.SectionKey)}"));
                continue;
            }
            if (old.Text != i.Text)
            {
                changes.Add(new(ChecklistChangeKind.ItemReworded, $"Reworded {old.Text} to {i.Text}"));
            }
            if (old.SectionKey != i.SectionKey)
            {
                changes.Add(new(ChecklistChangeKind.ItemMoved, $"Moved {i.Text} from {SectionName(old.SectionKey)} to {SectionName(i.SectionKey)}"));
            }
            else if (!keptItems.Contains(i.Key))
            {
                changes.Add(new(ChecklistChangeKind.ItemMoved, $"Moved {i.Text} within {SectionName(i.SectionKey)}"));
            }
            if (Fields(old, i) is { Count: > 0 } fields)
            {
                changes.Add(new(ChecklistChangeKind.ItemChanged, $"Changed {i.Text}: {string.Join(", ", fields)}"));
            }
        }
        changes.AddRange(before.Items.Where(i => !newItems.ContainsKey(i.Key))
            .Select(i => new ChecklistRevisionChange(ChecklistChangeKind.ItemRemoved, $"Removed {i.Text} from {SectionName(i.SectionKey)}")));
        return changes;
    }

    /// <summary>"kind Check → Value", "required", "range 18–26 → 18–27".</summary>
    private static List<string> Fields(ChecklistItem a, ChecklistItem b)
    {
        var fields = new List<string>();
        if (a.Kind != b.Kind)
        {
            fields.Add($"kind {a.Kind} → {b.Kind}");
        }
        if (a.Required != b.Required)
        {
            fields.Add(b.Required ? "now required" : "now optional");
        }
        if (a.NotApplicableAllowed != b.NotApplicableAllowed)
        {
            fields.Add(b.NotApplicableAllowed ? "N/A allowed" : "N/A not allowed");
        }
        if (a.Unit != b.Unit)
        {
            fields.Add($"unit {a.Unit ?? "none"} → {b.Unit ?? "none"}");
        }
        if (a.Min != b.Min || a.Max != b.Max)
        {
            fields.Add($"range {Range(a)} → {Range(b)}");
        }
        if (a.Photo != b.Photo)
        {
            fields.Add($"photo {a.Photo} → {b.Photo}");
        }
        if (a.Help != b.Help)
        {
            fields.Add("help");
        }
        if (a.HelpPageId != b.HelpPageId)
        {
            fields.Add("help page");
        }
        return fields;
    }

    public static string Range(ChecklistItem item) => (item.Min, item.Max) switch
    {
        (null, null) => "none",
        ({ } min, null) => $"at least {min}",
        (null, { } max) => $"at most {max}",
        ({ } min, { } max) => $"{min}–{max}",
    };

    /// <summary>The keys in the longest common subsequence of the two orders: those that kept their place.</summary>
    private static HashSet<string> Kept(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var lengths = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
        {
            for (var j = b.Count - 1; j >= 0; j--)
            {
                lengths[i, j] = a[i] == b[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }
        var kept = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (a[i] == b[j])
            {
                kept.Add(a[i]);
                i++;
                j++;
            }
            else if (lengths[i + 1, j] >= lengths[i, j + 1])
            {
                i++;
            }
            else
            {
                j++;
            }
        }
        return kept;
    }
}
