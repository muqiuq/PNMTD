using System.Globalization;
using System.Text;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Services.DnsZones
{
    /// <summary>A token of a zone file entry: as written, its value (quotes and escapes resolved), and where it is in the text.</summary>
    public sealed record DnsZoneToken(string Raw, string Value, bool Quoted, int Start, int End);

    public enum DnsZoneLineKind
    {
        /// <summary>Blank, or only a comment.</summary>
        Other,
        Directive,

        /// <summary>A record, of a type PNMT checks (with <see cref="DnsZoneLine.Record"/>) or another one.</summary>
        Record,
    }

    /// <summary>
    /// One entry of a zone file (docs/fix-run1-plan.md §10.2): a record or a directive, over one line or several in
    /// parentheses, with its tokens' positions, so <see cref="DnsZoneEditor"/> changes a record's TTL and data in place.
    /// The file is its lines' texts, <c>Raw[Start..Next]</c>, one after the other.
    /// </summary>
    public sealed class DnsZoneLine
    {
        public DnsZoneLineKind Kind { get; init; }

        /// <summary>The first character of its first line.</summary>
        public int Start { get; init; }

        /// <summary>After the last character of its last line, before the line break.</summary>
        public int End { get; init; }

        /// <summary>After the line break: the next line's <see cref="Start"/>.</summary>
        public int Next { get; init; }

        /// <summary>1-based.</summary>
        public int LineNumber { get; init; }

        /// <summary>Starts with blanks: a record's owner is the previous one's.</summary>
        public bool Indented { get; init; }

        public IReadOnlyList<DnsZoneToken> Tokens { get; init; } = [];

        /// <summary>The origin in effect, absolute with its dot, lower case; null where none is known.</summary>
        public string? Origin { get; init; }

        /// <summary>The origin was set by <c>$ORIGIN</c>, not taken from the SOA record.</summary>
        public bool OriginFromDirective { get; init; }

        /// <summary>The <c>$TTL</c> in effect; without one, a record without a TTL takes the last one written.</summary>
        public int? TtlDirective { get; init; }

        public int? OwnerToken { get; init; }

        public int? TtlToken { get; init; }

        public int? ClassToken { get; init; }

        public int? TypeToken { get; init; }

        /// <summary>A record's owner: absolute with its dot, lower case, or as written where no origin resolves it.</summary>
        public string? Owner { get; init; }

        /// <summary>A record's TTL, written or inherited.</summary>
        public int Ttl { get; init; }

        /// <summary>A record of a type PNMT checks, when it could be read.</summary>
        public DnsZoneResourceRecord? Record { get; set; }

        /// <summary>A quote or a parenthesis not closed: the entry is not read.</summary>
        public bool Broken { get; init; }

        public int DataToken => (TypeToken ?? Tokens.Count - 1) + 1;

        public IEnumerable<DnsZoneToken> Data => Tokens.Skip(DataToken);
    }

    /// <summary>
    /// A zone file in the master file format (RFC 1035 §5; docs/fix-run1-plan.md §10.2): <c>$ORIGIN</c>, <c>$TTL</c>,
    /// <c>@</c>, relative names, an omitted owner, TTL or class, comments, quoted strings with escapes, and entries over
    /// several lines in parentheses. Its records are normalised for comparison as before: owners in lower case without the
    /// final dot, CNAME and NS targets in lower case, TXT as the text itself, MX's host apart from its priority. Names in
    /// values are made absolute where an origin is known. Without <c>$ORIGIN</c> before it, an SOA record with an absolute
    /// owner gives the origin.
    /// </summary>
    public class DnsZoneFile
    {
        public IReadOnlyList<DnsZoneResourceRecord> Records;
        public readonly string Raw;

        public DnsZoneFile(string raw)
        {
            Raw = raw ?? "";
            var entries = Tokenize(Raw);
            var lines = Interpret(entries, InitialOrigin(entries));
            Lines = lines.Lines;
            End = lines.End;
            Records = Lines.Where(l => l.Record is not null).Select(l => l.Record!).ToList().AsReadOnly();
        }

        public IReadOnlyList<DnsZoneLine> Lines { get; }

        /// <summary>The state after the last line: where a record added at the end goes.</summary>
        public DnsZoneLine End { get; }

        public string? Name
        {
            get
            {
                return Records.FirstOrDefault(p => p.RecordType == DnsZoneResourceType.SOA)?.Name;
            }
        }

        /// <summary>The TTL a new record takes by default: the <c>$TTL</c> in effect at the end, else the last TTL written.</summary>
        public int DefaultTtl => End.TtlDirective ?? End.Ttl;

        private static readonly string[] Classes = ["IN", "CH", "HS", "CS"];

        private static readonly Dictionary<string, DnsZoneResourceType> Types = Enum.GetValues<DnsZoneResourceType>()
            .ToDictionary(t => t.ToString(), t => t, StringComparer.OrdinalIgnoreCase);

        public static bool TryParseType(string text, out DnsZoneResourceType type) => Types.TryGetValue(text, out type);

        /// <summary>Seconds, or BIND's units: <c>3600</c>, <c>1h</c>, <c>1d12h</c>, <c>2W</c>.</summary>
        public static bool TryParseTtl(string text, out int seconds)
        {
            seconds = 0;
            if (string.IsNullOrEmpty(text) || !char.IsAsciiDigit(text[0]))
            {
                return false;
            }
            if (text.All(char.IsAsciiDigit))
            {
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out seconds);
            }
            long total = 0;
            long number = -1;
            foreach (var c in text)
            {
                if (char.IsAsciiDigit(c))
                {
                    number = (number < 0 ? 0 : number) * 10 + (c - '0');
                    if (number > int.MaxValue)
                    {
                        return false;
                    }
                    continue;
                }
                if (number < 0)
                {
                    return false;
                }
                var unit = char.ToLowerInvariant(c) switch { 'w' => 604_800, 'd' => 86_400, 'h' => 3_600, 'm' => 60, 's' => 1, _ => 0 };
                if (unit == 0)
                {
                    return false;
                }
                total += number * unit;
                number = -1;
            }
            total += Math.Max(number, 0);
            if (total > int.MaxValue)
            {
                return false;
            }
            seconds = (int)total;
            return true;
        }

        /// <summary>A name made absolute under <paramref name="origin"/>: with its dot, lower case; null where nothing resolves it.</summary>
        public static string? Absolute(string name, string? origin)
        {
            if (name == "@")
            {
                return origin;
            }
            if (name.EndsWith('.'))
            {
                return name.ToLowerInvariant();
            }
            if (origin is null)
            {
                return null;
            }
            return (origin == "." ? name + "." : $"{name}.{origin}").ToLowerInvariant();
        }

        /// <summary>A record's data read as the parser reads it, under <paramref name="origin"/>: what a written value means.</summary>
        public static (string Value, int? Priority)? ReadData(DnsZoneResourceType type, string data, string? origin)
        {
            var entries = Tokenize(data);
            if (entries.Count != 1 || entries[0].Broken)
            {
                return null;
            }
            return ReadRecord(type, entries[0].Tokens, origin);
        }

        // --- reading the entries --------------------------------------------------------------------------------------------

        private sealed class RawEntry
        {
            public int Start;
            public int End;
            public int Next;
            public int LineNumber;
            public bool Indented;
            public bool Broken;
            public List<DnsZoneToken> Tokens = [];
        }

        private static bool IsBreak(string text, int i) => text[i] == '\n' || (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n');

        private static bool IsDelimiter(char c) => c is ' ' or '\t' or '\r' or '\n' or ';' or '(' or ')' or '"';

        private static List<RawEntry> Tokenize(string text)
        {
            var entries = new List<RawEntry>();
            var n = text.Length;
            var i = 0;
            var line = 1;
            while (i < n)
            {
                var entry = new RawEntry { Start = i, LineNumber = line, Indented = text[i] is ' ' or '\t' };
                var depth = 0;
                while (true)
                {
                    if (i >= n)
                    {
                        entry.End = entry.Next = n;
                        break;
                    }
                    var c = text[i];
                    if (IsBreak(text, i))
                    {
                        var length = c == '\r' ? 2 : 1;
                        line++;
                        if (depth > 0)
                        {
                            i += length;
                            continue;
                        }
                        entry.End = i;
                        entry.Next = i + length;
                        break;
                    }
                    switch (c)
                    {
                        case ' ' or '\t' or '\r':
                            i++;
                            continue;
                        case ';':
                            while (i < n && !IsBreak(text, i))
                            {
                                i++;
                            }
                            continue;
                        case '(':
                            depth++;
                            i++;
                            continue;
                        case ')':
                            if (depth == 0)
                            {
                                entry.Broken = true;
                            }
                            depth = Math.Max(0, depth - 1);
                            i++;
                            continue;
                    }
                    var quoted = c == '"';
                    var j = quoted ? i + 1 : i;
                    var bytes = new List<byte>();
                    while (j < n && (quoted ? text[j] != '"' && !IsBreak(text, j) : !IsDelimiter(text[j])))
                    {
                        if (text[j] == '\\' && j + 1 < n && !IsBreak(text, j + 1))
                        {
                            if (j + 3 < n && char.IsAsciiDigit(text[j + 1]) && char.IsAsciiDigit(text[j + 2]) && char.IsAsciiDigit(text[j + 3])
                                && int.Parse(text.AsSpan(j + 1, 3), CultureInfo.InvariantCulture) is var code and <= 255)
                            {
                                bytes.Add((byte)code);
                                j += 4;
                                continue;
                            }
                            j++;
                        }
                        var width = char.IsHighSurrogate(text[j]) && j + 1 < n ? 2 : 1;
                        bytes.AddRange(Encoding.UTF8.GetBytes(text.Substring(j, width)));
                        j += width;
                    }
                    if (quoted)
                    {
                        if (j < n && text[j] == '"')
                        {
                            j++;
                        }
                        else
                        {
                            entry.Broken = true;
                        }
                    }
                    entry.Tokens.Add(new DnsZoneToken(text[i..j], Encoding.UTF8.GetString(bytes.ToArray()), quoted, i, j));
                    i = j;
                }
                if (depth > 0)
                {
                    entry.Broken = true;
                }
                entries.Add(entry);
                i = entry.Next;
            }
            return entries;
        }

        /// <summary>Without <c>$ORIGIN</c> before the SOA record, the SOA's owner where it is absolute (as BIND takes the zone's name).</summary>
        private static string? InitialOrigin(List<RawEntry> entries)
        {
            foreach (var e in entries.Where(e => e.Tokens.Count > 0 && !e.Broken))
            {
                if (!e.Indented && e.Tokens[0].Raw.StartsWith('$'))
                {
                    if (e.Tokens[0].Raw.Equals("$ORIGIN", StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                    continue;
                }
                if (!e.Indented && e.Tokens.Skip(1).Take(3).Any(t => !t.Quoted && t.Value.Equals("SOA", StringComparison.OrdinalIgnoreCase))
                    && e.Tokens[0].Value.EndsWith('.'))
                {
                    return e.Tokens[0].Value.ToLowerInvariant();
                }
            }
            return null;
        }

        private static (List<DnsZoneLine> Lines, DnsZoneLine End) Interpret(List<RawEntry> entries, string? initialOrigin)
        {
            var lines = new List<DnsZoneLine>();
            var origin = initialOrigin;
            var fromDirective = false;
            int? ttlDirective = null;
            int? lastTtl = null;
            int? soaMinimum = null;
            string? lastOwner = null;
            foreach (var e in entries)
            {
                if (e.Tokens.Count == 0)
                {
                    lines.Add(new DnsZoneLine
                    {
                        Kind = DnsZoneLineKind.Other, Start = e.Start, End = e.End, Next = e.Next, LineNumber = e.LineNumber, Indented = e.Indented,
                        Origin = origin, OriginFromDirective = fromDirective, TtlDirective = ttlDirective, Ttl = ttlDirective ?? lastTtl ?? 0,
                        Broken = e.Broken,
                    });
                    continue;
                }
                if (!e.Indented && e.Tokens[0].Raw.StartsWith('$'))
                {
                    var directive = e.Tokens[0].Raw.ToUpperInvariant();
                    if (!e.Broken && directive == "$ORIGIN" && e.Tokens.Count >= 2)
                    {
                        var name = e.Tokens[1].Value;
                        origin = Absolute(name, origin) ?? (name.ToLowerInvariant() + ".");
                        fromDirective = true;
                    }
                    else if (!e.Broken && directive == "$TTL" && e.Tokens.Count >= 2 && TryParseTtl(e.Tokens[1].Value, out var ttl))
                    {
                        ttlDirective = ttl;
                    }
                    lines.Add(new DnsZoneLine
                    {
                        Kind = DnsZoneLineKind.Directive, Start = e.Start, End = e.End, Next = e.Next, LineNumber = e.LineNumber, Tokens = e.Tokens,
                        Origin = origin, OriginFromDirective = fromDirective, TtlDirective = ttlDirective, Ttl = ttlDirective ?? lastTtl ?? 0,
                        Broken = e.Broken,
                    });
                    continue;
                }

                var index = 0;
                int? ownerToken = null;
                string? owner = lastOwner;
                if (!e.Indented)
                {
                    ownerToken = 0;
                    var written = e.Tokens[0].Value;
                    owner = Absolute(written, origin) ?? (written == "@" ? null : written.ToLowerInvariant());
                    index = 1;
                }
                int? ttlToken = null;
                int? classToken = null;
                for (var k = 0; k < 2 && index < e.Tokens.Count; k++)
                {
                    var token = e.Tokens[index];
                    if (token.Quoted)
                    {
                        break;
                    }
                    if (ttlToken is null && TryParseTtl(token.Value, out _))
                    {
                        ttlToken = index++;
                    }
                    else if (classToken is null && Classes.Contains(token.Value, StringComparer.OrdinalIgnoreCase))
                    {
                        classToken = index++;
                    }
                    else
                    {
                        break;
                    }
                }
                int? typeToken = index < e.Tokens.Count && !e.Tokens[index].Quoted ? index : null;
                var data = typeToken is { } t ? e.Tokens.Skip(t + 1).ToList() : [];
                var known = typeToken is { } tt && TryParseType(e.Tokens[tt].Value, out _);
                var type = known ? Types[e.Tokens[typeToken!.Value].Value] : default;

                var read = known && !e.Broken ? ReadRecord(type, data, origin) : null;
                if (type == DnsZoneResourceType.SOA && read is { } soa && int.TryParse(soa.Value.Split(' ')[^1], out var minimum))
                {
                    soaMinimum ??= minimum;
                }
                int effectiveTtl;
                if (ttlToken is { } written2 && TryParseTtl(e.Tokens[written2].Value, out var explicitTtl))
                {
                    effectiveTtl = explicitTtl;
                    lastTtl = explicitTtl;
                }
                else
                {
                    effectiveTtl = ttlDirective ?? lastTtl ?? soaMinimum ?? 0;
                }
                lastOwner = owner;

                var line = new DnsZoneLine
                {
                    Kind = DnsZoneLineKind.Record, Start = e.Start, End = e.End, Next = e.Next, LineNumber = e.LineNumber, Indented = e.Indented,
                    Tokens = e.Tokens, Origin = origin, OriginFromDirective = fromDirective, TtlDirective = ttlDirective,
                    OwnerToken = ownerToken, TtlToken = ttlToken, ClassToken = classToken, TypeToken = typeToken, Owner = owner,
                    Ttl = effectiveTtl, Broken = e.Broken,
                };
                if (read is { } r && owner is not null)
                {
                    line.Record = new DnsZoneResourceRecord
                    {
                        Name = owner.EndsWith('.') ? owner[..^1] : owner,
                        Timeout = effectiveTtl,
                        RecordType = type,
                        Value = r.Value,
                        Priority = r.Priority,
                        Line = line,
                    };
                }
                lines.Add(line);
            }
            var end = new DnsZoneLine
            {
                Kind = DnsZoneLineKind.Other, Start = entries.Count > 0 ? entries[^1].Next : 0, LineNumber = (entries.Count > 0 ? entries[^1].LineNumber : 0) + 1,
                Origin = origin, OriginFromDirective = fromDirective, TtlDirective = ttlDirective, Ttl = ttlDirective ?? lastTtl ?? soaMinimum ?? 0,
            };
            return (lines, end);
        }

        /// <summary>The data of a record as stored for comparison; null when it isn't what the type needs.</summary>
        private static (string Value, int? Priority)? ReadRecord(DnsZoneResourceType type, IReadOnlyList<DnsZoneToken> data, string? origin)
        {
            static bool Number(DnsZoneToken t, out int value) =>
                int.TryParse(t.Value, NumberStyles.None, CultureInfo.InvariantCulture, out value) && !t.Quoted;
            string NameValue(DnsZoneToken t) => Absolute(t.Value, origin) ?? t.Value;

            switch (type)
            {
                case DnsZoneResourceType.A or DnsZoneResourceType.AAAA:
                    return data.Count == 1 ? (data[0].Value, null) : null;
                case DnsZoneResourceType.CNAME or DnsZoneResourceType.NS:
                    return data.Count == 1 ? (NameValue(data[0]).ToLowerInvariant(), null) : null;
                case DnsZoneResourceType.PTR:
                    return data.Count == 1 ? (NameValue(data[0]), null) : null;
                case DnsZoneResourceType.MX:
                    return data.Count == 2 && Number(data[0], out var preference) ? (NameValue(data[1]), preference) : null;
                case DnsZoneResourceType.SRV:
                    return data.Count == 4 && Number(data[0], out var priority) && Number(data[1], out var weight) && Number(data[2], out var port)
                        ? ($"{priority} {weight} {port} {NameValue(data[3])}", null)
                        : null;
                case DnsZoneResourceType.TXT:
                    if (data.Count == 0)
                    {
                        return null;
                    }
                    // Quoted strings are one text, as the resolvers' answer is read; words without quotes stay the line's
                    // rest, as before 1.31 (BIND would make each word a string of its own).
                    return data.Any(t => t.Quoted)
                        ? (string.Concat(data.Select(t => t.Value)), null)
                        : (string.Join(' ', data.Select(t => t.Value)), null);
                case DnsZoneResourceType.SOA:
                    if (data.Count != 7)
                    {
                        return null;
                    }
                    var timers = new List<string>();
                    foreach (var t in data.Skip(2))
                    {
                        if (t.Quoted || !TryParseTtl(t.Value, out var seconds) && !uint.TryParse(t.Value, out _))
                        {
                            return null;
                        }
                        timers.Add(t.Value.All(char.IsAsciiDigit) ? t.Value : seconds.ToString(CultureInfo.InvariantCulture));
                    }
                    return ($"{NameValue(data[0])} {NameValue(data[1])} {string.Join(' ', timers)}", null);
                case DnsZoneResourceType.CAA:
                    if (data.Count < 3 || !Number(data[0], out var flags) || flags > 255)
                    {
                        return null;
                    }
                    var caaValue = data.Count == 3 ? data[2].Value : string.Join(' ', data.Skip(2).Select(t => t.Value));
                    return ($"{flags} {data[1].Value.ToLowerInvariant()} {DnsRecordValues.Quote(caaValue)}", null);
                default:
                    return null;
            }
        }
    }
}
