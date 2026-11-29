using System.Text;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PNMTD.Api.V1.Contracts;

namespace PNMTD.Checklists;

/// <summary>
/// A KB page's task lists read as a checklist (docs/checklists-plan.md §4.3). Its headings become sections, and each task list item
/// (<c>- [ ]</c>, <c>- [x]</c>) a <i>Check</i> item, in order, nested ones after their parent. What else an item holds (more
/// paragraphs, a plain nested list, code) becomes its help, as Markdown; text under a heading before its first item becomes the
/// section's help. Headings without items are left out, and items before the first heading go into a section <i>Tasks</i>.
/// </summary>
public static class ChecklistImport
{
    public const string DefaultSection = "Tasks";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    private sealed class Section(string title)
    {
        public string Title { get; } = title;
        public List<string> Help { get; } = [];
        public List<ChecklistItemRequest> Items { get; } = [];
    }

    /// <summary>The sections, as the editor would send them; empty when the page has no task list.</summary>
    public static IReadOnlyList<ChecklistSectionRequest> Read(string markdown)
    {
        var source = (markdown ?? "").Replace("\r\n", "\n");
        var document = Markdown.Parse(source, Pipeline);
        var sections = new List<Section>();
        Section? current = null;
        Section Current() => current ??= Add(new Section(DefaultSection));
        Section Add(Section s)
        {
            sections.Add(s);
            return s;
        }
        foreach (var block in document)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    current = Add(new Section(Cut(InlineText(heading.Inline), ChecklistRules.MaxTitle)));
                    break;
                case ListBlock list:
                    Walk(list, source, Current);
                    break;
                default:
                    // Text under a heading, before its first item: the section's help.
                    if (current is { Items.Count: 0 } && Source(source, block) is { Length: > 0 } text)
                    {
                        current.Help.Add(text);
                    }
                    break;
            }
        }
        return sections.Where(s => s.Items.Count > 0)
            .Select(s => new ChecklistSectionRequest(null, s.Title.Length > 0 ? s.Title : DefaultSection,
                s.Help.Count == 0 ? null : Cut(string.Join("\n\n", s.Help), ChecklistRules.MaxSectionHelp), s.Items))
            .ToList();
    }

    /// <summary>The task items of a list and of the lists nested in it, in order.</summary>
    private static void Walk(ListBlock list, string source, Func<Section> section)
    {
        foreach (var li in list.OfType<ListItemBlock>())
        {
            var first = li.Count > 0 ? li[0] as ParagraphBlock : null;
            var task = first?.Inline?.FirstChild as TaskList;
            if (task is null)
            {
                // A plain item: only the task lists nested in it count.
                foreach (var nested in li.OfType<ListBlock>())
                {
                    Walk(nested, source, section);
                }
                continue;
            }
            var text = InlineText(first!.Inline);
            var help = new List<string>();
            var nestedTasks = new List<ListBlock>();
            foreach (var child in li.Skip(1))
            {
                if (child is ListBlock nested && HasTask(nested))
                {
                    nestedTasks.Add(nested);
                }
                else if (Source(source, child) is { Length: > 0 } more)
                {
                    help.Add(more);
                }
            }
            if (text.Length > ChecklistRules.MaxText)
            {
                help.Insert(0, text);
                text = Cut(text, ChecklistRules.MaxText);
            }
            if (text.Length > 0)
            {
                section().Items.Add(new ChecklistItemRequest(null, text, help.Count == 0 ? null : Cut(string.Join("\n\n", help), ChecklistRules.MaxItemHelp),
                    null, ChecklistItemKind.Check, true, false, null, null, null, ChecklistPhoto.None));
            }
            foreach (var nested in nestedTasks)
            {
                Walk(nested, source, section);
            }
        }
    }

    private static bool HasTask(ListBlock list) =>
        list.OfType<ListItemBlock>().Any(li => (li.Count > 0 && li[0] is ParagraphBlock { Inline.FirstChild: TaskList })
            || li.OfType<ListBlock>().Any(HasTask));

    /// <summary>A block's Markdown as written, without the indentation of the list it is in.</summary>
    private static string Source(string source, Block block)
    {
        if (block.Span.IsEmpty || block.Span.Start < 0 || block.Span.End >= source.Length + 1)
        {
            return "";
        }
        var start = source.LastIndexOf('\n', Math.Max(0, block.Span.Start - 1)) + 1;
        var lines = source[start..Math.Min(source.Length, block.Span.End + 1)].Split('\n');
        var indent = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        return string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart())).Trim();
    }

    /// <summary>What a reader sees of a line: the text, code without its backticks, link texts; the task's box left out.</summary>
    private static string InlineText(ContainerInline? inline)
    {
        if (inline is null)
        {
            return "";
        }
        var text = new StringBuilder();
        void Walk(Inline? node)
        {
            for (; node is not null; node = node.NextSibling)
            {
                switch (node)
                {
                    case TaskList:
                        break;
                    case LiteralInline literal:
                        text.Append(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        text.Append(code.Content);
                        break;
                    case AutolinkInline auto:
                        text.Append(auto.Url);
                        break;
                    case LineBreakInline:
                        text.Append(' ');
                        break;
                    case ContainerInline container:
                        Walk(container.FirstChild);
                        break;
                }
            }
        }
        Walk(inline.FirstChild);
        return string.Join(' ', text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>At most <paramref name="max"/> characters, at a space where there is one near the end.</summary>
    private static string Cut(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }
        var cut = text[..(max - 1)];
        var space = cut.LastIndexOf(' ');
        return (space > max / 2 ? cut[..space] : cut).TrimEnd() + "…";
    }
}
