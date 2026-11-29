using System.Text;
using System.Text.RegularExpressions;
using PNMTD.Api;
using PNMTD.Files;

namespace PNMTD.Repositories;

/// <summary>
/// Paths and commits from requests, as the app checks them before asking the git service, which checks again (docs/git-repositories-plan.md
/// §15.3): git paths, never file system paths.
/// </summary>
public static partial class RepositoryPaths
{
    public const int MaxPath = 1024;

    /// <summary>The README a folder shows below its listing (§6), in this order.</summary>
    public static readonly IReadOnlyList<string> ReadmeNames = ["README.md", "readme.md", "Readme.md", "README.markdown", "README"];

    /// <summary>
    /// A git path: forward slashes, no leading <c>./</c> or <c>/</c>, no trailing <c>/</c>, no <c>.</c> or <c>..</c> segments, no NUL or
    /// control characters, at most 1024 characters. <c>""</c> is the root. 400 for anything else.
    /// </summary>
    public static string Normalize(string? raw, bool allowRoot)
    {
        var path = (raw ?? "").Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }
        path = path.Trim('/');
        if (path.Length == 0)
        {
            return allowRoot ? "" : throw ApiException.Invalid("path", "A file's path in the repository.");
        }
        if (path.Length > MaxPath || path.Any(c => c == '\0' || char.IsControl(c)) || path.StartsWith('-')
            || path.Split('/').Any(s => s is "" or "." or ".."))
        {
            throw ApiException.Invalid("path", "A path in the repository: no .., no empty segments, at most 1024 characters.");
        }
        return path;
    }

    /// <summary>A full commit: 40 or 64 hex digits, lower case.</summary>
    public static string Commit(string? raw)
    {
        var commit = (raw ?? "").Trim().ToLowerInvariant();
        return CommitPattern().IsMatch(commit) ? commit : throw ApiException.Invalid("commit", "A commit: 40 or 64 hex digits.");
    }

    public static bool IsMarkdown(string path) =>
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".markdown", StringComparison.OrdinalIgnoreCase);

    public static string Name(string path) => path.Split('/').Last();

    public static string Short(string? commit) => commit is null ? "" : commit.Length > 7 ? commit[..7] : commit;

    /// <summary>UTF-8 without a NUL, the BOM dropped; null when the bytes aren't text.</summary>
    public static string? Text(byte[] bytes)
    {
        if (bytes.AsSpan().IndexOf((byte)0) >= 0)
        {
            return null;
        }
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>A Git LFS pointer: the file's content isn't in the copy (§6).</summary>
    public static bool IsLfsPointer(byte[] bytes) =>
        bytes.Length < 1024 && bytes.AsSpan().StartsWith("version https://git-lfs.github.com/spec/"u8);

    /// <summary>
    /// How bytes may be served (§15.5): an image by its bytes inline with its type; SVG (by name and markup) inline with a sandboxing policy;
    /// anything else null, an attachment.
    /// </summary>
    public static (string ContentType, string? Csp)? Image(byte[] bytes, string path)
    {
        if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && Text(bytes) is { } svg && svg.Contains("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return ("image/svg+xml", SvgPolicy);
        }
        var (_, info, _) = ImageCheck.Check(bytes);
        return info is null ? null : (info.ContentType, null);
    }

    /// <summary>SVG through <c>img</c> can't run scripts; opened directly, this stops them (§15.5).</summary>
    public const string SvgPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex CommitPattern();
}
