using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;

namespace PNMTD.Knowledge;

/// <summary>A Markdown file's YAML front matter as a linked page's prefills read it (docs/git-repositories-plan.md §7.2).</summary>
public sealed record MarkdownFrontMatter(string? Description, IReadOnlyList<string> Tags);

public static partial class MarkdownText
{
    public const int MaxTitle = 160;

    /// <summary>
    /// A linked page's title (docs/git-repositories-plan.md §7.2): the file's first heading, of any level, <c>#</c> or underlined, outside
    /// code blocks, the front matter skipped, as a reader sees it (emphasis and link targets gone, link texts kept); cut at a word to 160
    /// characters with <c>…</c>. No heading, or one under 3 characters: <see cref="FileTitle"/>.
    /// </summary>
    public static string Title(string markdown, string path)
    {
        var body = WithoutFrontMatter(markdown ?? "");
        var document = Markdown.Parse(body, Pipeline);
        if (document.Descendants<HeadingBlock>().FirstOrDefault() is { } heading)
        {
            var reader = new Reader();
            reader.Leaf(heading);
            var text = Spaces().Replace(reader.Text(), " ").Trim();
            if (text.Length >= 3)
            {
                return CutAtWord(text, MaxTitle);
            }
        }
        return FileTitle(path);
    }

    /// <summary>
    /// The file's name as a title: <c>docs/vpn-setup.md</c> → <i>Vpn setup</i>. Shorter than 3 characters, the name with its extension,
    /// then the path.
    /// </summary>
    public static string FileTitle(string path)
    {
        var name = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        var dot = name.LastIndexOf('.');
        var stem = Spaces().Replace((dot > 0 ? name[..dot] : name).Replace('-', ' ').Replace('_', ' '), " ").Trim();
        var title = stem.Length == 0 ? "" : char.ToUpperInvariant(stem[0]) + stem[1..];
        if (title.Length < 3)
        {
            title = name.Length >= 3 ? name : path;
        }
        if (title.Length < 3)
        {
            title = (title + " (file)").Trim();
        }
        return CutAtWord(title, MaxTitle);
    }

    /// <summary>
    /// The front matter's <c>description</c> (or <c>summary</c>) and <c>tags</c> (a list, <c>[a, b]</c> or <c>a, b</c>): a first line
    /// <c>---</c> up to a line <c>---</c> or <c>...</c>. Only these keys are read, without a YAML library; anything else is ignored.
    /// </summary>
    public static MarkdownFrontMatter FrontMatter(string markdown)
    {
        if (FrontMatterBlock(markdown ?? "") is not { } block)
        {
            return new MarkdownFrontMatter(null, []);
        }
        string? description = null;
        string? summary = null;
        var tags = new List<string>();
        var lines = block.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            var m = FrontMatterKey().Match(line);
            if (!m.Success)
            {
                continue;
            }
            var key = m.Groups["key"].Value.ToLowerInvariant();
            var value = m.Groups["value"].Value.Trim();
            switch (key)
            {
                case "description":
                    description = Scalar(value, lines, ref i);
                    break;
                case "summary":
                    summary = Scalar(value, lines, ref i);
                    break;
                case "tags" or "keywords":
                    if (value.Length == 0)
                    {
                        while (i + 1 < lines.Length && FrontMatterItem().Match(lines[i + 1].TrimEnd('\r')) is { Success: true } item)
                        {
                            tags.Add(Unquote(item.Groups["value"].Value.Trim()));
                            i++;
                        }
                    }
                    else
                    {
                        tags.AddRange(value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote));
                    }
                    break;
            }
        }
        var text = description ?? summary;
        return new MarkdownFrontMatter(string.IsNullOrWhiteSpace(text) ? null : CutAtWord(text.Trim(), 300),
            tags.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>The Markdown after its front matter, or all of it.</summary>
    public static string WithoutFrontMatter(string markdown)
    {
        var m = FrontMatterPattern().Match(markdown);
        return m.Success ? markdown[m.Length..] : markdown;
    }

    private static string? FrontMatterBlock(string markdown)
    {
        var m = FrontMatterPattern().Match(markdown);
        return m.Success ? m.Groups["yaml"].Value : null;
    }

    /// <summary>A scalar: plain, quoted, or a block (<c>|</c>, <c>&gt;</c>) of the indented lines after it.</summary>
    private static string Scalar(string value, string[] lines, ref int i)
    {
        if (value is "|" or ">" or "|-" or ">-")
        {
            var parts = new List<string>();
            while (i + 1 < lines.Length && (lines[i + 1].StartsWith(' ') || lines[i + 1].StartsWith('\t') || lines[i + 1].Trim().Length == 0))
            {
                parts.Add(lines[i + 1].Trim());
                i++;
            }
            return string.Join(value.StartsWith('|') ? "\n" : " ", parts).Trim();
        }
        return Unquote(value);
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')) ? value[1..^1] : value;

    /// <summary>The text up to <paramref name="max"/> characters, cut at a word with <c>…</c> when longer.</summary>
    public static string CutAtWord(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }
        var cut = text[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        return (space >= max / 2 ? cut[..space] : cut).TrimEnd() + "…";
    }

    [GeneratedRegex(@"\A(?:﻿)?---[ \t]*\r?\n(?<yaml>(?:.*\r?\n)*?)(?:---|\.\.\.)[ \t]*(?:\r?\n|\z)", RegexOptions.None, 1000)]
    private static partial Regex FrontMatterPattern();

    [GeneratedRegex(@"^(?<key>[A-Za-z_][A-Za-z0-9_-]*)[ \t]*:(?<value>.*)$", RegexOptions.None, 250)]
    private static partial Regex FrontMatterKey();

    [GeneratedRegex(@"^[ \t]*-[ \t]+(?<value>.+)$", RegexOptions.None, 250)]
    private static partial Regex FrontMatterItem();

    [GeneratedRegex(@"\s+", RegexOptions.None, 250)]
    private static partial Regex Spaces();
}
