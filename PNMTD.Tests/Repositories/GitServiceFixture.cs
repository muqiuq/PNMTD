using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories;

/// <summary>
/// The real git service in this process (docs/git-repositories-plan.md §17), on a free port of 127.0.0.1, with a temp data folder and a key
/// of its own. Its remotes are local repositories, reached two ways:
/// <list type="bullet">
/// <item>by the URLs the app accepts, resolved as <c>pnmtd dev fake-git</c> resolves them (<see cref="FakeGitFixtures"/>):
///   <see cref="GitFixtureRemote.HttpsUrl"/> (public, or basic auth with <see cref="FakeGitFixtures.Username"/> /
///   <see cref="FakeGitFixtures.Password"/>), <see cref="GitFixtureRemote.SshUrl"/> (host_key_unknown with
///   <see cref="FakeGitFixtures.HostKey"/> until trusted, then works), <see cref="GitFixtureRemote.SelfSignedUrl"/> (certificate_invalid
///   unless the repository skips verification);</item>
/// <item>by <see cref="GitFixtureRemote.Url"/>, <c>file://</c>, which only these tests allow (the app refuses it).</item>
/// </list>
/// <code>
/// await using var git = await GitServiceFixture.StartAsync();
/// var remote = git.CreateRemote("docs");                    // a unique name per call: docs-1a2b3c4d
/// var first = remote.Commit("First", new Dictionary&lt;string, string&gt; { ["docs/a.md"] = "# A\n" });
/// using var app = new TestApp(settings: git.Settings);      // Repositories:ServiceUrl and Repositories:ServiceKey
/// // a repository with Url = remote.HttpsUrl and Access = HttpsPublic fetches it
/// remote.Commit("Second", files: …, delete: ["docs/old.md"], rename: new Dictionary&lt;string, string&gt; { ["docs/a.md"] = "docs/b.md" });
/// remote.ResetHard(first);                                  // a force push back to an older commit
/// remote.NewHistory("Rewritten", files: …);                 // a force push to a history of its own
/// remote.Branch("release");                                 // a branch at the current commit, checked out
/// </code>
/// <see cref="Client"/> is a <see cref="GitServiceClient"/> on it; <c>configure</c> of <see cref="StartAsync"/> changes the service's
/// settings (Repositories__MaxRepositoryMb, the timeouts, the allowlist) before it starts.
/// </summary>
public sealed class GitServiceFixture : IAsyncDisposable
{
    private GitServiceFixture(string root, RepositoryOptions options, WebApplication app)
    {
        Root = root;
        Options = options;
        App = app;
        ServiceUrl = GitService.Address(app);
    }

    /// <summary>The temp folder: <c>service/</c> the volume, <c>remotes/</c> what <see cref="CreateRemote"/> makes.</summary>
    public string Root { get; }

    public RepositoryOptions Options { get; }

    public WebApplication App { get; }

    public string ServiceUrl { get; }

    public string Key => Options.ServiceKey!;

    /// <summary>The app's settings to reach it: <c>Repositories:ServiceUrl</c> and <c>Repositories:ServiceKey</c>.</summary>
    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Repositories:ServiceUrl"] = ServiceUrl,
        ["Repositories:ServiceKey"] = Key,
    };

    public static async Task<GitServiceFixture> StartAsync(Action<RepositoryOptions>? configure = null, bool allowFileRemotes = true)
    {
        var root = Path.Combine(Path.GetTempPath(), $"pnmtd-git-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "remotes"));
        var fixtures = new FakeGitFixtures(Path.Combine(root, "remotes"));
        var options = new RepositoryOptions
        {
            ServiceKey = $"test-git-key-{Guid.NewGuid():N}",
            DataPath = Path.Combine(root, "service"),
            CloneTimeoutSeconds = 120,
            FetchTimeoutSeconds = 60,
            ReadTimeoutSeconds = 30,
        };
        configure?.Invoke(options);
        var app = GitService.Build(options, new GitServiceExtras { AllowFileRemotes = allowFileRemotes, Fixtures = fixtures },
            "http://127.0.0.1:0", logLevel: LogLevel.Warning);
        await app.StartAsync();
        return new GitServiceFixture(root, options, app);
    }

    /// <summary>A new local repository on branch <c>main</c>, without commits, named <paramref name="name"/> with a suffix of its own.</summary>
    public GitFixtureRemote CreateRemote(string name, bool sha256 = false)
    {
        var unique = $"{name}-{Guid.NewGuid().ToString("N")[..8]}";
        return new GitFixtureRemote(unique, new LocalRemote(Path.Combine(Root, "remotes", unique), sha256));
    }

    /// <summary>A client of the app's kind on this service, with its key (or <paramref name="key"/>).</summary>
    public GitServiceClient Client(string? key = null) => new(new Factory(), new Monitor(new RepositoryOptions
    {
        ServiceUrl = ServiceUrl, ServiceKey = key ?? Key, CloneTimeoutSeconds = Options.CloneTimeoutSeconds, FetchTimeoutSeconds = Options.FetchTimeoutSeconds,
    }));

    /// <summary>The copy of a repository in the service's volume.</summary>
    public string CopyPath(Guid id) => Path.Combine(Options.DataPath, "repos", $"{id:D}.git");

    public string SecretsPath(Guid id) => Path.Combine(Options.DataPath, "secrets", id.ToString("D"));

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class Factory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class Monitor(RepositoryOptions value) : IOptionsMonitor<RepositoryOptions>
    {
        public RepositoryOptions CurrentValue => value;

        public RepositoryOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<RepositoryOptions, string?> listener) => null;
    }
}

/// <summary>
/// A remote of <see cref="GitServiceFixture"/>: a local repository on <c>main</c>, with the URLs the app accepts for it and its own
/// <c>file://</c> one, and the changes a host's repository goes through (commits, branches, force pushes).
/// </summary>
public sealed class GitFixtureRemote(string name, LocalRemote local)
{
    /// <summary>The unique name, the last part of every URL.</summary>
    public string Name { get; } = name;

    public LocalRemote Local { get; } = local;

    public string Path => Local.Path;

    /// <summary><c>file://</c>: only the git service's own tests allow it; the app refuses it.</summary>
    public string Url => Local.Url;

    public string HttpsUrl => $"https://{FakeGitFixtures.Host}/{Name}.git";

    public string SshUrl => $"ssh://git@{FakeGitFixtures.Host}/{Name}.git";

    /// <summary>The scp-like form of <see cref="SshUrl"/>.</summary>
    public string ScpUrl => $"git@{FakeGitFixtures.Host}:{Name}.git";

    public string SelfSignedUrl => $"https://{FakeGitFixtures.SelfSignedHost}/{Name}.git";

    /// <summary>The checked-out branch's newest commit.</summary>
    public string Head => Local.Head;

    /// <summary>One commit (see <see cref="LocalRemote.Commit"/>); answers its SHA.</summary>
    public string Commit(string message, IReadOnlyDictionary<string, string>? files = null, IEnumerable<string>? delete = null,
        IReadOnlyDictionary<string, string>? rename = null, IReadOnlyDictionary<string, byte[]>? binary = null,
        IReadOnlyDictionary<string, string>? links = null) =>
        Local.Commit(message, files, delete, rename, binary, links);

    /// <summary>A new branch at the current commit, checked out.</summary>
    public void Branch(string name) => Local.Branch(name);

    public void Checkout(string name) => Local.Checkout(name);

    /// <summary>A force push back: the checked-out branch set to <paramref name="commit"/>.</summary>
    public void ResetHard(string commit) => Local.ResetHard(commit);

    /// <summary>A force push to a new history: the checked-out branch becomes one commit of just <paramref name="files"/>. Answers it.</summary>
    public string NewHistory(string message, IReadOnlyDictionary<string, string> files)
    {
        var branch = Local.Git("rev-parse", "--abbrev-ref", "HEAD").Trim();
        Local.Git("checkout", "--quiet", "--orphan", "pnmt-new-history");
        Local.Git("rm", "--quiet", "-r", "--cached", "--ignore-unmatch", ".");
        foreach (var entry in Directory.EnumerateFileSystemEntries(Path).Where(e => System.IO.Path.GetFileName(e) != ".git"))
        {
            if (Directory.Exists(entry) && !File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
            {
                Directory.Delete(entry, recursive: true);
            }
            else
            {
                File.Delete(entry);
            }
        }
        var commit = Local.Commit(message, files);
        Local.Git("branch", "--quiet", "-M", branch);
        return commit;
    }
}
