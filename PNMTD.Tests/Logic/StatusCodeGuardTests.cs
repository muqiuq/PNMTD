using System.Text.RegularExpressions;

namespace PNMTD.Tests.Logic;

/// <summary>
/// The guard of docs/fix-run1-plan.md §3.1: no code is compared with 399 or 400 outside the one rule (StatusCodeRules, and the web UI's
/// statusCodes.ts), in C#, SQL or the web UI, so new code can't bring the old two-state rule back. HTTP status codes are excluded by
/// name (<c>status</c>, <c>StatusCode</c>); a comparison counts when the name next to it is a code's.
/// </summary>
[TestClass]
public sealed partial class StatusCodeGuardTests
{
    /// <summary>A name, then a comparison with 399 or 400: <c>code &lt;= 399</c>, <c>le."Code" &gt; 399</c>, <c>VerdictCode is not &gt;= 400</c>.</summary>
    [GeneratedRegex(@"(?<name>[A-Za-z_]\w*)""?\s*(?:is\s+(?:not\s+)?)?(?:<=|>=|<|>|==|!=|===|!==)\s*(?:399|400)\b")]
    private static partial Regex NameFirst();

    [GeneratedRegex(@"\b(?:399|400)\s*(?:<=|>=|<|>|==|!=)\s*(?:[\w""]+\.)*""?(?<name>[A-Za-z_]\w*)")]
    private static partial Regex NumberFirst();

    private static readonly string[] Allowed =
    [
        "PNMTD.Lib/Models/StatusCodeRules.cs",
        "PNMTD.Lib/Models/Poco/EventEntityPoco.cs",
        "PNMTD.WebUI/src/api/statusCodes.ts",
    ];

    internal static bool IsCode(string name) =>
        name.Contains("code", StringComparison.OrdinalIgnoreCase) && !name.Equals("status", StringComparison.OrdinalIgnoreCase)
        && !name.Equals("statusCode", StringComparison.OrdinalIgnoreCase);

    /// <summary>The findings in one line: comparisons of a code's name with 399 or 400, and END_OF_SUCCESS_CODES.</summary>
    internal static IEnumerable<string> Findings(string line)
    {
        foreach (Match m in NameFirst().Matches(line))
        {
            if (IsCode(m.Groups["name"].Value))
            {
                yield return m.Value;
            }
        }
        foreach (Match m in NumberFirst().Matches(line))
        {
            if (IsCode(m.Groups["name"].Value))
            {
                yield return m.Value;
            }
        }
        if (line.Contains("END_OF_SUCCESS_CODES", StringComparison.Ordinal))
        {
            yield return "END_OF_SUCCESS_CODES";
        }
    }

    [TestMethod]
    public void ThePatternFindsTheOldRuleAndLeavesHttpAlone()
    {
        foreach (var bad in new[]
        {
            "return code <= 399 ? 'ok' : 'fail'", "WHERE le.\"Code\" > 399 AND", "e.\"Code\" <= 399 AS ok", "items.Where(r => r.VerdictCode is < 400)",
            "if (item.VerdictCode is not >= 400 && !renewed)", "last.Code > 399 ? SensorState.Failing", "if (newStatusCode > EventEntityPoco.END_OF_SUCCESS_CODES",
            "code <= 399 AS ok,", "(prev_code <= 399) <> ok", "lastCode >= 400", "if (400 <= sensor.lastCode)",
        })
        {
            Assert.IsTrue(Findings(bad).Any(), bad);
        }
        foreach (var fine in new[]
        {
            "scope.End(status >= 400 ? AuditOutcome.Failed : AuditOutcome.Succeeded", "error.status >= 400 && error.status < 500",
            "for (var k = 0; k < 400 && day <= end; k++)", "output.Message.Length > 400 ? \"message too long.\" : null",
            "context.Response.StatusCode >= 400", "StatusCodes.Status400BadRequest", "font-weight: 400;", "if (code is >= 0 and <= 999)",
            "headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' }",
        })
        {
            Assert.IsFalse(Findings(fine).Any(), fine);
        }
    }

    [TestMethod]
    public void NoCodeIsComparedWith399Or400OutsideTheRule()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PNMTD.slnx")))
        {
            root = root.Parent;
        }
        Assert.IsNotNull(root, "the repository");
        static bool Built(string f) =>
            f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
        var csharp = new[] { "PNMTD", "PNMTD.Lib" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root.FullName, d), "*.cs", SearchOption.AllDirectories))
            // The migrations are history: what they ran stays as it was.
            .Where(f => !Built(f) && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        var web = Directory.Exists(Path.Combine(root.FullName, "PNMTD.WebUI", "src"))
            ? Directory.EnumerateFiles(Path.Combine(root.FullName, "PNMTD.WebUI", "src"), "*.*", SearchOption.AllDirectories)
                .Where(f => !Built(f) && (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".vue", StringComparison.Ordinal))
                    && !f.EndsWith("schema.d.ts", StringComparison.Ordinal) && !f.EndsWith(".test.ts", StringComparison.Ordinal))
            : [];
        var findings = new List<string>();
        foreach (var file in csharp.Concat(web))
        {
            var relative = Path.GetRelativePath(root.FullName, file).Replace(Path.DirectorySeparatorChar, '/');
            if (Allowed.Contains(relative))
            {
                continue;
            }
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                findings.AddRange(Findings(lines[i]).Select(f => $"{relative}:{i + 1}: {f}"));
            }
        }
        CollectionAssert.AreEqual(Array.Empty<string>(), findings,
            "codes are judged by StatusCodeRules (statusCodes.ts in the web UI), docs/fix-run1-plan.md §3.1:\n" + string.Join("\n", findings));
    }
}
