using System.Text.RegularExpressions;
using PNMTD.Api;
using PNMTD.Api.V1.Contracts;

namespace PNMTD.Checklists;

/// <summary>
/// A checklist's sections and items as the editor, the import and MCP send them, checked and turned into a revision's content
/// (docs/checklists-plan.md §4.1, §4.2): the limits, the fields of each kind, and the keys. A new section or item gets the next
/// free key (<c>s7</c>, <c>i42</c>) after every key the checklist ever had, so a key is never used for something else; a key sent
/// must be one of those, so an item keeps its history across revisions.
/// </summary>
public static partial class ChecklistRules
{
    public const int MaxSections = 30;
    public const int MaxItems = 200;
    public const int MaxTitle = 100;
    public const int MaxText = 200;
    public const int MaxSectionHelp = 2000;
    public const int MaxItemHelp = 4000;
    public const int MaxUnit = 20;
    public const int MaxLinks = 50;

    /// <summary>The content for these sections; <paramref name="known"/> are the keys of every revision before.</summary>
    public static ChecklistContent Build(IReadOnlyList<ChecklistSectionRequest>? sections, IReadOnlySet<string> known)
    {
        var v = new ApiValidator();
        var requested = sections ?? [];
        v.Check(requested.Count is >= 1 and <= MaxSections, "sections", $"1 to {MaxSections} sections.");
        var itemCount = requested.Sum(s => s.Items?.Count ?? 0);
        v.Check(itemCount <= MaxItems, "sections", $"At most {MaxItems} items.");
        v.ThrowIfInvalid();

        var used = new HashSet<string>(StringComparer.Ordinal);
        var nextSection = Next(known, 's');
        var nextItem = Next(known, 'i');
        var outSections = new List<ChecklistSection>();
        var outItems = new List<ChecklistItem>();
        for (var si = 0; si < requested.Count; si++)
        {
            var s = requested[si];
            var field = $"sections[{si}]";
            var title = OneLine(s.Title);
            var help = Multi(s.Help);
            v.Check(title is { Length: >= 1 and <= MaxTitle }, $"{field}.title", $"1 to {MaxTitle} characters.")
                .Check(title is null || !title.Contains('\n'), $"{field}.title", "One line.")
                .Check(help is null || help.Length <= MaxSectionHelp, $"{field}.help", $"At most {MaxSectionHelp} characters.");
            var key = KeyOf(v, s.Key, known, used, $"{field}.key") ?? $"s{nextSection++}";
            outSections.Add(new ChecklistSection(key, title ?? "", help));
            var items = s.Items ?? [];
            for (var ii = 0; ii < items.Count; ii++)
            {
                var item = items[ii];
                var f = $"{field}.items[{ii}]";
                var text = OneLine(item.Text);
                var itemHelp = Multi(item.Help);
                var kind = item.Kind ?? ChecklistItemKind.Check;
                var unit = kind == ChecklistItemKind.Value ? OneLine(item.Unit) : null;
                var min = kind == ChecklistItemKind.Value ? item.Min : null;
                var max = kind == ChecklistItemKind.Value ? item.Max : null;
                v.Check(text is { Length: >= 1 and <= MaxText }, $"{f}.text", $"1 to {MaxText} characters.")
                    .Check(text is null || !text.Contains('\n'), $"{f}.text", "One line.")
                    .Check(itemHelp is null || itemHelp.Length <= MaxItemHelp, $"{f}.help", $"At most {MaxItemHelp} characters.")
                    .Check(unit is null || unit.Length <= MaxUnit, $"{f}.unit", $"At most {MaxUnit} characters.")
                    .Check(min is null || max is null || min <= max, $"{f}.max", "At least the minimum.")
                    .Check(min is null or (>= -1_000_000_000m and <= 1_000_000_000m) && max is null or (>= -1_000_000_000m and <= 1_000_000_000m),
                        $"{f}.min", "Between −1,000,000,000 and 1,000,000,000.");
                var itemKey = KeyOf(v, item.Key, known, used, $"{f}.key") ?? $"i{nextItem++}";
                outItems.Add(new ChecklistItem(itemKey, key, text ?? "", itemHelp, item.HelpPageId, kind, item.Required ?? true,
                    item.NotApplicableAllowed ?? false, unit, min, max, item.Photo ?? ChecklistPhoto.None));
            }
        }
        v.ThrowIfInvalid();
        return new ChecklistContent(outSections, outItems);
    }

    /// <summary>The content as the editor sends it back: for duplicating, and for tests.</summary>
    public static IReadOnlyList<ChecklistSectionRequest> Requests(ChecklistContent content) =>
        content.Sections.Select(s => new ChecklistSectionRequest(s.Key, s.Title, s.Help,
            content.ItemsOf(s.Key).Select(i => new ChecklistItemRequest(i.Key, i.Text, i.Help, i.HelpPageId, i.Kind, i.Required, i.NotApplicableAllowed,
                i.Unit, i.Min, i.Max, i.Photo)).ToList())).ToList();

    /// <summary>Every key of these contents.</summary>
    public static HashSet<string> Keys(IEnumerable<ChecklistContent> contents) =>
        contents.SelectMany(c => c.Sections.Select(s => s.Key).Concat(c.Items.Select(i => i.Key))).ToHashSet(StringComparer.Ordinal);

    private static string? KeyOf(ApiValidator v, string? key, IReadOnlySet<string> known, HashSet<string> used, string field)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }
        var k = key.Trim();
        v.Check(KeyPattern().IsMatch(k) && known.Contains(k), field, "A key this checklist had; none for a new section or item.")
            .Check(used.Add(k), field, "Each key once.");
        return k;
    }

    /// <summary>The number after the highest key of this kind: <c>i12</c> gives 13.</summary>
    private static int Next(IReadOnlySet<string> known, char prefix) =>
        known.Where(k => k.Length > 1 && k[0] == prefix && int.TryParse(k.AsSpan(1), out _)).Select(k => int.Parse(k.AsSpan(1))).DefaultIfEmpty(0).Max() + 1;

    private static string? OneLine(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().Replace("\r", "");

    private static string? Multi(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Replace("\0", "").Replace("\r\n", "\n").Trim();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex KeyPattern();
}
