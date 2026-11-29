using System.Globalization;
using System.Text.RegularExpressions;
using PNMTD.Lib.Models;

namespace PNMTD.Logics;

/// <summary>
/// A trigger's codes (docs/logic-plan.md §4.1): a list of codes and ranges (<c>"471, 473-479"</c>, each 0 to 999, from before to), or when the
/// list is empty a kind (any, OK, warning, failure, not OK) by <see cref="StatusCodeRules"/>. The validator, the cycle check and the task read
/// codes here only, so they never disagree about what a trigger matches.
/// </summary>
public static class LogicCodes
{
    public const int Max = 999;

    /// <summary>At most this many codes and ranges in one list.</summary>
    public const int MaxParts = 100;

    public const string Hint = "Codes and ranges from 0 to 999, separated by commas: 471, 473-479.";

    /// <summary>One code (<see cref="From"/> = <see cref="To"/>) or a range.</summary>
    public readonly record struct CodeRange(int From, int To)
    {
        public bool Contains(int code) => code >= From && code <= To;

        public override string ToString() => From == To ? From.ToString(CultureInfo.InvariantCulture) : $"{From}-{To}";
    }

    /// <summary>Whether a list is given at all: an empty one leaves it to the kind.</summary>
    public static bool HasList(string? codes) => !string.IsNullOrWhiteSpace(codes);

    /// <summary>
    /// The ranges of a list; false with the reason for one that isn't a list. Parts are separated by commas, semicolons or spaces, a range's
    /// dash may have spaces around it ("473 - 479"), as the logic task's matcher reads them (LogicMatcher); each code from 0 to 999.
    /// </summary>
    public static bool TryParse(string? codes, out IReadOnlyList<CodeRange> ranges, out string? error)
    {
        var list = new List<CodeRange>();
        ranges = list;
        error = null;
        if (!HasList(codes))
        {
            return true;
        }
        var normalized = Regex.Replace(codes!, @"\s*-\s*", "-");
        foreach (var part in normalized.Split([',', ';', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            var dash = part.IndexOf('-', 1);
            int from, to;
            if (dash < 0)
            {
                if (!Number(part, out from))
                {
                    error = $"{part} isn't a code. {Hint}";
                    return false;
                }
                to = from;
            }
            else if (!Number(part[..dash], out from) || !Number(part[(dash + 1)..], out to))
            {
                error = $"{part} isn't a range. {Hint}";
                return false;
            }
            if (from > Max || to > Max)
            {
                error = $"{part}: codes go from 0 to {Max}.";
                return false;
            }
            if (from > to)
            {
                error = $"{part}: the range's first code comes first.";
                return false;
            }
            list.Add(new CodeRange(from, to));
        }
        if (list.Count == 0)
        {
            error = Hint;
            return false;
        }
        if (list.Count > MaxParts)
        {
            error = $"At most {MaxParts} codes and ranges.";
            return false;
        }
        return true;
    }

    /// <summary>The ranges of a list, none for one that isn't valid (it matches nothing).</summary>
    public static IReadOnlyList<CodeRange> Parse(string? codes) => TryParse(codes, out var ranges, out _) ? ranges : [];

    /// <summary>Whether a trigger's codes take <paramref name="code"/>: its list when it has one, else its kind.</summary>
    public static bool Matches(LogicTrigger trigger, int code) =>
        HasList(trigger.Codes) ? Parse(trigger.Codes).Any(r => r.Contains(code)) : Matches(trigger.CodeKind, code);

    public static bool Matches(LogicCodeKind kind, int code) => kind switch
    {
        LogicCodeKind.Any => true,
        LogicCodeKind.Ok => StatusCodeRules.IsSuccess(code),
        LogicCodeKind.Warning => StatusCodeRules.IsWarning(code),
        LogicCodeKind.Failure => StatusCodeRules.IsFailure(code),
        LogicCodeKind.NotOk => !StatusCodeRules.IsSuccess(code),
        _ => false,
    };

    /// <summary>"471, 473-479" written back the same way, or the kind's name.</summary>
    public static string Describe(LogicTrigger trigger) =>
        HasList(trigger.Codes) ? string.Join(", ", Parse(trigger.Codes)) : trigger.CodeKind switch
        {
            LogicCodeKind.Any => "any code",
            LogicCodeKind.Ok => "OK",
            LogicCodeKind.Warning => "a warning",
            LogicCodeKind.Failure => "a failure",
            _ => "not OK",
        };

    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && text.Length <= 4;
}
