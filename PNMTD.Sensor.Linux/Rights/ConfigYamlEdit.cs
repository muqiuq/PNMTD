using System.Text;
using System.Text.RegularExpressions;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Linux.Platform;

namespace PNMTD.Sensor.Linux.Rights;

/// <summary>
/// The line-based writer of <c>pnmt-agent config reboot</c> and <c>config remote-update</c> (docs/fix-run1-plan.md §9.1): it edits one
/// top-level block of config.yaml and keeps every other line, comment and blank line as it is. A setting's line keeps its indentation and
/// its comment (in its column); a setting that isn't there is added at the block's end with the template's comment; a block that isn't
/// there is added at the end of the file from the template. YAML isn't re-serialised: the representation model would lose the comments.
/// </summary>
internal static partial class ConfigYamlEdit
{
    [GeneratedRegex(@"^(?<indent>[ \t]+)(?<key>[A-Za-z_][A-Za-z0-9_]*)[ \t]*:(?<rest>.*)$")]
    private static partial Regex Setting();

    /// <summary>The text with <paramref name="values"/> set in <paramref name="block"/> (pure, for the tests); values are YAML as written.</summary>
    public static string Set(string text, string block, IReadOnlyList<(string Key, string Value)> values, string template)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }
        var start = Header(lines, block);
        if (start < 0)
        {
            var fromTemplate = Block(template, block) ?? [$"{block}:"];
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }
            if (lines.Count > 0)
            {
                lines.Add("");
            }
            start = lines.Count;
            lines.AddRange(fromTemplate);
        }
        else if (Split(lines[start][(lines[start].IndexOf(':') + 1)..]) is { Value.Length: > 0 } inline)
        {
            // "reboot: false" or a flow mapping on one line: the block's own line, its comment kept, and the settings below.
            lines[start] = lines[start][..(lines[start].IndexOf(':') + 1)] + inline.Comment;
        }
        var end = start + 1;
        while (end < lines.Count && (lines[end].Trim().Length == 0 || char.IsWhiteSpace(lines[end][0])))
        {
            end++;
        }
        while (end > start + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }
        var indent = Enumerable.Range(start + 1, end - start - 1).Select(i => Setting().Match(lines[i])).FirstOrDefault(m => m.Success)?.Groups["indent"].Value ?? "  ";
        var templateLines = Block(template, block) ?? [];
        foreach (var (key, value) in values)
        {
            var at = -1;
            for (var i = start + 1; i < end; i++)
            {
                if (Setting().Match(lines[i]) is { Success: true } m && m.Groups["key"].Value == key && m.Groups["indent"].Value == indent)
                {
                    at = i;
                    break;
                }
            }
            if (at >= 0)
            {
                lines[at] = Replace(lines[at], value);
                // A value continued below (a list with "- " lines, a mapping): those lines go; comments and blank lines stay.
                for (var next = at + 1; next < end && Indentation(lines[next]) > indent.Length;)
                {
                    if (lines[next].Trim().Length == 0 || lines[next].TrimStart().StartsWith('#'))
                    {
                        next++;
                        continue;
                    }
                    lines.RemoveAt(next);
                    end--;
                }
                continue;
            }
            var model = templateLines.FirstOrDefault(l => Setting().Match(l) is { Success: true } m && m.Groups["key"].Value == key);
            lines.Insert(end, model is null ? $"{indent}{key}: {value}" : indent + Replace(model, value).TrimStart());
            end++;
        }
        return string.Join(newline, lines) + newline;
    }

    /// <summary>A setting's line with another value: its indentation and comment kept, the comment in its column where there is room.</summary>
    private static string Replace(string line, string value)
    {
        var colon = line.IndexOf(':');
        var head = line[..(colon + 1)] + " " + value;
        var (_, comment) = Split(line[(colon + 1)..]);
        if (comment.Length == 0)
        {
            return head;
        }
        var column = line.Length - comment.TrimStart().Length;
        return head.Length < column ? head.PadRight(column) + comment.TrimStart() : head + " " + comment.TrimStart();
    }

    /// <summary>A value and its comment: a <c>#</c> after white space, outside quotes, starts the comment.</summary>
    private static (string Value, string Comment) Split(string rest)
    {
        char? quote = null;
        for (var i = 0; i < rest.Length; i++)
        {
            var c = rest[i];
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(rest[i - 1])))
            {
                var start = i;
                while (start > 0 && char.IsWhiteSpace(rest[start - 1]))
                {
                    start--;
                }
                return (rest[..start].Trim(), rest[start..]);
            }
        }
        return (rest.Trim(), "");
    }

    private static int Header(List<string> lines, string block) =>
        lines.FindIndex(l => l.StartsWith(block, StringComparison.Ordinal) && l.Length > block.Length && l[block.Length..].TrimStart().StartsWith(':'));

    private static int Indentation(string line) => line.Length - line.TrimStart().Length;

    /// <summary>A block's lines in the template: its line and the indented ones below it, without the blank lines at its end.</summary>
    private static List<string>? Block(string template, string block)
    {
        var lines = template.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        var start = Header(lines, block);
        if (start < 0)
        {
            return null;
        }
        var end = start + 1;
        while (end < lines.Count && (lines[end].Trim().Length == 0 || char.IsWhiteSpace(lines[end][0])))
        {
            end++;
        }
        while (end > start + 1 && lines[end - 1].Trim().Length == 0)
        {
            end--;
        }
        return lines[start..end];
    }

    /// <summary>A list as the writer puts it: <c>["04:00", "22:30"]</c>, <c>[sat, sun]</c>, <c>[]</c>.</summary>
    public static string List(IEnumerable<string> items, bool quoted) => "[" + string.Join(", ", items.Select(i => quoted ? $"\"{i}\"" : i)) + "]";

    /// <summary>
    /// Edits <c>/etc/pnmt-agent/config.yaml</c> (§9.1): from the template when there is no file. Refused for a refused file or a link (fix
    /// it by hand first), and when the result doesn't read back as <paramref name="check"/> expects, so a mistake never lands. Written
    /// atomically, root's, with its mode (no wider than 0644; a new file 0644); the service's watch applies it within seconds.
    /// </summary>
    public static AgentRights Apply(string block, IReadOnlyList<(string Key, string Value)> values, Func<AgentRights, string?> check,
        string path = AgentInfo.ConfigFile)
    {
        var link = Native.Stat(path, followLinks: false);
        if (link is { Symlink: true })
        {
            throw new InvalidOperationException($"{path} is a link: edit the file it points to by hand.");
        }
        var exists = link is not null;
        var template = Systemd.Resource("config.yaml");
        if (exists && ConfigYaml.Read(path).Rights is { Source: AgentRights.Refused } refused)
        {
            throw new InvalidOperationException($"{path} is refused ({refused.Problem}): fix it by hand first (pnmt-agent config check).");
        }
        var text = exists ? File.ReadAllText(path) : template;
        var next = Set(text, block, values, template);
        var parsed = ConfigYaml.Parse(next).Rights;
        if ((parsed.Source == AgentRights.Refused ? parsed.Problem : check(parsed)) is { } problem)
        {
            throw new InvalidOperationException($"The edit doesn't read back as intended ({problem}): {path} stays as it was; edit it by hand.");
        }
        var folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder))
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            Native.ChownToRoot(folder);
        }
        const UnixFileMode at644 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        var mode = exists && Native.Stat(path) is { } facts ? facts.Mode & at644 : at644;
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = mode }))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(next);
        }
        File.SetUnixFileMode(temporary, mode);
        Native.ChownToRoot(temporary);
        File.Move(temporary, path, overwrite: true);
        return parsed;
    }
}
