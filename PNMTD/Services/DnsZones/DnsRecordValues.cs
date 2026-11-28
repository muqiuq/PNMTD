using System.Globalization;
using System.Net;
using System.Text;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Services.DnsZones;

/// <summary>
/// Records' values as PNMT compares, shows and writes them (docs/fix-run1-plan.md §10.2, §10.3). Values are as
/// <see cref="DnsZoneFile"/> stores them: names absolute with their dot, TXT the text itself, MX the host with the priority
/// apart, SRV "priority weight port target", CAA <c>flags tag "value"</c>.
/// </summary>
public static class DnsRecordValues
{
    /// <summary>The types the record editor adds (§10.5).</summary>
    public static readonly DnsZoneResourceType[] Editable =
    [
        DnsZoneResourceType.A, DnsZoneResourceType.AAAA, DnsZoneResourceType.CNAME, DnsZoneResourceType.MX, DnsZoneResourceType.TXT,
        DnsZoneResourceType.SRV, DnsZoneResourceType.NS, DnsZoneResourceType.CAA, DnsZoneResourceType.PTR,
    ];

    /// <summary>At most 255 bytes per string (RFC 1035 §3.3).</summary>
    public const int MaxTxtString = 255;

    /// <summary>
    /// What is compared: names without regard to case, addresses as addresses (<c>2001:db8::1</c> as <c>2001:0db8::0001</c>),
    /// the rest as it is.
    /// </summary>
    public static string Key(DnsZoneResourceType type, string value) => type switch
    {
        DnsZoneResourceType.A or DnsZoneResourceType.AAAA => IPAddress.TryParse(value, out var ip) ? ip.ToString() : value,
        DnsZoneResourceType.CNAME or DnsZoneResourceType.NS or DnsZoneResourceType.PTR or DnsZoneResourceType.MX or DnsZoneResourceType.SRV
            => value.ToLowerInvariant(),
        _ => value,
    };

    /// <summary>The same record's data. An MX entry from before 1.31 has no priority yet: then only its host counts.</summary>
    public static bool Same(DnsZoneResourceType type, string a, int? aPriority, string b, int? bPriority) =>
        Key(type, a) == Key(type, b) && (type != DnsZoneResourceType.MX || aPriority is null || bPriority is null || aPriority == bPriority);

    /// <summary>As people read it: MX with its priority first, as in the zone file.</summary>
    public static string Display(DnsZoneResourceType type, string value, int? priority) =>
        type == DnsZoneResourceType.MX && priority is { } p ? $"{p} {value}" : value;

    /// <summary>The data as the zone file gets it: TXT quoted, in strings of at most 255 bytes; MX with its priority.</summary>
    public static string Format(DnsZoneResourceType type, string value, int? priority) => type switch
    {
        DnsZoneResourceType.TXT => QuoteTxt(value),
        DnsZoneResourceType.MX => $"{priority ?? 0} {value}",
        _ => value,
    };

    /// <summary>A quoted string, <c>"</c> and <c>\</c> escaped, control characters as <c>\DDD</c>.</summary>
    public static string Quote(string text)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in text)
        {
            Escape(sb, c);
        }
        return sb.Append('"').ToString();
    }

    /// <summary>TXT's text in quoted strings of at most 255 bytes each, never splitting a character.</summary>
    public static string QuoteTxt(string text)
    {
        var strings = new List<string>();
        var current = new StringBuilder();
        var bytes = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var width = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var part = text.Substring(i, width);
            var size = Encoding.UTF8.GetByteCount(part);
            if (bytes + size > MaxTxtString)
            {
                strings.Add(current.ToString());
                current.Clear();
                bytes = 0;
            }
            foreach (var c in part)
            {
                Escape(current, c);
            }
            bytes += size;
            i += width - 1;
        }
        strings.Add(current.ToString());
        return string.Join(' ', strings.Select(s => $"\"{s}\""));
    }

    private static void Escape(StringBuilder sb, char c)
    {
        if (c is '"' or '\\')
        {
            sb.Append('\\').Append(c);
        }
        else if (c < ' ' || c == '\u007f')
        {
            sb.Append('\\').Append(((int)c).ToString("000", CultureInfo.InvariantCulture));
        }
        else
        {
            sb.Append(c);
        }
    }

    /// <summary>
    /// A name for the zone file: <c>@</c> for the origin, relative under it, absolute otherwise; relative only where the
    /// file sets its origin with <c>$ORIGIN</c> (§10.2).
    /// </summary>
    public static string Relative(string absolute, string? origin, bool originFromDirective)
    {
        if (!originFromDirective || origin is null)
        {
            return absolute;
        }
        if (absolute.Equals(origin, StringComparison.OrdinalIgnoreCase))
        {
            return "@";
        }
        return absolute.EndsWith("." + origin, StringComparison.OrdinalIgnoreCase) ? absolute[..^(origin.Length + 1)] : absolute;
    }
}
