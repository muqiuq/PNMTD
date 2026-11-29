using System.Globalization;
using System.Text.RegularExpressions;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Models;

namespace PNMTD.Logics;

/// <summary>A code range of a trigger: <c>471</c> is 471–471, <c>473-479</c> is 473–479.</summary>
public readonly record struct LogicCodeRange(int From, int To)
{
    public bool Contains(int code) => code >= From && code <= To;

    public override string ToString() => From == To ? From.ToString(CultureInfo.InvariantCulture) : $"{From}-{To}";
}

/// <summary>What the notification rules did for an event (§6): how many fired, how many people or addresses they reached.</summary>
public sealed record LogicNotifiedFacts(int RulesFired, int Reached);

/// <summary>The trigger on one event: whether it matches, and each part with why (the test shows them, §8.3).</summary>
public sealed record LogicTriggerResult(bool Matches, bool CodesMatch, bool MessageMatches, IReadOnlyList<LogicTestCheck> Parts)
{
    /// <summary>
    /// Whether the event still belongs to an open run (§4.4): its code is one of the trigger's and its message passes the filter. The
    /// change and the notification rules decide only when a run opens: a second 471 counts, and a 200 closes.
    /// </summary>
    public bool StillMatches => CodesMatch && MessageMatches;
}

/// <summary>
/// The trigger (docs/logic-plan.md §4.1), pure: codes and ranges or a kind, <i>when it starts</i> or <i>every event</i>, the message's
/// filter (contains, case-insensitive; or a regular expression with the mail rules' 250 ms timeout, which counts as no match), and what
/// the notification rules did. The gates and the scope come before it; the caller checks them.
/// </summary>
public static class LogicMatcher
{
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>The codes of <c>"471, 473-479"</c>; separators are commas, semicolons or spaces. False with the first bad part.</summary>
    public static bool TryParseCodes(string? text, out IReadOnlyList<LogicCodeRange> ranges, out string? error)
    {
        var list = new List<LogicCodeRange>();
        ranges = list;
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }
        // "471 - 479" with spaces around the dash is one range.
        var normalized = Regex.Replace(text, @"\s*-\s*", "-");
        foreach (var part in normalized.Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = part.IndexOf('-', 1);
            if (dash < 0)
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                {
                    error = $"\"{part}\" is not a code";
                    return false;
                }
                list.Add(new LogicCodeRange(code, code));
                continue;
            }
            if (!int.TryParse(part[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                || !int.TryParse(part[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var to) || to < from)
            {
                error = $"\"{part}\" is not a range of codes";
                return false;
            }
            list.Add(new LogicCodeRange(from, to));
        }
        return true;
    }

    /// <summary>Whether the code is one of the trigger's: its list when it has one, else its kind (by <see cref="StatusCodeRules"/>).</summary>
    public static bool CodeMatches(LogicTrigger trigger, int code) => CodeMatches(trigger, code, out _);

    private static bool CodeMatches(LogicTrigger trigger, int code, out string why)
    {
        if (!string.IsNullOrWhiteSpace(trigger.Codes))
        {
            if (!TryParseCodes(trigger.Codes, out var ranges, out var error))
            {
                why = $"The codes can't be read: {error}.";
                return false;
            }
            var list = string.Join(", ", ranges);
            var hit = ranges.Any(r => r.Contains(code));
            why = hit ? $"{code} is one of {list}." : $"{code} is not one of {list}.";
            return hit;
        }
        var (matches, kind) = trigger.CodeKind switch
        {
            LogicCodeKind.Any => (true, "any code"),
            LogicCodeKind.Ok => (StatusCodeRules.IsSuccess(code), "OK"),
            LogicCodeKind.Warning => (StatusCodeRules.IsWarning(code), "a warning"),
            LogicCodeKind.Failure => (StatusCodeRules.IsFailure(code), "a failure"),
            _ => (!StatusCodeRules.IsSuccess(code), "not OK"),
        };
        why = trigger.CodeKind == LogicCodeKind.Any ? $"{code}: any code." : matches ? $"{code} is {kind}." : $"{code} is not {kind} ({LogicTexts.State(code)}).";
        return matches;
    }

    /// <summary>Whether the message passes the filter; a regular expression that times out or can't be read counts as no match.</summary>
    public static bool MessageMatches(LogicMessageMatch? filter, string? message) => MessageMatches(filter, message, out _);

    private static bool MessageMatches(LogicMessageMatch? filter, string? message, out string why)
    {
        if (filter is null || string.IsNullOrEmpty(filter.Text))
        {
            why = "No filter on the message.";
            return true;
        }
        var text = message ?? "";
        if (filter.Mode == LogicMessageMode.Contains)
        {
            var hit = text.Contains(filter.Text, StringComparison.OrdinalIgnoreCase);
            why = hit ? $"The message contains \"{filter.Text}\"." : $"The message doesn't contain \"{filter.Text}\".";
            return hit;
        }
        try
        {
            var hit = Regex.IsMatch(text, filter.Text, RegexOptions.None, RegexTimeout);
            why = hit ? $"The message matches /{filter.Text}/." : $"The message doesn't match /{filter.Text}/.";
            return hit;
        }
        catch (RegexMatchTimeoutException)
        {
            why = $"/{filter.Text}/ took longer than 250 ms: counted as no match.";
            return false;
        }
        catch (ArgumentException e)
        {
            why = $"/{filter.Text}/ is not a valid regular expression ({e.Message}).";
            return false;
        }
    }

    /// <summary>
    /// The trigger on an event: its code, the code of the event before (null: none), its message, and what the rules did (null: unknown,
    /// as for a test's sample, which counts as nobody reached).
    /// </summary>
    public static LogicTriggerResult Match(LogicTrigger trigger, int code, int? previousCode, string? message, LogicNotifiedFacts? notified)
    {
        var parts = new List<LogicTestCheck>();
        var codes = CodeMatches(trigger, code, out var codesWhy);
        parts.Add(new LogicTestCheck("Codes", codes, codesWhy));

        bool change;
        if (trigger.Change == LogicChange.EveryEvent)
        {
            change = true;
            parts.Add(new LogicTestCheck("Change", true, "Every event that matches."));
        }
        else if (previousCode is not { } before)
        {
            change = true;
            parts.Add(new LogicTestCheck("Change", true, "No event before this one: a start."));
        }
        else
        {
            change = !CodeMatches(trigger, before);
            parts.Add(new LogicTestCheck("Change", change, change
                ? $"The event before had {before}: a start."
                : $"The event before also had {before}: not a start."));
        }

        var messageOk = MessageMatches(trigger.Message, message, out var messageWhy);
        parts.Add(new LogicTestCheck("Message", messageOk, messageWhy));

        var reached = notified?.Reached ?? 0;
        var (rules, rulesWhy) = trigger.Notified switch
        {
            LogicNotified.NobodyReached => (reached == 0, reached == 0
                ? notified is null ? "No rules' record (a sample): as if none reached anybody." : "No notification rule reached anybody."
                : $"The notification rules reached {reached}."),
            LogicNotified.SomebodyReached => (reached > 0, reached > 0
                ? $"The notification rules reached {reached}."
                : notified is null ? "No rules' record (a sample): as if none reached anybody." : "No notification rule reached anybody."),
            _ => (true, "Whatever the notification rules did."),
        };
        parts.Add(new LogicTestCheck("Notification rules", rules, rulesWhy));

        return new LogicTriggerResult(codes && change && messageOk && rules, codes, messageOk, parts);
    }
}
