using System.Diagnostics;
using System.Text;

namespace PNMTD.Repositories.Service;

/// <summary>
/// A git repository in a local folder, for the tests and the fixtures of <c>pnmtd dev fake-git</c> only (docs/git-repositories-plan.md §17):
/// made with <c>git init</c> on branch <c>main</c>, with commits of files written, changed, deleted, renamed or linked. The git service reaches
/// it as <see cref="Url"/> (<c>file://</c>), which only the tests allow, or through the fixtures' mapping of <c>fixtures.test</c>. Its
/// git runs without the user's configuration, as a fixed author.
/// </summary>
public sealed class LocalRemote
{
    public LocalRemote(string path, bool sha256 = false)
    {
        Path = System.IO.Path.GetFullPath(path);
        Directory.CreateDirectory(Path);
        if (!Directory.Exists(System.IO.Path.Combine(Path, ".git")))
        {
            Git(sha256 ? ["init", "--quiet", "--initial-branch=main", "--object-format=sha256", "."] : ["init", "--quiet", "--initial-branch=main", "."]);
        }
    }

    public string Path { get; }

    /// <summary>The <c>file://</c> URL of the folder.</summary>
    public string Url => new Uri(Path).AbsoluteUri;

    /// <summary>The checked-out branch's newest commit.</summary>
    public string Head => Git("rev-parse", "HEAD").Trim();

    /// <summary>
    /// One commit: <paramref name="files"/> written (UTF-8 text, or bytes for <paramref name="binary"/>), <paramref name="delete"/> removed,
    /// <paramref name="rename"/> moved (old → new), <paramref name="links"/> as symbolic links (path → target). Answers the commit.
    /// </summary>
    public string Commit(string message, IReadOnlyDictionary<string, string>? files = null, IEnumerable<string>? delete = null,
        IReadOnlyDictionary<string, string>? rename = null, IReadOnlyDictionary<string, byte[]>? binary = null,
        IReadOnlyDictionary<string, string>? links = null)
    {
        foreach (var (from, to) in rename ?? new Dictionary<string, string>())
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Full(to))!);
            Git("mv", "--", from, to);
        }
        foreach (var path in delete ?? [])
        {
            Git("rm", "--quiet", "-r", "--", path);
        }
        foreach (var (path, text) in files ?? new Dictionary<string, string>())
        {
            Write(path, Encoding.UTF8.GetBytes(text));
        }
        foreach (var (path, bytes) in binary ?? new Dictionary<string, byte[]>())
        {
            Write(path, bytes);
        }
        foreach (var (path, target) in links ?? new Dictionary<string, string>())
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Full(path))!);
            File.Delete(Full(path));
            File.CreateSymbolicLink(Full(path), target);
            Git("add", "--", path);
        }
        Git("commit", "--quiet", "--allow-empty", "-m", message);
        return Head;
    }

    /// <summary>A new branch at the current commit, checked out (<c>git checkout -b</c>).</summary>
    public void Branch(string name) => Git("checkout", "--quiet", "-b", name);

    public void Checkout(string name) => Git("checkout", "--quiet", name);

    /// <summary>The branch set back to <paramref name="commit"/>, as a force push would leave it.</summary>
    public void ResetHard(string commit) => Git("reset", "--quiet", "--hard", commit);

    private void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Full(path))!);
        File.WriteAllBytes(Full(path), bytes);
        Git("add", "--", path);
    }

    private string Full(string path) => System.IO.Path.Combine(Path, path);

    /// <summary>git in the folder, without the user's or the system's configuration; throws when it fails.</summary>
    public string Git(params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment.Clear();
        start.Environment["PATH"] = "/usr/local/bin:/usr/bin:/bin";
        start.Environment["HOME"] = System.IO.Path.GetTempPath();
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        start.Environment["GIT_AUTHOR_NAME"] = "Fixture Author";
        start.Environment["GIT_AUTHOR_EMAIL"] = "author@fixtures.test";
        start.Environment["GIT_COMMITTER_NAME"] = "Fixture Author";
        start.Environment["GIT_COMMITTER_EMAIL"] = "author@fixtures.test";
        start.Environment["LANG"] = "C";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed in {Path}: {error.Trim()}");
        }
        return output.Result;
    }
}
