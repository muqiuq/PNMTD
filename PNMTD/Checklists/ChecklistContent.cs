using System.Text.Json;
using System.Text.Json.Serialization;

namespace PNMTD.Checklists;

/// <summary>What an item asks for (docs/checklists-plan.md §4.1): a checkbox, a number with a unit and a range, or a short answer.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistItemKind>))]
public enum ChecklistItemKind { Check, Value, Text }

/// <summary>Whether an item takes a photo in a run (§4.1, §5.4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChecklistPhoto>))]
public enum ChecklistPhoto { None, Optional, Required }

/// <summary>A section of a checklist (§4.1): a title and an optional help text. Its items name it by <see cref="Key"/>.</summary>
public sealed record ChecklistSection(string Key, string Title, string? Help);

/// <summary>
/// An item of a checklist (§4.1). <see cref="Key"/> stays the same across revisions (§4.2), so a run's items and an item's history
/// follow it; <see cref="Min"/> and <see cref="Max"/> are a Value item's expected range, either may be open.
/// </summary>
public sealed record ChecklistItem(string Key, string SectionKey, string Text, string? Help, Guid? HelpPageId, ChecklistItemKind Kind,
    bool Required, bool NotApplicableAllowed, string? Unit, decimal? Min, decimal? Max, ChecklistPhoto Photo);

/// <summary>
/// A revision's sections and items (§4.2), in display order: <c>checklist_revisions.Content</c> as camelCase JSON with enums as
/// strings, the web's style.
/// </summary>
public sealed record ChecklistContent(IReadOnlyList<ChecklistSection> Sections, IReadOnlyList<ChecklistItem> Items)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static ChecklistContent Empty { get; } = new([], []);

    /// <summary>A revision's content; an empty one for <c>{}</c>.</summary>
    public static ChecklistContent Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }
        var read = JsonSerializer.Deserialize<ChecklistContent>(json, Json);
        return new ChecklistContent(read?.Sections ?? [], read?.Items ?? []);
    }

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>The items of one section, in order.</summary>
    public IEnumerable<ChecklistItem> ItemsOf(string sectionKey) => Items.Where(i => i.SectionKey == sectionKey);

    public ChecklistItem? Item(string key) => Items.FirstOrDefault(i => i.Key == key);
}
