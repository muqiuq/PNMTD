using PNMTD.Lib.Models.Enum;
using PNMTD.Services.DnsZones;

namespace PNMTD.Tests.Services;

/// <summary>
/// The zone file parser up to 1.30, kept as it was to prove that the new one reads today's zones to the same entries
/// (docs/fix-run1-plan.md §10.2, step 1): <c>name TTL IN TYPE value</c> lines only, the SOA inlined, the types of then.
/// </summary>
internal static class LegacyDnsZoneFile
{
    private static readonly string[] TypeNames = ["A", "AAAA", "CNAME", "TXT", "MX", "NS", "SOA", "PTR", "SRV"];

    public static string InlineSoaRecord(string rawZoneFile)
    {
        var returnStr = "";
        var soaStart = rawZoneFile.IndexOf("IN SOA");
        if (soaStart == -1) return rawZoneFile;
        returnStr = rawZoneFile.Substring(0, soaStart);
        int endPos = -1;
        bool lastCharacterWasWhitespace = false;
        for (int a = soaStart; a < rawZoneFile.Length; a++)
        {
            if (rawZoneFile[a] != '\n' && rawZoneFile[a] != '\r')
            {
                returnStr += rawZoneFile[a];
            }
            else if (rawZoneFile[a] == '\n')
            {
                if (!lastCharacterWasWhitespace)
                {
                    returnStr += ' ';
                }
            }
            if (rawZoneFile[a] == ')')
            {
                endPos = a;
                break;
            }
            lastCharacterWasWhitespace = rawZoneFile[a] == ' ';
        }
        if (endPos != -1)
        {
            endPos += 1;
            returnStr += rawZoneFile.Substring(endPos, rawZoneFile.Length - endPos);
        }
        return returnStr;
    }

    public static List<DnsZoneResourceRecord> Parse(string raw)
    {
        var lines = InlineSoaRecord(raw).Split('\n');
        var records = new List<DnsZoneResourceRecord>();
        foreach (var line in lines)
        {
            if (line.StartsWith(";")) continue;
            var cleanLine = line.Replace("\t", " ");
            var saferCounter = 0;
            while (cleanLine.Contains("  ") && saferCounter < 100)
            {
                cleanLine = cleanLine.Replace("  ", " ");
                saferCounter++;
            }
            var parts = cleanLine.Split(" ", 5);
            if (parts.Length == 5 && parts[2] == "IN")
            {
                var typeString = parts[3].Trim();
                var value = parts[4].Trim();
                var name = parts[0].Trim();
                if (!TypeNames.Contains(typeString)) continue;
                var typeVal = Enum.Parse<DnsZoneResourceType>(typeString);
                int priority = -1;
                if (typeVal == DnsZoneResourceType.MX)
                {
                    var mxParts = parts[4].Split(" ");
                    if (mxParts.Length != 2) continue;
                    value = mxParts[1].Trim();
                    if (!int.TryParse(mxParts[0].Trim(), out priority)) continue;
                }
                if (name.EndsWith(".")) name = name.Substring(0, name.Length - 1);
                if (!int.TryParse(parts[1].Trim(), out int timeout)) continue;
                if (typeVal == DnsZoneResourceType.TXT)
                {
                    if (value.StartsWith("\"") && value.EndsWith("\"")) value = value.Substring(1, value.Length - 2);
                }
                if (typeVal == DnsZoneResourceType.CNAME || typeVal == DnsZoneResourceType.NS)
                {
                    value = value.ToLower();
                }
                records.Add(new DnsZoneResourceRecord
                {
                    Name = name.ToLower(),
                    Timeout = timeout,
                    RecordType = typeVal,
                    Value = value,
                    Priority = priority == -1 ? null : priority
                });
            }
        }
        return records;
    }
}
