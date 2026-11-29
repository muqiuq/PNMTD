using System.Text.RegularExpressions;
using PNMTD.Models.Db;

namespace PNMTD.Repositories;

/// <summary>A repository URL as the app checks it (docs/git-repositories-plan.md §5.1): its form, host, and whether it fits the access.</summary>
public sealed record RepositoryUrl(string Url, string Host, bool Ssh);

/// <summary>
/// The three URL forms of §5.1, checked in the app to tell people early, and again by the git service, which decides (§15.2):
/// <c>ssh://[user@]host[:port]/path</c>, <c>user@host:path</c> and <c>https://host[:port]/path</c>. Anything else is refused, and so are
/// credentials in the URL, a host starting with <c>-</c>, and spaces or control characters anywhere.
/// </summary>
public static partial class RepositoryUrls
{
    public const int MaxLength = 500;

    /// <summary>The URL, or the reason it isn't one (for the field <c>url</c>).</summary>
    public static (RepositoryUrl? Url, string? Error) Parse(string? raw)
    {
        var url = (raw ?? "").Trim();
        if (url.Length == 0)
        {
            return (null, "The repository's address: ssh://…, git@host:path or https://….");
        }
        if (url.Length > MaxLength)
        {
            return (null, $"At most {MaxLength} characters.");
        }
        if (url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return (null, "No spaces or control characters.");
        }
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Plain http:// isn't allowed: https://, or SSH.");
        }
        if (url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            {
                return (null, "Not a valid address.");
            }
            var https = uri.Scheme == Uri.UriSchemeHttps;
            if (https ? uri.UserInfo.Length > 0 : uri.UserInfo.Contains(':'))
            {
                return (null, https ? "No user name or password in the address: enter them below." : "No password in the address.");
            }
            if (uri.AbsolutePath.Trim('/').Length == 0)
            {
                return (null, "The address needs the repository's path.");
            }
            if (!uri.Query.Equals("", StringComparison.Ordinal) || uri.Fragment.Length > 0)
            {
                return (null, "No ? or # in the address.");
            }
            return HostOk(uri.IdnHost) is { } error ? (null, error) : (new RepositoryUrl(url, uri.IdnHost.ToLowerInvariant(), !https), null);
        }
        if (url.Contains("://", StringComparison.Ordinal) || url.StartsWith("ext::", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Only ssh://, git@host:path and https:// are allowed.");
        }
        // scp-like: user@host:path, the user required (it is git for every common host).
        var scp = ScpLike().Match(url);
        if (!scp.Success)
        {
            return (null, "Only ssh://, git@host:path and https:// are allowed.");
        }
        var host = scp.Groups["host"].Value;
        return HostOk(host) is { } hostError ? (null, hostError) : (new RepositoryUrl(url, host.ToLowerInvariant(), true), null);
    }

    /// <summary>Whether the access fits the URL's form: SSH keys over SSH, HTTPS access over https://.</summary>
    public static bool Fits(RepositoryUrl url, RepositoryAccess access) =>
        access == RepositoryAccess.SshKey ? url.Ssh : !url.Ssh;

    /// <summary>A name from the URL: <c>git@host:infra/network-docs.git</c> → <c>network-docs</c>.</summary>
    public static string NameOf(string url)
    {
        var last = url.TrimEnd('/').Split('/', ':').LastOrDefault() ?? "";
        return last.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? last[..^4] : last;
    }

    /// <summary>The SSH key's comment: <c>pnmt:network-docs</c>, letters, digits, dot, dash and underscore only.</summary>
    public static string KeyComment(string name)
    {
        var slug = Slug().Replace(name.Trim().ToLowerInvariant(), "-").Trim('-');
        return "pnmt:" + (slug.Length == 0 ? "repository" : slug.Length > 60 ? slug[..60] : slug);
    }

    private static string? HostOk(string host) =>
        host.Length == 0 ? "The address needs a host."
        : host.StartsWith('-') ? "A host can't start with -."
        : host.Length > 253 ? "The host is too long."
        : null;

    [GeneratedRegex(@"^(?<user>[A-Za-z0-9._~-]+)@(?<host>[A-Za-z0-9.\-\[\]:]+?):(?<path>[^/].*)$")]
    private static partial Regex ScpLike();

    [GeneratedRegex(@"[^a-z0-9._-]+")]
    private static partial Regex Slug();
}
