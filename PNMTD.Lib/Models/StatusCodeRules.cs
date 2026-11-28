namespace PNMTD.Lib.Models;

/// <summary>What a status code means (docs/fix-run1-plan.md §3.1): a success, a warning or a failure.</summary>
public enum CodeKind { Success, Warning, Failure }

/// <summary>
/// The one rule for status codes (docs/fix-run1-plan.md §3.1): 0 to 399 is a success, 900 to 999 a warning, everything else a
/// failure (400 to 899, and 1000 and above, as before). Every place that judges a code uses this, in C# and, through <see cref="Sql"/>,
/// in SQL.
/// </summary>
public static class StatusCodeRules
{
    /// <summary>The last success code; <c>EventEntityPoco.END_OF_SUCCESS_CODES</c> is the same value.</summary>
    public const int SuccessMax = 399;

    public const int WarningMin = 900;

    public const int WarningMax = 999;

    /// <summary>A condition's warning twin is its failure code plus this (docs/fix-run1-plan.md §3.4): 454 → 954.</summary>
    public const int WarningOffset = 500;

    public static CodeKind KindOf(int code) =>
        code <= SuccessMax ? CodeKind.Success
        : code is >= WarningMin and <= WarningMax ? CodeKind.Warning
        : CodeKind.Failure;

    public static bool IsSuccess(int code) => code <= SuccessMax;

    public static bool IsWarning(int code) => code is >= WarningMin and <= WarningMax;

    public static bool IsFailure(int code) => KindOf(code) == CodeKind.Failure;

    /// <summary>The warning twin of a failure code (400 to 499): 454 → 954.</summary>
    public static int WarningOf(int failureCode) => failureCode + WarningOffset;

    /// <summary>
    /// The same rule in SQL, for raw queries: 0 for a success, 1 for a warning, 2 for a failure. <paramref name="column"/> is an
    /// SQL expression (a column name), never user input.
    /// </summary>
    public static string Sql(string column) =>
        $"(CASE WHEN {column} <= {SuccessMax} THEN 0 WHEN {column} BETWEEN {WarningMin} AND {WarningMax} THEN 1 ELSE 2 END)";
}
