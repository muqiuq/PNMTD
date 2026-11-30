using System.Text.RegularExpressions;
using PNMTD.Models.Db;

namespace PNMTD.Repositories.Service;

/// <summary>
/// git's and ssh's complaints as the failure codes of GitServiceContracts.cs, with a message for people (docs/git-repositories-plan.md §5.1,
/// §5.9). The message is shortened and never holds a URL's credentials (there are none: §5.1), the basic auth header or a key.
/// </summary>
public static partial class GitErrors
{
    public const int MaxMessage = 900;

    public static (string Code, string Message) Classify(GitRunResult result, RepositoryAccess access, string what)
    {
        if (result.TimedOut)
        {
            return (GitFailures.Timeout, $"{what} took too long and was stopped.");
        }
        var error = result.Error;
        if (HostKeyChanged().IsMatch(error))
        {
            return (GitFailures.HostKeyChanged, "The server's host key changed.");
        }
        if (HostKeyUnknown().IsMatch(error))
        {
            return (GitFailures.HostKeyUnknown, "The server's host key isn't trusted yet.");
        }
        if (Certificate().IsMatch(error))
        {
            return (GitFailures.CertificateInvalid, $"The server's certificate isn't trusted ({Line(Certificate().Match(error).Value)}).");
        }
        if (Redirect().IsMatch(error))
        {
            return (GitFailures.Redirected, "The server redirects to another address.");
        }
        if (NotFound().IsMatch(error))
        {
            return (GitFailures.NotFound, access == RepositoryAccess.HttpsPublic
                ? "No such repository, or it isn't public."
                : "No such repository, or no access to it with these credentials.");
        }
        if (AuthRefused().IsMatch(error))
        {
            return access switch
            {
                RepositoryAccess.SshKey => (GitFailures.AuthRefused, "The server doesn't accept the key yet: add it as a deploy key, then test again."),
                RepositoryAccess.HttpsBasic => (GitFailures.AuthRefused, "The server refuses the user name and password (or token)."),
                _ => (GitFailures.NotFound, "No such repository, or it isn't public."),
            };
        }
        if (Network().IsMatch(error))
        {
            return (GitFailures.Network, $"The server can't be reached: {Line(Network().Match(error).Value)}.");
        }
        return (GitFailures.Failed, $"{what} failed: {Shorten(error)}");
    }

    /// <summary>The last meaningful lines of git's errors, at most <see cref="MaxMessage"/> characters.</summary>
    public static string Shorten(string error)
    {
        var lines = error.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("hint:", StringComparison.Ordinal)).TakeLast(3);
        var text = Credentials().Replace(string.Join(" ", lines), "$1***@");
        return text.Length == 0 ? "no message" : text.Length > MaxMessage ? text[..MaxMessage] + "…" : text;
    }

    private static string Line(string value) => value.Trim().TrimEnd('.', ':');

    [GeneratedRegex(@"REMOTE HOST IDENTIFICATION HAS CHANGED|Host key for .* has changed|host key .* differs", RegexOptions.IgnoreCase)]
    private static partial Regex HostKeyChanged();

    [GeneratedRegex(@"Host key verification failed|No [A-Z0-9-]+ host key is known|host key is not known|authenticity of host", RegexOptions.IgnoreCase)]
    private static partial Regex HostKeyUnknown();

    // OpenSSL's curl says "SSL certificate problem: …", GnuTLS's (Debian's and Ubuntu's git) "SSL certificate verification failed: …
    // (CAfile: …)", older ones "server certificate verification failed. CAfile: …".
    [GeneratedRegex(@"SSL certificate problem[^\n]*|(?:SSL|server) certificate verification failed(?:: [^\n(]*)?|self[- ]signed certificate[^\n]*|unable to get local issuer certificate|certificate (has expired|is not yet valid)|no alternative certificate subject name matches[^\n]*|SSL: certificate subject name[^\n]*", RegexOptions.IgnoreCase)]
    private static partial Regex Certificate();

    [GeneratedRegex(@"returned error: 30[12378]|HTTP 30[12378]|unable to update url base from redirection", RegexOptions.IgnoreCase)]
    private static partial Regex Redirect();

    [GeneratedRegex(@"Repository not found|returned error: 404|does not appear to be a git repository|not found\s*$|project you were looking for could not be found|repository .* does not exist|fatal: '.*' does not exist", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex NotFound();

    [GeneratedRegex(@"Permission denied \(publickey|Authentication failed|returned error: 40[13]|could not read (Username|Password)|terminal prompts disabled|Invalid username or password|access denied|HTTP Basic: Access denied", RegexOptions.IgnoreCase)]
    private static partial Regex AuthRefused();

    [GeneratedRegex(@"Could not resolve host[^\n]*|Could not resolve hostname[^\n]*|Connection refused|Connection timed out|Operation timed out|Network is unreachable|No route to host|Failed to connect[^\n]*|Connection reset[^\n]*|Connection closed by[^\n]*|kex_exchange_identification[^\n]*|Temporary failure in name resolution|Couldn't connect to server", RegexOptions.IgnoreCase)]
    private static partial Regex Network();

    [GeneratedRegex(@"(https?://)[^/@\s]+@")]
    private static partial Regex Credentials();
}
