using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;

namespace PNMTD.Logics;

/// <summary>Where a text goes (§4.6): a wall and the lounge get plain text without the messages that name people; people get everything.</summary>
public enum LogicTextTarget { Board, Lounge, Person, SensorEvent, Ticket, Note }

/// <summary>The values a text's placeholders take (§4.6).</summary>
public sealed record LogicTextValues(
    string Host,
    string Sensor,
    int Code,
    int? PreviousCode,
    string? Message,
    DateTime EventUtc,
    DateTime? SinceUtc,
    DateTime NowUtc,
    string Logic,
    string? Link,
    int? Count,
    bool MessageNamesPeople);

/// <summary>
/// A logic's texts (docs/logic-plan.md §4.6): the placeholders, the defaults, and filling them in. Values are inserted as plain text: on a
/// board, Markdown in them is escaped; on boards and in the lounge, <c>{message}</c> is left out for sensors whose messages name people, and
/// <c>{link}</c> is only for people, tickets and the lounge. Cut to the target's limit with "…".
/// </summary>
public static partial class LogicTexts
{
    /// <summary>Every placeholder, without its braces.</summary>
    public static readonly IReadOnlyList<string> Placeholders =
        ["host", "sensor", "code", "state", "previousCode", "previousState", "message", "time", "date", "since", "duration", "logic", "link", "count"];

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"[\\`*_\[\]()#!<>|~]")]
    private static partial Regex MarkdownChar();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>The placeholders a text names that don't exist, each once: an error when saving.</summary>
    public static IReadOnlyList<string> Unknown(string? template) =>
        string.IsNullOrEmpty(template) ? []
            : Placeholder().Matches(template).Select(m => m.Groups[1].Value).Where(p => !Placeholders.Contains(p)).Distinct().ToList();

    /// <summary><i>OK</i>, <i>Warning</i> or <i>Failure</i>, by <see cref="StatusCodeRules"/>.</summary>
    public static string State(int code) => StatusCodeRules.KindOf(code) switch
    {
        CodeKind.Success => "OK",
        CodeKind.Warning => "Warning",
        _ => "Failure",
    };

    /// <summary>A title's default: a box's, a notice's, a push's subject. End actions: <i>Resolved: …</i>.</summary>
    public static string DefaultTitle(LogicActionKind kind, bool end) =>
        end ? "Resolved: {sensor}" : kind == LogicActionKind.RedmineTicket ? "{host}: {sensor} — {state}" : "{host}: {sensor}";

    /// <summary>A text's default (§4.6).</summary>
    public static string DefaultText(LogicActionKind kind, bool end) => (kind, end) switch
    {
        (LogicActionKind.LoungeLine, _) => "{state} again after {duration}.",
        (LogicActionKind.SensorEvent, _) => "{logic}: {host}: {sensor} is {state} (code {code}).",
        (LogicActionKind.Acknowledge, _) => "Acknowledged by logic {logic}.",
        (_, true) => "{sensor} is {state} again (since {since}).",
        (LogicActionKind.Pushover or LogicActionKind.Email or LogicActionKind.Address or LogicActionKind.RedmineTicket, false) =>
            "{state} — code {code}. {message}\n{link}",
        _ => "{state} — code {code}. {message}",
    };

    /// <summary>"41 min", "2 h 5 min", "1 d 3 h".</summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }
        if (span.TotalMinutes < 60)
        {
            return $"{Math.Max(0, (int)span.TotalMinutes)} min";
        }
        if (span.TotalHours < 24)
        {
            return span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min";
        }
        return span.Hours == 0 ? $"{(int)span.TotalDays} d" : $"{(int)span.TotalDays} d {span.Hours} h";
    }

    /// <summary>
    /// Fills in <paramref name="template"/> (or <paramref name="fallback"/> when it is empty) and cuts it to <paramref name="max"/> characters.
    /// <paramref name="oneLine"/>: line breaks become spaces (a box's title).
    /// </summary>
    public static string Render(string? template, string fallback, LogicTextValues v, LogicTextTarget target, int max, bool oneLine = false)
    {
        var text = string.IsNullOrWhiteSpace(template) ? fallback : template;
        var wall = target is LogicTextTarget.Board or LogicTextTarget.Lounge;
        string Value(string name) => name switch
        {
            "host" => v.Host,
            "sensor" => v.Sensor,
            "code" => v.Code.ToString(CultureInfo.InvariantCulture),
            "state" => State(v.Code),
            "previousCode" => v.PreviousCode?.ToString(CultureInfo.InvariantCulture) ?? "",
            "previousState" => v.PreviousCode is { } p ? State(p) : "",
            "message" => wall && v.MessageNamesPeople ? "" : (v.Message ?? "").Trim(),
            "time" => Clock.ToLocal(v.EventUtc).ToString("HH:mm", CultureInfo.InvariantCulture),
            "date" => Clock.ToLocal(v.EventUtc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "since" => v.SinceUtc is { } s
                ? $"{Clock.ToLocal(s).ToString("HH:mm", CultureInfo.InvariantCulture)}, {Duration(v.NowUtc - s)}"
                : "",
            "duration" => v.SinceUtc is { } d ? Duration(v.NowUtc - d) : "",
            "logic" => v.Logic,
            "link" => target is LogicTextTarget.Person or LogicTextTarget.Ticket or LogicTextTarget.Lounge ? v.Link ?? "" : "",
            "count" => v.Count?.ToString(CultureInfo.InvariantCulture) ?? "",
            _ => "{" + name + "}",
        };
        var filled = Placeholder().Replace(text, m =>
        {
            var name = m.Groups[1].Value;
            if (!Placeholders.Contains(name))
            {
                return m.Value;
            }
            var value = Value(name).Replace("\0", "");
            return target == LogicTextTarget.Board ? MarkdownChar().Replace(value, @"\$0") : value;
        });
        filled = oneLine ? Whitespace().Replace(filled, " ").Trim() : Tidy(filled);
        return Cut(filled, max);
    }

    /// <summary>Trailing spaces and empty lines that a placeholder left empty go.</summary>
    private static string Tidy(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        var sb = new StringBuilder();
        var blank = false;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                blank = sb.Length > 0;
                continue;
            }
            if (sb.Length > 0)
            {
                sb.Append(blank ? "\n\n" : "\n");
            }
            sb.Append(line);
            blank = false;
        }
        return sb.ToString().Trim();
    }

    /// <summary>At most <paramref name="max"/> characters, with "…" when cut.</summary>
    public static string Cut(string text, int max) => text.Length <= max ? text : text[..Math.Max(0, max - 1)].TrimEnd() + "…";
}
