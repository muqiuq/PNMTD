using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Services.DnsZones;

/// <summary>
/// What people type into the record form (docs/fix-run1-plan.md §10.3, §10.5), as the editor writes it: names absolute,
/// TXT the text itself. A record's name is <c>@</c>, relative to the zone or full; a name in a value with a dot in it is
/// taken as full, as DNS providers show it, and a single label is in the zone.
/// </summary>
public static partial class DnsRecordInput
{
    public const int MaxTxt = 4000;

    [GeneratedRegex(@"^(\*|[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?)(\.[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?)*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[a-z0-9]{1,15}$")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^(\S+)\s+(\S+)\s+(.+)$", RegexOptions.Singleline)]
    private static partial Regex CaaPattern();

    /// <summary>A record's owner in <paramref name="zone"/>, absolute without its dot, lower case; null with the reason.</summary>
    public static (string? Name, string? Error) Owner(string? input, string zone)
    {
        var text = input?.Trim().ToLowerInvariant() ?? "";
        zone = zone.TrimEnd('.').ToLowerInvariant();
        if (text.Length == 0)
        {
            return (null, "The name is required: @ for the zone itself.");
        }
        string name;
        if (text == "@")
        {
            name = zone;
        }
        else if (text.EndsWith('.'))
        {
            name = text[..^1];
        }
        else
        {
            name = text == zone || text.EndsWith("." + zone, StringComparison.Ordinal) ? text : $"{text}.{zone}";
        }
        if (name != zone && !name.EndsWith("." + zone, StringComparison.Ordinal))
        {
            return (null, $"Not in {zone}.");
        }
        return name.Length > 253 || !NamePattern().IsMatch(name) ? (null, "Not a DNS name.") : (name, null);
    }

    /// <summary>A name in a value: absolute with its dot.</summary>
    public static string? Target(string? input, string zone)
    {
        var text = input?.Trim().ToLowerInvariant() ?? "";
        zone = zone.TrimEnd('.').ToLowerInvariant();
        if (text.Length == 0)
        {
            return null;
        }
        var name = text == "@" ? zone : text.EndsWith('.') ? text[..^1] : text.Contains('.') ? text : $"{text}.{zone}";
        if (name.Length == 0)
        {
            // "." : no target (SRV's "no service").
            return ".";
        }
        return name.Length <= 253 && NamePattern().IsMatch(name) ? name + "." : null;
    }

    /// <summary>The data for <paramref name="type"/> from <paramref name="value"/>; null with the reason.</summary>
    public static (DnsRecordData? Data, string? Error) Data(DnsZoneResourceType type, string? value, string zone)
    {
        var text = value ?? "";
        if (type != DnsZoneResourceType.TXT)
        {
            text = text.Trim();
        }
        if (text.Length == 0 && type != DnsZoneResourceType.TXT)
        {
            return (null, "The value is required.");
        }
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        switch (type)
        {
            case DnsZoneResourceType.A:
                return IPAddress.TryParse(text, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork && text.Count(c => c == '.') == 3
                    ? (new DnsRecordData(v4.ToString()), null)
                    : (null, "An IPv4 address, such as 203.0.113.10.");
            case DnsZoneResourceType.AAAA:
                return IPAddress.TryParse(text, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6 && !text.Contains('%')
                    ? (new DnsRecordData(v6.ToString()), null)
                    : (null, "An IPv6 address, such as 2001:db8::10.");
            case DnsZoneResourceType.CNAME or DnsZoneResourceType.NS or DnsZoneResourceType.PTR:
                return parts.Length == 1 && Target(text, zone) is { } host and not "."
                    ? (new DnsRecordData(host), null)
                    : (null, "A host name, such as www.example.org.");
            case DnsZoneResourceType.MX:
                if (parts.Length != 2 || !Port(parts[0], out var preference))
                {
                    return (null, "A priority and a host: 10 mail.example.org.");
                }
                return Target(parts[1], zone) is { } exchange
                    ? (new DnsRecordData(exchange, preference), null)
                    : (null, "The mail server's host name isn't valid.");
            case DnsZoneResourceType.SRV:
                if (parts.Length != 4 || !Port(parts[0], out var priority) || !Port(parts[1], out var weight) || !Port(parts[2], out var port))
                {
                    return (null, "Priority, weight, port and target: 10 5 5060 sip.example.org.");
                }
                return Target(parts[3], zone) is { } target
                    ? (new DnsRecordData($"{priority} {weight} {port} {target}"), null)
                    : (null, "The target's host name isn't valid.");
            case DnsZoneResourceType.TXT:
                if (text.Length > MaxTxt)
                {
                    return (null, $"At most {MaxTxt} characters.");
                }
                return text.Any(c => c is '\r' or '\n') ? (null, "One line: TXT has no line breaks.") : (new DnsRecordData(text), null);
            case DnsZoneResourceType.CAA:
                var caa = CaaPattern().Match(text);
                if (!caa.Success || !byte.TryParse(caa.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var flags)
                    || !TagPattern().IsMatch(caa.Groups[2].Value.ToLowerInvariant()))
                {
                    return (null, "Flags, tag and value: 0 issue letsencrypt.org.");
                }
                var rest = caa.Groups[3].Value.Trim();
                if (rest.Length >= 2 && rest.StartsWith('"') && rest.EndsWith('"'))
                {
                    rest = rest[1..^1];
                }
                return rest.Contains('"') ? (null, "The value has no quotes in it.")
                    : (new DnsRecordData($"{flags} {caa.Groups[2].Value.ToLowerInvariant()} {DnsRecordValues.Quote(rest)}"), null);
            default:
                return (null, $"{type} records are edited in the zone file.");
        }
    }

    private static bool Port(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 65_535;
}
