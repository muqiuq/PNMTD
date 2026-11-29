using System.Collections.Concurrent;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;

namespace PNMTD.Repositories;

/// <summary>
/// A file's newest commit at a commit (docs/git-repositories-plan.md §7.3), for a linked page's strip, the browser and a fetch's revision
/// note. A commit's history never changes, so answers are kept (at most 5,000). A page view never waits long: 3 seconds, and not at all
/// while the git service is known to be down.
/// </summary>
public sealed class RepositoryCommits(GitServiceClient git, RepositoryStatus status)
{
    private const int MaxKept = 5000;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<(Guid Repository, string Commit, string Path), RepositoryCommit?> kept = new();

    public bool MayAnswer => status.MayAnswer;

    /// <summary>The newest commit that changed <paramref name="path"/> up to <paramref name="commit"/>, and whether the git service answered.</summary>
    public async Task<(RepositoryCommit? Commit, bool Answered)> LastAsync(Guid repository, string commit, string path, CancellationToken ct)
    {
        if (kept.TryGetValue((repository, commit, path), out var known))
        {
            return (known, true);
        }
        if (!status.MayAnswer)
        {
            return (null, false);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Wait);
        try
        {
            var log = await git.LogAsync(repository, commit, path, 1, timeout.Token);
            var last = log.Count > 0 ? new RepositoryCommit(log[0].Sha, log[0].Subject, log[0].AuthorName, log[0].Date) : null;
            if (kept.Count >= MaxKept)
            {
                kept.Clear();
            }
            kept[(repository, commit, path)] = last;
            status.Answered();
            return (last, true);
        }
        catch (GitServiceUnavailableException)
        {
            status.Failed(Clock.UtcNow);
            return (null, false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, false);
        }
        catch (GitServiceException)
        {
            // The commit is gone (a force push), or the copy: nothing to show.
            return (null, true);
        }
    }

    /// <summary>A fetch revision's note (§7.5): <c>abc1234 Fix the VPN steps (Jane Doe)</c>, at most 200 characters.</summary>
    public static string Note(string commit, RepositoryCommit? last)
    {
        var text = last is null ? RepositoryPaths.Short(commit) : $"{RepositoryPaths.Short(last.Sha)} {last.Subject} ({last.AuthorName})";
        return text.Length <= 200 ? text : text[..199] + "…";
    }
}
