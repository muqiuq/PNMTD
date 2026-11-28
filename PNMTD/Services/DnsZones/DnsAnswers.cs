using System.Text.Json;
using System.Text.Json.Serialization;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;

namespace PNMTD.Services.DnsZones;

/// <summary>One record of the resolvers' answer, as <see cref="DnsZoneFile"/> stores values (MX's priority apart).</summary>
public sealed record DnsAnswer(string Value, int? Priority = null);

/// <summary>A lookup's result: the answers of the asked type, or that the resolvers gave none (an error, a timeout).</summary>
public sealed record DnsLookup(bool Failed, IReadOnlyList<DnsAnswer> Answers, string? Error = null)
{
    public static DnsLookup Fail(string error) => new(true, [], error);
}

/// <summary>The answer for one name and type.</summary>
public sealed class DnsAnswerSet
{
    public string Name { get; set; } = "";

    public DnsZoneResourceType Type { get; set; }

    public bool Failed { get; set; }

    public List<DnsAnswer> Answers { get; set; } = [];
}

/// <summary>
/// The last check's answers (docs/fix-run1-plan.md §10.4, §10.5), per name and type, in <c>DnsZoneEntity.LastAnswers</c>:
/// what accepting writes, and the answers the zone file lacks. Ignored records aren't asked for, so aren't in it.
/// </summary>
public sealed class DnsZoneAnswers
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public DateTime Checked { get; set; }

    public List<DnsAnswerSet> Sets { get; set; } = [];

    public DnsAnswerSet? Of(string name, DnsZoneResourceType type) =>
        Sets.FirstOrDefault(s => s.Type == type && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static DnsZoneAnswers? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<DnsZoneAnswers>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string Write() => JsonSerializer.Serialize(this, Json);
}

/// <summary>How a name and type's records and the resolvers' answer pair up.</summary>
public sealed record DnsPairing(
    IReadOnlyList<(DnsZoneEntryEntity Entry, DnsAnswer Answer)> Matched,
    IReadOnlyList<(DnsZoneEntryEntity Entry, DnsAnswer Answer)> Differing,
    IReadOnlyList<DnsZoneEntryEntity> Unanswered,
    IReadOnlyList<DnsAnswer> Extra)
{
    /// <summary>
    /// Equal values first; then, for MX, the same host with another priority; then the rest to the first records left, as
    /// DnsCheckTask did. Ignored records take part, so their answers are neither paired with another record nor extra, but
    /// take a differing answer only after the others. What is left over is the answers the zone file lacks (§10.5).
    /// </summary>
    public static DnsPairing Of(IReadOnlyList<DnsZoneEntryEntity> entries, IReadOnlyList<DnsAnswer> answers)
    {
        var open = entries.OrderBy(e => e.Ignore).ToList();
        var matched = new List<(DnsZoneEntryEntity, DnsAnswer)>();
        var differing = new List<(DnsZoneEntryEntity, DnsAnswer)>();
        var left = new List<DnsAnswer>();
        foreach (var answer in answers)
        {
            var entry = open.FirstOrDefault(e => DnsRecordValues.Same(e.RecordType, e.ReferenceValue, e.Priority, answer.Value, answer.Priority));
            if (entry is null)
            {
                left.Add(answer);
                continue;
            }
            matched.Add((entry, answer));
            open.Remove(entry);
        }
        foreach (var answer in left.ToList())
        {
            var entry = open.FirstOrDefault(e => DnsRecordValues.Key(e.RecordType, e.ReferenceValue) == DnsRecordValues.Key(e.RecordType, answer.Value));
            if (entry is not null)
            {
                differing.Add((entry, answer));
                open.Remove(entry);
                left.Remove(answer);
            }
        }
        foreach (var answer in left.ToList())
        {
            if (open.Count == 0)
            {
                break;
            }
            differing.Add((open[0], answer));
            open.RemoveAt(0);
            left.Remove(answer);
        }
        return new DnsPairing(matched, differing, open, left);
    }
}
