using System.Globalization;
using System.Text;
using PNMTD.Lib.Models.Enum;

namespace PNMTD.Services.DnsZones;

/// <summary>A record's data to write, as <see cref="DnsZoneFile"/> stores it: names absolute, TXT the text, MX's priority apart.</summary>
public sealed record DnsRecordData(string Value, int? Priority = null);

/// <summary>An edit <see cref="DnsZoneEditor"/> can't make safely; the message says why, for people.</summary>
public sealed class DnsZoneEditException(string message) : Exception(message);

/// <summary>
/// Changes one record, or one name's records of one type, in a zone file's text (docs/fix-run1-plan.md §10.2, step 2), and
/// nothing else: a changed record keeps its line, owner, class, comments and layout, only its TTL and data change; a new
/// one goes after the last record of the same name (else at the end), laid out as that record, named relative to the
/// <c>$ORIGIN</c> in effect there. Records whose owner or TTL came from the line before keep theirs, written out where
/// needed. The SOA's serial goes up: <c>YYYYMMDDnn</c> where it looks like a date, else by one. The result must read as
/// the old records with exactly the change; otherwise the edit is refused.
/// </summary>
public static class DnsZoneEditor
{
    /// <summary>A record's TTL and data. <paramref name="record"/> is one of <paramref name="file"/>'s.</summary>
    public static string Replace(DnsZoneFile file, DnsZoneResourceRecord record, int ttl, DnsRecordData data, DateOnly today)
    {
        var edit = new Edit(file);
        var line = edit.LineOf(record);
        if (record.RecordType == DnsZoneResourceType.SOA)
        {
            throw new DnsZoneEditException("The SOA record changes in the zone file itself.");
        }
        edit.Expect(record, new Expected(record.Name, record.RecordType, ttl, edit.Read(record.RecordType, data, line.Origin)));
        edit.SetData(line, record.RecordType, data);
        edit.SetTtl(line, ttl);
        return edit.Finish(today);
    }

    public static string Delete(DnsZoneFile file, DnsZoneResourceRecord record, DateOnly today)
    {
        var edit = new Edit(file);
        var line = edit.LineOf(record);
        if (record.RecordType == DnsZoneResourceType.SOA)
        {
            throw new DnsZoneEditException("The SOA record stays: without it, the zone file isn't one.");
        }
        edit.Expect(record, null);
        edit.Remove(line);
        return edit.Finish(today);
    }

    /// <summary>A new record; <paramref name="name"/> absolute, with or without its dot.</summary>
    public static string Add(DnsZoneFile file, string name, DnsZoneResourceType type, int ttl, DnsRecordData data, DateOnly today)
    {
        if (type == DnsZoneResourceType.SOA)
        {
            throw new DnsZoneEditException("A zone file has one SOA record.");
        }
        var edit = new Edit(file);
        var absolute = name.TrimEnd('.').ToLowerInvariant() + ".";
        bool Named(DnsZoneLine l) => l.Record is { } r && r.Name.Equals(absolute[..^1], StringComparison.OrdinalIgnoreCase);
        // After its name's records of its type, so a set stays together; else after its name's last.
        var anchor = file.Lines.LastOrDefault(l => Named(l) && l.Record!.RecordType == type) ?? file.Lines.LastOrDefault(Named);
        edit.Insert(anchor, absolute, type, ttl, data);
        return edit.Finish(today);
    }

    /// <summary>
    /// The records of one name and type replaced by <paramref name="values"/> (§10.4): those that stay keep their lines,
    /// changed ones are rewritten in place in order, the rest are deleted or added after the last of them; TTLs stay.
    /// </summary>
    public static string ReplaceSet(DnsZoneFile file, string name, DnsZoneResourceType type, IReadOnlyList<DnsRecordData> values, DateOnly today)
    {
        var key = name.TrimEnd('.');
        var records = file.Records.Where(r => r.RecordType == type && r.Name.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (records.Count == 0 || type == DnsZoneResourceType.SOA)
        {
            throw new DnsZoneEditException($"{key} has no {type} record in the zone file to replace.");
        }
        if (values.Count == 0)
        {
            throw new DnsZoneEditException("Nothing to write: delete the records instead.");
        }
        var edit = new Edit(file);
        var open = records.ToList();
        var left = new List<DnsRecordData>();
        foreach (var value in values)
        {
            var same = open.FirstOrDefault(r => DnsRecordValues.Same(type, r.Value, r.Priority, value.Value, value.Priority) && r.Priority == value.Priority);
            if (same is not null)
            {
                open.Remove(same);
            }
            else
            {
                left.Add(value);
            }
        }
        for (var i = 0; i < Math.Min(open.Count, left.Count); i++)
        {
            var line = edit.LineOf(open[i]);
            edit.Expect(open[i], new Expected(open[i].Name, type, open[i].Timeout, edit.Read(type, left[i], line.Origin)));
            edit.SetData(line, type, left[i]);
        }
        foreach (var gone in open.Skip(left.Count))
        {
            edit.Expect(gone, null);
            edit.Remove(edit.LineOf(gone));
        }
        var last = records[^1];
        foreach (var added in left.Skip(open.Count))
        {
            edit.Insert(last.Line, key + ".", type, last.Timeout, added);
        }
        return edit.Finish(today);
    }

    /// <summary>
    /// The next serial: a date serial (<c>2026112801</c>) becomes today's first (<c>2026112900</c>) or goes up by one; any
    /// other by one.
    /// </summary>
    public static uint NextSerial(uint serial, DateOnly today)
    {
        var text = serial.ToString(CultureInfo.InvariantCulture);
        if (text.Length == 10 && DateOnly.TryParseExact(text[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            var first = uint.Parse(today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "00", CultureInfo.InvariantCulture);
            return serial < first ? first : serial + 1;
        }
        return serial == uint.MaxValue ? 1 : serial + 1;
    }

    private sealed record Expected(string Name, DnsZoneResourceType Type, int Ttl, (string Value, int? Priority) Data);

    /// <summary>One line's text and its changes, made when the edit finishes.</summary>
    private sealed class Piece(DnsZoneLine line)
    {
        public DnsZoneLine Line { get; } = line;
        public List<(int Start, int End, string With)> Splices { get; } = [];
        public List<NewLine> After { get; } = [];
        public bool Removed { get; set; }
        public string? Owner { get; set; }
        public int? PinnedTtl { get; set; }
        public bool TtlChanged => Splices.Any(s => s.Start == TtlStart);
        public int TtlStart = -1;
    }

    private sealed record NewLine(string Owner, int? Ttl, string Text);

    private sealed class Edit
    {
        private readonly DnsZoneFile file;
        private readonly string raw;
        private readonly string newline;
        private readonly List<Piece> pieces;
        private readonly Dictionary<int, Piece> byStart;
        private readonly List<(DnsZoneResourceRecord Old, Expected? New)> changes = [];
        private readonly List<Expected> added = [];

        public Edit(DnsZoneFile file)
        {
            this.file = file;
            raw = file.Raw;
            newline = raw.Contains("\r\n") ? "\r\n" : "\n";
            pieces = file.Lines.Select(l => new Piece(l)).ToList();
            byStart = pieces.ToDictionary(p => p.Line.Start);
        }

        public DnsZoneLine LineOf(DnsZoneResourceRecord record) =>
            record.Line is { } line && byStart.TryGetValue(line.Start, out var piece) && ReferenceEquals(piece.Line.Record, record)
                ? line
                : throw new DnsZoneEditException("The record is no longer where it was in the zone file: reload the page.");

        public (string, int?) Read(DnsZoneResourceType type, DnsRecordData data, string? origin)
        {
            var text = DnsRecordValues.Format(type, data.Value, data.Priority);
            var read = DnsZoneFile.ReadData(type, text, origin)
                ?? throw new DnsZoneEditException($"\"{text}\" isn't {Article(type)} {type} record's data.");
            if (!DnsRecordValues.Same(type, read.Value, read.Priority, data.Value, data.Priority) || read.Priority != data.Priority)
            {
                throw new DnsZoneEditException($"\"{text}\" would read as \"{DnsRecordValues.Display(type, read.Value, read.Priority)}\".");
            }
            return read;
        }

        private static string Article(DnsZoneResourceType type) => type is DnsZoneResourceType.A or DnsZoneResourceType.AAAA
            or DnsZoneResourceType.MX or DnsZoneResourceType.NS or DnsZoneResourceType.SRV ? "an" : "a";

        public void Expect(DnsZoneResourceRecord old, Expected? replacement) => changes.Add((old, replacement));

        public void SetData(DnsZoneLine line, DnsZoneResourceType type, DnsRecordData data)
        {
            var tokens = line.Data.ToList();
            if (tokens.Count == 0)
            {
                throw new DnsZoneEditException($"Line {line.LineNumber} has no data to replace.");
            }
            byStart[line.Start].Splices.Add((tokens[0].Start, tokens[^1].End, DnsRecordValues.Format(type, data.Value, data.Priority)));
        }

        public void SetTtl(DnsZoneLine line, int ttl)
        {
            if (ttl == line.Ttl)
            {
                return;
            }
            var piece = byStart[line.Start];
            var text = ttl.ToString(CultureInfo.InvariantCulture);
            if (line.TtlToken is { } t)
            {
                piece.TtlStart = line.Tokens[t].Start;
                piece.Splices.Add((line.Tokens[t].Start, line.Tokens[t].End, text));
            }
            else
            {
                var splice = TtlInsert(line, text);
                piece.TtlStart = splice.Start;
                piece.Splices.Add(splice);
            }
        }

        /// <summary>A TTL written into a line without one: in the blanks before the class (or type) where they're wide enough, so the columns stay.</summary>
        private (int Start, int End, string With) TtlInsert(DnsZoneLine line, string ttl)
        {
            var token = line.ClassToken ?? line.TypeToken!.Value;
            var at = line.Tokens[token].Start;
            var after = token > 0 ? line.Tokens[token - 1].End : line.Start;
            var from = at - ttl.Length - 1;
            return from > after && raw[from..at].All(c => c == ' ') ? (from, at, ttl + " ") : (at, at, ttl + " ");
        }

        public void Remove(DnsZoneLine line) => byStart[line.Start].Removed = true;

        /// <summary>A new record after <paramref name="anchor"/> (null: at the end), laid out as it or as the file's last record.</summary>
        public void Insert(DnsZoneLine? anchor, string absolute, DnsZoneResourceType type, int ttl, DnsRecordData data)
        {
            var context = anchor ?? file.End;
            var read = Read(type, data, context.Origin);
            added.Add(new Expected(absolute[..^1], type, ttl, read));
            var model = anchor ?? file.Lines.LastOrDefault(l => l.Record is not null);
            var owner = DnsRecordValues.Relative(absolute, context.Origin, context.OriginFromDirective);
            // The TTL a record without one gets after the anchor: the $TTL, else the anchor's own (the last written).
            var inherited = context.TtlDirective ?? context.Ttl;
            var writeTtl = ttl != inherited || model?.TtlToken is not null;
            var fields = new List<(string Text, int? Column)> { (owner, 0) };
            if (writeTtl)
            {
                // Where the model has none: just before the class (or the type), whose column stays.
                var ttlText = ttl.ToString(CultureInfo.InvariantCulture);
                var column = Column(model, model?.TtlToken) ?? (Column(model, model?.ClassToken ?? model?.TypeToken) is { } next
                    ? Math.Max(owner.Length + 1, next - ttlText.Length - 1)
                    : null);
                fields.Add((ttlText, column));
            }
            if (model is null || model.ClassToken is not null)
            {
                fields.Add(("IN", Column(model, model?.ClassToken)));
            }
            fields.Add((type.ToString(), Column(model, model?.TypeToken)));
            fields.Add((DnsRecordValues.Format(type, data.Value, data.Priority), Column(model, model?.TypeToken is { } t ? t + 1 : null)));
            var tabs = model is not null && raw[model.Start..model.Tokens[Math.Min(model.Tokens.Count - 1, model.TypeToken ?? 0)].Start].Contains('\t');
            var piece = anchor is null ? null : byStart[anchor.Start];
            var text = Layout(fields, tabs);
            if (piece is null)
            {
                trailing.Add(new NewLine(absolute, writeTtl ? ttl : null, text));
            }
            else
            {
                piece.After.Add(new NewLine(absolute, writeTtl ? ttl : null, text));
            }
        }

        private readonly List<NewLine> trailing = [];

        /// <summary>A token's visual column on its line (tabs every 8).</summary>
        private int? Column(DnsZoneLine? line, int? token)
        {
            if (line is null || token is not { } t || t >= line.Tokens.Count)
            {
                return null;
            }
            var at = line.Tokens[t].Start;
            var column = 0;
            for (var i = line.Start; i < at; i++)
            {
                if (raw[i] is '\n' or '\r')
                {
                    return null;
                }
                column = raw[i] == '\t' ? (column / 8 + 1) * 8 : column + 1;
            }
            return column;
        }

        private static string Layout(List<(string Text, int? Column)> fields, bool tabs)
        {
            var sb = new StringBuilder(fields[0].Text);
            var column = fields[0].Text.Length;
            foreach (var (text, target) in fields.Skip(1))
            {
                do
                {
                    if (tabs)
                    {
                        sb.Append('\t');
                        column = (column / 8 + 1) * 8;
                    }
                    else
                    {
                        sb.Append(' ');
                        column++;
                    }
                }
                while (target is { } c && column < c);
                sb.Append(text);
                column += text.Length;
            }
            return sb.ToString();
        }

        /// <summary>The SOA's serial up, the owners and TTLs the next lines inherited kept, the result checked.</summary>
        public string Finish(DateOnly today)
        {
            var soa = file.Records.FirstOrDefault(r => r.RecordType == DnsZoneResourceType.SOA);
            Expected? newSoa = null;
            if (soa?.Line is { } soaLine && soaLine.Data.ElementAtOrDefault(2) is { } serialToken
                && uint.TryParse(serialToken.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var serial))
            {
                var next = NextSerial(serial, today).ToString(CultureInfo.InvariantCulture);
                byStart[soaLine.Start].Splices.Add((serialToken.Start, serialToken.End, next));
                var parts = soa.Value.Split(' ');
                parts[2] = next;
                newSoa = new Expected(soa.Name, soa.RecordType, soa.Timeout, (string.Join(' ', parts), null));
            }
            KeepInherited();
            var text = Render();
            Check(text, soa, newSoa);
            return text;
        }

        /// <summary>
        /// Lines without an owner or TTL of their own take them from the line before (RFC 1035 §5.1): where an edit changed
        /// what they inherit, theirs is written out.
        /// </summary>
        private void KeepInherited()
        {
            string? owner = null;
            int? oldChain = null;
            int? newChain = null;
            foreach (var piece in pieces)
            {
                var line = piece.Line;
                if (line.Kind == DnsZoneLineKind.Record && !piece.Removed)
                {
                    if (line.Indented && line.Owner is not null && owner is not null && !owner.Equals(line.Owner, StringComparison.OrdinalIgnoreCase))
                    {
                        piece.Owner = DnsRecordValues.Relative(line.Owner, line.Origin, line.OriginFromDirective);
                    }
                    owner = line.Owner ?? owner;
                    if (line.TtlToken is null && !piece.TtlChanged && line.TtlDirective is null && newChain != oldChain)
                    {
                        piece.PinnedTtl = line.Ttl;
                    }
                    if (piece.TtlChanged)
                    {
                        newChain = NewTtl(piece);
                    }
                    else if (line.TtlToken is not null || piece.PinnedTtl is not null)
                    {
                        newChain = line.Ttl;
                    }
                }
                if (line.Kind == DnsZoneLineKind.Record && line.TtlToken is not null)
                {
                    oldChain = line.Ttl;
                }
                foreach (var added in piece.After)
                {
                    owner = added.Owner;
                    newChain = added.Ttl ?? newChain;
                }
            }
        }

        private static int NewTtl(Piece piece)
        {
            var splice = piece.Splices.First(s => s.Start == piece.TtlStart);
            return int.Parse(splice.With.Trim(), CultureInfo.InvariantCulture);
        }

        private string Render()
        {
            var sb = new StringBuilder();
            foreach (var piece in pieces)
            {
                var line = piece.Line;
                if (!piece.Removed)
                {
                    var text = raw[line.Start..line.Next];
                    var splices = piece.Splices.ToList();
                    if (piece.PinnedTtl is { } pinned)
                    {
                        splices.Add(TtlInsert(line, pinned.ToString(CultureInfo.InvariantCulture)));
                    }
                    foreach (var (start, end, with) in splices.OrderByDescending(s => s.Start))
                    {
                        text = text[..(start - line.Start)] + with + text[(end - line.Start)..];
                    }
                    if (piece.Owner is not null)
                    {
                        text = piece.Owner + text;
                    }
                    sb.Append(text);
                }
                foreach (var added in piece.After)
                {
                    AppendLine(sb, added.Text);
                }
            }
            foreach (var added in trailing)
            {
                AppendLine(sb, added.Text);
            }
            return sb.ToString();
        }

        private void AppendLine(StringBuilder sb, string text)
        {
            if (sb.Length > 0 && sb[^1] != '\n')
            {
                sb.Append(newline);
            }
            sb.Append(text).Append(newline);
        }

        private void Check(string text, DnsZoneResourceRecord? soa, Expected? newSoa)
        {
            static string Key(string name, DnsZoneResourceType type, int ttl, string value, int? priority) =>
                $"{name.ToLowerInvariant()}|{type}|{ttl}|{value}|{priority}";

            var expected = new List<string>();
            var replaced = changes.Select(c => c.Old).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var r in file.Records)
            {
                if (replaced.Contains(r))
                {
                    continue;
                }
                if (ReferenceEquals(r, soa) && newSoa is not null)
                {
                    expected.Add(Key(newSoa.Name, newSoa.Type, newSoa.Ttl, newSoa.Data.Value, newSoa.Data.Priority));
                    continue;
                }
                expected.Add(Key(r.Name, r.RecordType, r.Timeout, r.Value, r.Priority));
            }
            foreach (var e in changes.Select(c => c.New).OfType<Expected>().Concat(added))
            {
                expected.Add(Key(e.Name, e.Type, e.Ttl, e.Data.Value, e.Data.Priority));
            }
            var result = new DnsZoneFile(text);
            var actual = result.Records.Select(r => Key(r.Name, r.RecordType, r.Timeout, r.Value, r.Priority)).ToList();
            expected.Sort(StringComparer.Ordinal);
            actual.Sort(StringComparer.Ordinal);
            if (!expected.SequenceEqual(actual, StringComparer.Ordinal) || result.Name != file.Name
                || result.Lines.Count(l => l.Broken) > file.Lines.Count(l => l.Broken))
            {
                throw new DnsZoneEditException("PNMT can't make this change in the zone file without changing other records: edit the zone file instead.");
            }
        }
    }
}
