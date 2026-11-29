using System.Text.RegularExpressions;

namespace PNMTD.Repositories.Service;

/// <summary>An answer of the git service that isn't 200: its status and <see cref="GitProblem"/> (GitServiceContracts.cs).</summary>
public sealed class GitServiceProblemException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;

    public string Code { get; } = code;

    public static GitServiceProblemException Invalid(string message) => new(StatusCodes.Status400BadRequest, GitFailures.Invalid, message);

    public static GitServiceProblemException NotFound(string message) => new(StatusCodes.Status404NotFound, GitFailures.NotFound, message);
}

public enum RemoteScheme { Ssh, Https, File }

/// <summary>
/// A repository's remote as the git service checked it (docs/git-repositories-plan.md §5.1, §15.2): the URL git gets, its host, port and
/// user. <see cref="HostSpec"/> is the host as known_hosts names it: <c>github.com</c>, or <c>[ssh.github.com]:443</c> on another port.
/// </summary>
public sealed record GitRemote(RemoteScheme Scheme, string Url, string Host, int Port, string? User, string Path)
{
    public string HostSpec => Port == 22 ? Host : $"[{Host}]:{Port}";
}

/// <summary>
/// Everything a request names, checked in the git service whatever the app sends (§15.3): ids are GUIDs (the only thing that becomes a
/// file name), commits 40 or 64 hex digits, paths git paths without <c>..</c>, branches as <c>git check-ref-format --branch</c> takes
/// them, and remotes in one of three forms on an allowed host.
/// </summary>
public static partial class ServiceInput
{
    public const int MaxPath = 1024;

    public const int MaxUrl = 500;

    public static Guid Id(string? value) =>
        Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id : throw GitServiceProblemException.Invalid("The id isn't a GUID.");

    public static string Commit(string? value) =>
        value is not null && CommitPattern().IsMatch(value) ? value : throw GitServiceProblemException.Invalid("A commit is 40 or 64 lower-case hex digits.");

    public static bool IsCommit(string? value) => value is not null && CommitPattern().IsMatch(value);

    /// <summary>A git path, <c>""</c> for the root when <paramref name="allowRoot"/>; one trailing <c>/</c> is dropped.</summary>
    public static string Path(string? value, bool allowRoot)
    {
        var path = value ?? "";
        if (path.EndsWith('/') && path.Length > 1)
        {
            path = path[..^1];
        }
        if (path.Length == 0)
        {
            return allowRoot ? "" : throw GitServiceProblemException.Invalid("A path is needed.");
        }
        if (path.Length > MaxPath)
        {
            throw GitServiceProblemException.Invalid($"A path has at most {MaxPath} characters.");
        }
        if (path.StartsWith('/') || path.StartsWith('-'))
        {
            throw GitServiceProblemException.Invalid("A path starts with neither / nor -.");
        }
        if (path.Any(c => c < ' ' || c == '\u007f'))
        {
            throw GitServiceProblemException.Invalid("A path has no control characters.");
        }
        if (path.Split('/').Any(s => s.Length == 0 || s is "." or ".."))
        {
            throw GitServiceProblemException.Invalid("A path has no empty, . or .. parts.");
        }
        return path;
    }

    /// <summary>A branch name as <c>git check-ref-format --branch</c> accepts it, and nothing that git would read as an option or a revision.</summary>
    public static string Branch(string? value)
    {
        var b = value ?? "";
        var bad = b.Length is 0 or > 255
            || b.StartsWith('-') || b.StartsWith('/') || b.EndsWith('/') || b.EndsWith('.') || b == "@"
            || b.Contains("..", StringComparison.Ordinal) || b.Contains("@{", StringComparison.Ordinal) || b.Contains("//", StringComparison.Ordinal)
            || b.Any(c => c <= ' ' || c == '\u007f' || "~^:?*[\\".Contains(c))
            || b.Split('/').Any(part => part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal));
        return bad ? throw GitServiceProblemException.Invalid("Not a branch name git accepts.") : b;
    }

    /// <summary>An SSH key's comment: letters, digits and <c>._:@+-</c>, at most 80; others become <c>-</c>.</summary>
    public static string KeyComment(string? value)
    {
        var comment = new string((value ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || "._:@+-".Contains(c) ? c : '-').ToArray()).Trim('-');
        return comment.Length == 0 ? "pnmt" : comment.Length > 80 ? comment[..80] : comment;
    }

    /// <summary>
    /// A remote (§5.1): <c>ssh://[user@]host[:port]/path</c>, <c>user@host:path</c> or <c>https://host[:port]/path</c>, without credentials,
    /// query or fragment. <c>http://</c>, <c>git://</c>, <c>ext::</c> and any other transport are refused; <c>file://</c> only for the
    /// tests and the fixtures of <c>pnmtd dev fake-git</c> (<paramref name="allowFile"/>, never a setting).
    /// </summary>
    public static GitRemote Remote(string? value, bool allowFile = false)
    {
        var url = (value ?? "").Trim();
        if (url.Length == 0)
        {
            throw GitServiceProblemException.Invalid("A URL is needed.");
        }
        if (url.Length > MaxUrl)
        {
            throw GitServiceProblemException.Invalid($"A URL has at most {MaxUrl} characters.");
        }
        if (url.Any(c => c <= ' ' || c == '\u007f'))
        {
            throw GitServiceProblemException.Invalid("A URL has no spaces or control characters.");
        }
        if (url.StartsWith('-'))
        {
            throw GitServiceProblemException.Invalid("A URL doesn't start with -.");
        }
        if (url.Contains("::", StringComparison.Ordinal))
        {
            throw GitServiceProblemException.Invalid("Transports like ext:: aren't allowed: ssh://, user@host:path or https:// only.");
        }
        var scheme = SchemePattern().Match(url);
        if (scheme.Success)
        {
            var name = scheme.Groups[1].Value.ToLowerInvariant();
            return name switch
            {
                "https" => Https(url),
                "ssh" => Ssh(url),
                "file" when allowFile => File(url),
                "http" => throw GitServiceProblemException.Invalid("Plain http:// isn't allowed: use https://."),
                "git" => throw GitServiceProblemException.Invalid("git:// isn't allowed: use ssh:// or https://."),
                _ => throw GitServiceProblemException.Invalid($"{name}:// isn't allowed: ssh://, user@host:path or https:// only."),
            };
        }
        var scp = ScpPattern().Match(url);
        if (!scp.Success)
        {
            throw GitServiceProblemException.Invalid("Not a git URL: ssh://host/path, user@host:path or https://host/path.");
        }
        var user = scp.Groups["user"].Success ? scp.Groups["user"].Value : null;
        var host = Host(scp.Groups["host"].Value);
        var path = scp.Groups["path"].Value;
        if (path.StartsWith('-'))
        {
            throw GitServiceProblemException.Invalid("The path doesn't start with -.");
        }
        if (user is not null && user.StartsWith('-'))
        {
            throw GitServiceProblemException.Invalid("The user doesn't start with -.");
        }
        return new GitRemote(RemoteScheme.Ssh, url, host, 22, user, path);
    }

    private static GitRemote Https(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw GitServiceProblemException.Invalid("Not an https:// URL.");
        }
        if (uri.UserInfo.Length > 0)
        {
            throw GitServiceProblemException.Invalid("No user name or password in the URL: enter them below.");
        }
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw GitServiceProblemException.Invalid("No query or fragment in the URL.");
        }
        var host = Host(uri.Host);
        var path = uri.AbsolutePath;
        if (path.Length <= 1)
        {
            throw GitServiceProblemException.Invalid("The URL names no repository.");
        }
        var hostPart = uri.HostNameType == UriHostNameType.IPv6 ? $"[{host}]" : host;
        return new GitRemote(RemoteScheme.Https, $"https://{hostPart}{(uri.IsDefaultPort ? "" : $":{uri.Port}")}{path}", host, uri.Port, null, path);
    }

    private static GitRemote Ssh(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "ssh")
        {
            throw GitServiceProblemException.Invalid("Not an ssh:// URL.");
        }
        if (uri.UserInfo.Contains(':'))
        {
            throw GitServiceProblemException.Invalid("No password in the URL: SSH uses the repository's key.");
        }
        var user = uri.UserInfo.Length == 0 ? null : Uri.UnescapeDataString(uri.UserInfo);
        if (user is not null && !UserPattern().IsMatch(user))
        {
            throw GitServiceProblemException.Invalid("The user name has letters, digits, . _ and - only.");
        }
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            throw GitServiceProblemException.Invalid("No query or fragment in the URL.");
        }
        var host = Host(uri.Host);
        var path = uri.AbsolutePath;
        if (path.Length <= 1)
        {
            throw GitServiceProblemException.Invalid("The URL names no repository.");
        }
        var port = uri.Port > 0 ? uri.Port : 22;
        var hostPart = uri.HostNameType == UriHostNameType.IPv6 ? $"[{host}]" : host;
        return new GitRemote(RemoteScheme.Ssh, $"ssh://{(user is null ? "" : user + "@")}{hostPart}{(port == 22 ? "" : $":{port}")}{path}", host, port, user, path);
    }

    private static GitRemote File(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile || uri.Host.Length > 0)
        {
            throw GitServiceProblemException.Invalid("Not a file:/// URL.");
        }
        return new GitRemote(RemoteScheme.File, uri.AbsoluteUri, "", 0, null, uri.LocalPath);
    }

    private static string Host(string raw)
    {
        var host = raw.Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (host.Length is 0 or > 253 || host.StartsWith('-')
            || !(HostPattern().IsMatch(host) || System.Net.IPAddress.TryParse(host, out _)))
        {
            throw GitServiceProblemException.Invalid("Not a host name.");
        }
        return host;
    }

    /// <summary>The allowlist (§15.2): empty is any host; the tests' and fixtures' file remotes have none.</summary>
    public static void CheckAllowed(GitRemote remote, IReadOnlySet<string> allowed)
    {
        if (remote.Scheme == RemoteScheme.File || allowed.Count == 0 || allowed.Contains(remote.Host))
        {
            return;
        }
        throw new GitServiceProblemException(StatusCodes.Status422UnprocessableEntity, GitFailures.HostNotAllowed,
            $"{remote.Host} isn't in Repositories__AllowedHosts.");
    }

    [GeneratedRegex("^([0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex CommitPattern();

    [GeneratedRegex("^([A-Za-z][A-Za-z0-9+.-]*)://")]
    private static partial Regex SchemePattern();

    [GeneratedRegex(@"^(?:(?<user>[A-Za-z0-9._-]+)@)?(?<host>[A-Za-z0-9.-]+|\[[0-9A-Fa-f:.]+\]):(?<path>[^:][^\s]*)$")]
    private static partial Regex ScpPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex UserPattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*$")]
    private static partial Regex HostPattern();
}
