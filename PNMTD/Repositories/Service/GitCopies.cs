using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using PNMTD.Models.Db;

namespace PNMTD.Repositories.Service;

/// <summary>
/// How a fixture remote is reached instead (<c>pnmtd dev fake-git</c>, docs/git-repositories-plan.md §14.4): a local folder, or the
/// failure a real host would answer (an untrusted host key, a refused password, a self-signed certificate).
/// </summary>
public sealed record FixtureResolution(string? FileUrl, string? Failure, string? Message, HostKeyLine? OfferedHostKey);

/// <summary>The fixture mode of <c>pnmtd dev fake-git</c>: null for a remote that isn't a fixture.</summary>
public interface IGitFixtures
{
    FixtureResolution? Resolve(Guid id, GitRemote remote, RepoSettings settings, GitSecrets secrets);
}

/// <summary>Code-only switches of the git service: never bound from configuration (§15.2).</summary>
public sealed class GitServiceExtras
{
    /// <summary>file:// remotes, for the tests only.</summary>
    public bool AllowFileRemotes { get; init; }

    public IGitFixtures? Fixtures { get; init; }
}

/// <summary>
/// The copies (docs/git-repositories-plan.md §4, §5.7): one bare repository per id in <c>repos/{id}.git</c>, of one branch, without tags.
/// <list type="bullet">
/// <item>A fetch asks <c>ls-remote</c> first and fetches only when the head moved. The first one fetches into a temporary folder that
///   becomes the copy when it is complete; later ones fetch into <c>refs/pnmt/incoming</c> and move the branch only after the size check,
///   so readers never see half a fetch and a refused one leaves the copy as it was.</item>
/// <item>The size watch stops git above Repositories__MaxRepositoryMb and removes what the fetch added.</item>
/// <item>Files are read from git's objects (<c>ls-tree</c>, <c>cat-file</c>), never from a checkout.</item>
/// </list>
/// </summary>
public sealed class GitCopies(RepositoryOptions options, GitRunner runner, GitSecrets secrets, GitServiceExtras extras, ILogger<GitCopies> logger)
{
    private const string Incoming = "refs/pnmt/incoming";
    private const int MaxBranches = 500;

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> locks = new();

    public string ReposRoot { get; } = Path.Combine(options.DataPath, "repos");

    public string CopyPath(Guid id) => Path.Combine(ReposRoot, $"{id:D}.git");

    public bool Cloned(Guid id) => Directory.Exists(CopyPath(id));

    private long MaxBytes => (long)options.MaxRepositoryMb * 1024 * 1024;

    private TimeSpan ReadTimeout => TimeSpan.FromSeconds(Math.Max(1, options.ReadTimeoutSeconds));

    private TimeSpan RemoteTimeout => TimeSpan.FromSeconds(Math.Max(1, options.FetchTimeoutSeconds));

    /// <summary>An <c>ls-remote</c>: at most a minute, inside the app's 90 seconds for a call.</summary>
    private TimeSpan ListTimeout => TimeSpan.FromSeconds(Math.Clamp(options.FetchTimeoutSeconds, 1, 60));

    /// <summary>One change at a time per repository: fetches, credentials, removal. Reads need none.</summary>
    public async Task<IDisposable> LockAsync(Guid id, CancellationToken ct)
    {
        var gate = locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    // --- the remote ---------------------------------------------------------------------------------------------------------------------

    /// <summary>What git needs to reach a repository's remote: its URL (or a fixture's folder), config and environment, or a failure.</summary>
    private sealed record Transport(string Url, List<string> Config, Dictionary<string, string> Environment, RepositoryAccess Access);

    private sealed record TransportFailure(string Code, string Message, GitHostKey? HostKey);

    private async Task<(Transport? Transport, TransportFailure? Failure)> TransportAsync(Guid id, CancellationToken ct)
    {
        var remote = ServiceInput.Remote(secrets.Url(id), allowFile: true);
        if (remote.Scheme == RemoteScheme.File && !extras.AllowFileRemotes)
        {
            throw GitServiceProblemException.Invalid("file:// remotes are for the tests only.");
        }
        ServiceInput.CheckAllowed(remote, options.AllowedHostSet());
        var settings = secrets.Settings(id);
        if (extras.Fixtures?.Resolve(id, remote, settings, secrets) is { } fixture)
        {
            if (fixture.Failure is { } code)
            {
                GitHostKey? offered = null;
                if (fixture.OfferedHostKey is { } line)
                {
                    secrets.WriteOffered(id, line);
                    offered = Offered(id, line);
                }
                return (null, new TransportFailure(code, fixture.Message ?? code, offered));
            }
            return (new Transport(fixture.FileUrl!, [.. GitRunner.BaseConfig(allowFile: true)], [], settings.Access), null);
        }
        var config = GitRunner.BaseConfig(allowFile: remote.Scheme == RemoteScheme.File).ToList();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        switch (remote.Scheme)
        {
            case RemoteScheme.Ssh:
                if (!secrets.HasPrivateKey(id))
                {
                    return (null, new TransportFailure(GitFailures.KeyMissing, "The key is gone from the git service: replace it, and add the new one on the host.", null));
                }
                if (secrets.Pinned(id).All(l => l.HostSpec != remote.HostSpec))
                {
                    var scanned = await ScanAsync(remote, ct);
                    if (scanned is null)
                    {
                        return (null, new TransportFailure(GitFailures.Network, $"{remote.Host} doesn't answer on port {remote.Port}.", null));
                    }
                    secrets.WriteOffered(id, scanned);
                    return (null, new TransportFailure(GitFailures.HostKeyUnknown,
                        $"{remote.Host} offers a host key that isn't trusted yet: compare its fingerprint with what the server's administrators publish.",
                        Offered(id, scanned)));
                }
                environment["GIT_SSH_COMMAND"] = SshCommand(secrets.KeyPath(id), secrets.KnownHostsPath(id));
                break;
            case RemoteScheme.Https:
                if (settings.SkipTlsVerify)
                {
                    config.AddRange(["-c", "http.sslVerify=false"]);
                }
                if (settings.Access == RepositoryAccess.HttpsBasic)
                {
                    if (secrets.Basic(id) is not { } basic)
                    {
                        return (null, new TransportFailure(GitFailures.PasswordMissing, "The password is gone from the git service: enter it again.", null));
                    }
                    // Through the environment only (§5.3): never on a command line, never in the copy's config.
                    var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{basic.Username}:{basic.Password}"));
                    environment["GIT_CONFIG_COUNT"] = "1";
                    environment["GIT_CONFIG_KEY_0"] = "http.extraHeader";
                    environment["GIT_CONFIG_VALUE_0"] = $"Authorization: Basic {token}";
                }
                break;
        }
        return (new Transport(remote.Url, config, environment, settings.Access), null);
    }

    /// <summary>
    /// GIT_SSH_COMMAND (§15.3), which git runs through sh: only the service's own paths, quoted, and fixed options. Nothing from a request
    /// reaches it.
    /// </summary>
    public static string SshCommand(string keyPath, string knownHostsPath) =>
        $"ssh -F /dev/null -i {Quote(keyPath)} -o IdentitiesOnly=yes -o IdentityAgent=none -o BatchMode=yes -o StrictHostKeyChecking=yes " +
        $"-o UserKnownHostsFile={Quote(knownHostsPath)} -o GlobalKnownHostsFile=/dev/null -o UpdateHostKeys=no -o PasswordAuthentication=no " +
        "-o KbdInteractiveAuthentication=no -o ForwardAgent=no -o ForwardX11=no -o ClearAllForwardings=yes -o PermitLocalCommand=no " +
        "-o ProxyCommand=none -o ConnectTimeout=15 -o ServerAliveInterval=15 -o ServerAliveCountMax=4";

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private GitHostKey Offered(Guid id, HostKeyLine offered)
    {
        var pinned = secrets.Pinned(id).Where(l => l.HostSpec == offered.HostSpec).OrderBy(l => SshKeyText.Preference(l.Type)).FirstOrDefault();
        return new GitHostKey(offered.HostSpec, offered.Key, offered.Fingerprint, pinned?.Fingerprint);
    }

    /// <summary>The host's preferred key by <c>ssh-keyscan</c> (ed25519 first), or null when it doesn't answer.</summary>
    private async Task<HostKeyLine?> ScanAsync(GitRemote remote, CancellationToken ct)
    {
        var result = await runner.RunAsync(new GitCall("ssh-keyscan",
            ["-T", "10", "-p", remote.Port.ToString(CultureInfo.InvariantCulture), "-t", "ed25519,ecdsa,rsa", "--", remote.Host],
            TimeSpan.FromSeconds(30)) { MaxOutput = 64 * 1024 }, ct);
        return KnownHostsFile.Parse(result.Text)
            .Select(l => new HostKeyLine(remote.HostSpec, l.Key))
            .OrderBy(l => SshKeyText.Preference(l.Type))
            .FirstOrDefault();
    }

    /// <summary>After git complained about the host key: what the host offers now, kept as offered.</summary>
    private async Task<GitHostKey?> OfferAsync(Guid id, CancellationToken ct)
    {
        var remote = ServiceInput.Remote(secrets.Url(id), allowFile: true);
        if (remote.Scheme != RemoteScheme.Ssh || await ScanAsync(remote, ct) is not { } scanned)
        {
            return null;
        }
        secrets.WriteOffered(id, scanned);
        return Offered(id, scanned);
    }

    /// <summary>Where a redirect goes (§5.3): asked without any credentials, with the repository's certificate setting.</summary>
    private async Task<string?> RedirectTargetAsync(Guid id, CancellationToken ct)
    {
        var remote = ServiceInput.Remote(secrets.Url(id), allowFile: true);
        if (remote.Scheme != RemoteScheme.Https)
        {
            return null;
        }
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (secrets.Settings(id).SkipTlsVerify)
        {
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        }
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var response = await client.GetAsync($"{remote.Url.TrimEnd('/')}/info/refs?service=git-upload-pack", ct);
            if (response.Headers.Location is not { } location)
            {
                return null;
            }
            var target = location.IsAbsoluteUri ? location : new Uri(new Uri(remote.Url), location);
            // The repository's address, not the protocol's path.
            var text = target.GetLeftPart(UriPartial.Path);
            var suffix = "/info/refs";
            return text.EndsWith(suffix, StringComparison.Ordinal) ? text[..^suffix.Length] : text;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private async Task<(string Code, string Message, GitHostKey? HostKey, string? RedirectedTo)> FailureAsync(Guid id, GitRunResult result,
        RepositoryAccess access, string what, CancellationToken ct)
    {
        var (code, message) = GitErrors.Classify(result, access, what);
        GitHostKey? hostKey = null;
        string? redirect = null;
        if (code is GitFailures.HostKeyUnknown or GitFailures.HostKeyChanged)
        {
            hostKey = await OfferAsync(id, ct);
            if (hostKey is { PinnedFingerprint: { } pinned } && pinned != hostKey.Fingerprint)
            {
                code = GitFailures.HostKeyChanged;
                message = $"The server's host key changed from {pinned} to {hostKey.Fingerprint}: trust the new one only if its administrators confirm it.";
            }
        }
        else if (code == GitFailures.Redirected)
        {
            redirect = await RedirectTargetAsync(id, ct);
            message = redirect is null ? "The server redirects to another address." : $"The server answers at {redirect}: add that address instead.";
        }
        return (code, message, hostKey, redirect);
    }

    // --- check and fetch ----------------------------------------------------------------------------------------------------------------

    private sealed record RemoteRefs(string? DefaultBranch, IReadOnlyList<GitBranch> Branches);

    private static RemoteRefs ParseRefs(string text)
    {
        string? head = null;
        var branches = new List<GitBranch>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length != 2)
            {
                continue;
            }
            if (parts[0].StartsWith("ref: refs/heads/", StringComparison.Ordinal) && parts[1] == "HEAD")
            {
                head = parts[0]["ref: refs/heads/".Length..];
            }
            else if (parts[1].StartsWith("refs/heads/", StringComparison.Ordinal) && ServiceInput.IsCommit(parts[0]))
            {
                branches.Add(new GitBranch(parts[1]["refs/heads/".Length..], parts[0]));
            }
        }
        return new RemoteRefs(head, branches);
    }

    /// <summary><c>POST /v1/repos/{id}/check</c>: <c>ls-remote --symref</c> with the repository's credentials (§5.1).</summary>
    public async Task<GitCheckResult> CheckAsync(Guid id, CancellationToken ct)
    {
        var (transport, failure) = await TransportAsync(id, ct);
        if (failure is not null)
        {
            return new GitCheckResult(false, failure.Code, failure.Message, null, [], failure.HostKey, null);
        }
        var result = await runner.RunAsync(new GitCall("git", [.. transport!.Config, "ls-remote", "--symref", "--", transport.Url, "HEAD", "refs/heads/*"],
            ListTimeout) { Environment = transport.Environment, MaxOutput = 8 * 1024 * 1024 }, ct);
        if (!result.Ok)
        {
            var (code, message, hostKey, redirect) = await FailureAsync(id, result, transport.Access, "The check", ct);
            return new GitCheckResult(false, code, message, null, [], hostKey, redirect);
        }
        secrets.ClearOffered(id);
        var refs = ParseRefs(result.Text);
        var branches = refs.Branches.OrderBy(b => b.Name != refs.DefaultBranch).ThenBy(b => b.Name, StringComparer.Ordinal).Take(MaxBranches).ToList();
        var defaultBranch = refs.DefaultBranch ?? branches.FirstOrDefault()?.Name;
        return new GitCheckResult(true, null, null, defaultBranch, branches, null, null);
    }

    /// <summary><c>POST /v1/repos/{id}/fetch</c> (§5.7): the branch's head by <c>ls-remote</c>, then a clone or a fetch if it moved.</summary>
    public async Task<GitFetchResult> FetchAsync(Guid id, string branch, CancellationToken ct)
    {
        using var held = await LockAsync(id, ct);
        var (transport, failure) = await TransportAsync(id, ct);
        var before = Cloned(id) ? await HeadAsync(CopyPath(id), "HEAD", ct) : null;
        if (failure is not null)
        {
            return new GitFetchResult(false, false, before, before, Size(id), failure.Code, failure.Message, failure.HostKey);
        }
        var listed = await runner.RunAsync(new GitCall("git", [.. transport!.Config, "ls-remote", "--", transport.Url, $"refs/heads/{branch}"],
            ListTimeout) { Environment = transport.Environment, MaxOutput = 1024 * 1024 }, ct);
        if (!listed.Ok)
        {
            var (code, message, hostKey, _) = await FailureAsync(id, listed, transport.Access, "The fetch", ct);
            return new GitFetchResult(false, false, before, before, Size(id), code, message, hostKey);
        }
        var target = ParseRefs(listed.Text).Branches.FirstOrDefault(b => b.Name == branch)?.Commit;
        if (target is null)
        {
            return new GitFetchResult(false, false, before, before, Size(id), GitFailures.NoSuchBranch, $"The remote has no branch {branch}.", null);
        }
        secrets.ClearOffered(id);
        if (Cloned(id) && await HeadAsync(CopyPath(id), $"refs/heads/{branch}", ct) == target && before == target)
        {
            return new GitFetchResult(true, false, before, target, Size(id), null, null, null);
        }
        var (ok, code2, message2) = Cloned(id)
            ? await FetchIntoCopyAsync(id, transport, branch, ct)
            : await CloneAsync(id, transport, branch, target.Length == 64, ct);
        var after = Cloned(id) ? await HeadAsync(CopyPath(id), "HEAD", ct) : null;
        if (!ok)
        {
            return new GitFetchResult(false, false, before, before, Size(id), code2, message2, null);
        }
        return new GitFetchResult(true, after != before, before, after, Size(id), null, null, null);
    }

    private GitRunResult TooLarge() => new(1, [], "", false, false, true);

    private async Task<(bool Ok, string? Code, string? Message)> CloneAsync(Guid id, Transport transport, string branch, bool sha256, CancellationToken ct)
    {
        Directory.CreateDirectory(ReposRoot);
        var temp = Path.Combine(ReposRoot, $".incoming-{id:D}-{Guid.NewGuid():N}");
        try
        {
            var init = await runner.RunAsync(new GitCall("git",
                ["init", "--bare", "--quiet", $"--template={runner.TemplatePath}", .. sha256 ? new[] { "--object-format=sha256" } : [], "--", temp],
                ReadTimeout), ct);
            if (!init.Ok)
            {
                return (false, GitFailures.Failed, $"git init failed: {GitErrors.Shorten(init.Error)}");
            }
            var fetched = await runner.RunAsync(new GitCall("git",
                [.. transport.Config, "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-C", temp, "fetch", "--quiet", "--no-tags",
                    "--no-write-fetch-head", "--no-recurse-submodules", "--", transport.Url, $"+refs/heads/{branch}:refs/heads/{branch}"],
                TimeSpan.FromSeconds(Math.Max(1, options.CloneTimeoutSeconds)))
            {
                Environment = transport.Environment,
                Watch = () => DirectorySize(temp) <= MaxBytes,
            }, ct);
            if (fetched.Stopped || DirectorySize(temp) > MaxBytes)
            {
                return (false, GitFailures.TooLarge, $"The repository is larger than {options.MaxRepositoryMb} MB (Repositories__MaxRepositoryMb).");
            }
            if (!fetched.Ok)
            {
                var (code, message, _, _) = await FailureAsync(id, fetched, transport.Access, "The clone", ct);
                return (false, code, message);
            }
            await runner.RunAsync(new GitCall("git", ["-C", temp, "symbolic-ref", "HEAD", $"refs/heads/{branch}"], ReadTimeout), ct);
            Directory.Move(temp, CopyPath(id));
            return (true, null, null);
        }
        finally
        {
            DeleteQuietly(temp);
        }
    }

    private async Task<(bool Ok, string? Code, string? Message)> FetchIntoCopyAsync(Guid id, Transport transport, string branch, CancellationToken ct)
    {
        var copy = CopyPath(id);
        var packs = Packs(copy);
        var fetched = await runner.RunAsync(new GitCall("git",
            [.. transport.Config, "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "fetch.unpackLimit=1", "-C", copy, "fetch", "--quiet",
                "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", "--", transport.Url, $"+refs/heads/{branch}:{Incoming}"],
            RemoteTimeout)
        {
            Environment = transport.Environment,
            Watch = () => DirectorySize(copy) <= MaxBytes,
        }, ct);
        if (fetched.Stopped || (fetched.Ok && DirectorySize(copy) > MaxBytes))
        {
            await RollBackAsync(copy, packs, ct);
            return (false, GitFailures.TooLarge, $"The repository is larger than {options.MaxRepositoryMb} MB (Repositories__MaxRepositoryMb).");
        }
        if (!fetched.Ok)
        {
            await RollBackAsync(copy, packs, ct);
            var (code, message, _, _) = await FailureAsync(id, fetched, transport.Access, "The fetch", ct);
            return (false, code, message);
        }
        var incoming = await HeadAsync(copy, Incoming, ct);
        if (incoming is null)
        {
            return (false, GitFailures.Failed, "The fetch brought no commit.");
        }
        // Now the branch moves, at once; then only it stays.
        await Git(copy, ct, "update-ref", $"refs/heads/{branch}", incoming);
        await Git(copy, ct, "symbolic-ref", "HEAD", $"refs/heads/{branch}");
        await Git(copy, ct, "update-ref", "-d", Incoming);
        var others = await runner.RunAsync(new GitCall("git", ["-C", copy, "for-each-ref", "--format=%(refname)", "refs/"], ReadTimeout), ct);
        foreach (var name in others.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(r => r != $"refs/heads/{branch}"))
        {
            await Git(copy, ct, "update-ref", "-d", name);
        }
        // git's own housekeeping, now that nothing waits for a rollback.
        await runner.RunAsync(new GitCall("git", ["-c", "core.hooksPath=/dev/null", "-C", copy, "gc", "--auto", "--quiet"], RemoteTimeout), ct);
        return (true, null, null);
    }

    /// <summary>A refused fetch leaves the copy as it was: the incoming ref, the packs it brought, and loose objects it left go.</summary>
    private async Task RollBackAsync(string copy, IReadOnlySet<string> packsBefore, CancellationToken ct)
    {
        await runner.RunAsync(new GitCall("git", ["-C", copy, "update-ref", "-d", Incoming], ReadTimeout), CancellationToken.None);
        var packDir = Path.Combine(copy, "objects", "pack");
        if (Directory.Exists(packDir))
        {
            foreach (var file in Directory.EnumerateFiles(packDir))
            {
                var name = Path.GetFileName(file);
                var stem = Path.GetFileNameWithoutExtension(name);
                if (name.StartsWith("tmp_", StringComparison.Ordinal) || name.StartsWith(".tmp", StringComparison.Ordinal)
                    || (stem.StartsWith("pack-", StringComparison.Ordinal) && !packsBefore.Contains(stem)))
                {
                    DeleteFileQuietly(file);
                }
            }
        }
        foreach (var quarantine in Directory.Exists(Path.Combine(copy, "objects"))
            ? Directory.EnumerateDirectories(Path.Combine(copy, "objects"), "incoming-*") : [])
        {
            DeleteQuietly(quarantine);
        }
        await runner.RunAsync(new GitCall("git", ["-C", copy, "prune", "--expire=now"], RemoteTimeout), CancellationToken.None);
        logger.LogInformation("A fetch into {Copy} was rolled back", Path.GetFileName(copy));
    }

    private static IReadOnlySet<string> Packs(string copy)
    {
        var dir = Path.Combine(copy, "objects", "pack");
        return Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "pack-*.pack").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
    }

    private async Task Git(string copy, CancellationToken ct, params string[] arguments)
    {
        var result = await runner.RunAsync(new GitCall("git", ["-C", copy, .. arguments], ReadTimeout), ct);
        if (!result.Ok)
        {
            throw new InvalidOperationException($"git {arguments[0]} failed: {GitErrors.Shorten(result.Error)}");
        }
    }

    /// <summary>A ref's commit in a copy, or null.</summary>
    private async Task<string?> HeadAsync(string copy, string reference, CancellationToken ct)
    {
        var result = await runner.RunAsync(new GitCall("git", ["-C", copy, "rev-parse", "--quiet", "--verify", "--end-of-options", $"{reference}^{{commit}}"],
            ReadTimeout), ct);
        var text = result.Text.Trim();
        return result.Ok && ServiceInput.IsCommit(text) ? text : null;
    }

    // --- reads --------------------------------------------------------------------------------------------------------------------------

    private string Copy(Guid id)
    {
        if (!secrets.Exists(id))
        {
            throw new GitServiceProblemException(StatusCodes.Status404NotFound, GitFailures.UnknownRepository, "The git service doesn't know this repository.");
        }
        return Cloned(id) ? CopyPath(id)
            : throw new GitServiceProblemException(StatusCodes.Status409Conflict, GitFailures.NotCloned, "The repository hasn't been fetched yet.");
    }

    private async Task<string> CommitInAsync(string copy, string commit, CancellationToken ct)
    {
        var result = await runner.RunAsync(new GitCall("git", ["-C", copy, "cat-file", "-e", "--end-of-options", $"{commit}^{{commit}}"], ReadTimeout), ct);
        return result.Ok ? commit : throw GitServiceProblemException.NotFound("No such commit in the copy.");
    }

    private sealed record TreeLine(string Mode, string Type, string Object, long? Size, string Path);

    private async Task<IReadOnlyList<TreeLine>> LsTreeAsync(string copy, string commit, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var result = await runner.RunAsync(new GitCall("git", ["-C", copy, "ls-tree", "-z", "-l", "--full-tree", commit, "--", .. paths],
            ReadTimeout) { MaxOutput = 32 * 1024 * 1024 }, ct);
        if (!result.Ok)
        {
            throw new InvalidOperationException($"git ls-tree failed: {GitErrors.Shorten(result.Error)}");
        }
        var lines = new List<TreeLine>();
        foreach (var record in result.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = record.IndexOf('\t');
            if (tab < 0)
            {
                continue;
            }
            var meta = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (meta.Length < 4)
            {
                continue;
            }
            lines.Add(new TreeLine(meta[0], meta[1], meta[2], long.TryParse(meta[3], CultureInfo.InvariantCulture, out var size) ? size : null, record[(tab + 1)..]));
        }
        return lines;
    }

    private static string Parent(string path) => path.LastIndexOf('/') is var i && i > 0 ? path[..i] : "";

    private static GitEntryKind Kind(TreeLine line) => line.Mode switch
    {
        "040000" => GitEntryKind.Folder,
        "120000" => GitEntryKind.Symlink,
        "160000" => GitEntryKind.Submodule,
        _ => GitEntryKind.File,
    };

    /// <summary><c>GET /v1/repos/{id}/tree</c>: a folder's entries at a commit, folders first.</summary>
    public async Task<GitTree> TreeAsync(Guid id, string commit, string path, CancellationToken ct)
    {
        var copy = Copy(id);
        await CommitInAsync(copy, commit, ct);
        if (path.Length > 0)
        {
            var self = (await LsTreeAsync(copy, commit, [path], ct)).FirstOrDefault(l => l.Path == path);
            if (self is null || self.Type != "tree")
            {
                throw GitServiceProblemException.NotFound($"{path} isn't a folder at this commit.");
            }
        }
        var lines = await LsTreeAsync(copy, commit, path.Length == 0 ? [] : [path + "/"], ct);
        var entries = lines
            .Select(l => new GitTreeEntry(l.Path.Contains('/') ? l.Path[(l.Path.LastIndexOf('/') + 1)..] : l.Path, l.Path, Kind(l), l.Mode,
                Kind(l) is GitEntryKind.File or GitEntryKind.Symlink ? l.Size : null, l.Object))
            .OrderBy(e => e.Kind != GitEntryKind.Folder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new GitTree(commit, path, entries);
    }

    /// <summary><c>POST /v1/repos/{id}/stat</c>: each path's blob at a commit, null where it isn't a file (§7.5).</summary>
    public async Task<GitStatResult> StatAsync(Guid id, string commit, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var copy = Copy(id);
        await CommitInAsync(copy, commit, ct);
        // One ls-tree per folder of its direct entries: ls-tree's patterns, given several, descend into one another.
        var found = new Dictionary<string, TreeLine>(StringComparer.Ordinal);
        foreach (var folder in paths.Select(Parent).Distinct(StringComparer.Ordinal))
        {
            foreach (var line in await LsTreeAsync(copy, commit, folder.Length == 0 ? [] : [folder + "/"], ct))
            {
                found[line.Path] = line;
            }
        }
        return new GitStatResult(paths.Distinct(StringComparer.Ordinal).Select(p => found.TryGetValue(p, out var l)
            ? new GitStatItem(p, Kind(l) is GitEntryKind.File or GitEntryKind.Symlink ? l.Object : null, l.Size, Kind(l))
            : new GitStatItem(p, null, null, null)).ToList());
    }

    /// <summary>A file's blob at a commit for <c>GET /v1/repos/{id}/blob</c>: its object and size; 404 unless it is a file or symlink.</summary>
    public async Task<(string Copy, string Blob, long Size)> BlobInfoAsync(Guid id, string commit, string path, CancellationToken ct)
    {
        var copy = Copy(id);
        await CommitInAsync(copy, commit, ct);
        var line = (await LsTreeAsync(copy, commit, [path], ct)).FirstOrDefault(l => l.Path == path);
        if (line is null || line.Type != "blob" || line.Size is not { } size)
        {
            throw GitServiceProblemException.NotFound($"{path} isn't a file at this commit.");
        }
        return (copy, line.Object, size);
    }

    /// <summary>Writes a blob to <paramref name="target"/> as <c>git cat-file blob</c> gives it.</summary>
    public async Task WriteBlobAsync(string copy, string blob, Stream target, CancellationToken ct)
    {
        var result = await runner.RunAsync(new GitCall("git", ["-C", copy, "cat-file", "blob", blob], TimeSpan.FromMinutes(10))
        {
            OutputSink = (output, token) => output.CopyToAsync(target, token),
        }, ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"git cat-file failed: {GitErrors.Shorten(result.Error)}");
        }
    }

    /// <summary><c>GET /v1/repos/{id}/log</c>: the newest commits from a commit, of a path if given.</summary>
    public async Task<IReadOnlyList<GitCommit>> LogAsync(Guid id, string commit, string? path, int limit, CancellationToken ct)
    {
        var copy = Copy(id);
        await CommitInAsync(copy, commit, ct);
        var result = await runner.RunAsync(new GitCall("git",
            ["-C", copy, "log", "--no-color", $"-n{Math.Clamp(limit, 1, 100)}", "--format=%H%x1f%s%x1f%an%x1f%aI%x1e", "--end-of-options", commit, "--",
                .. path is null ? Array.Empty<string>() : [path]],
            ReadTimeout) { MaxOutput = 4 * 1024 * 1024 }, ct);
        if (!result.Ok)
        {
            throw new InvalidOperationException($"git log failed: {GitErrors.Shorten(result.Error)}");
        }
        return result.Text.Split('\u001e', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Trim('\n').Split('\u001f'))
            .Where(f => f.Length == 4 && ServiceInput.IsCommit(f[0]))
            .Select(f => new GitCommit(f[0], f[1], f[2], DateTimeOffset.Parse(f[3], CultureInfo.InvariantCulture).UtcDateTime))
            .ToList();
    }

    // --- sizes and removal --------------------------------------------------------------------------------------------------------------

    public long Size(Guid id) => DirectorySize(CopyPath(id));

    /// <summary>The bytes of every file under a folder, symbolic links not followed; 0 when it doesn't exist.</summary>
    public static long DirectorySize(string path)
    {
        if (!Directory.Exists(path))
        {
            return 0;
        }
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            }))
            {
                try
                {
                    total += file.Length;
                }
                catch (FileNotFoundException)
                {
                    // git moved it meanwhile.
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
        }
        return total;
    }

    /// <summary><c>GET /v1/storage</c> (§5.8): the volume's free and total space and each copy's size.</summary>
    public GitStorage Storage()
    {
        long? free = null, total = null;
        try
        {
            Directory.CreateDirectory(options.DataPath);
            var drive = new DriveInfo(options.DataPath);
            free = drive.AvailableFreeSpace;
            total = drive.TotalSize;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The system doesn't say.
        }
        var copies = Directory.Exists(ReposRoot)
            ? Directory.EnumerateDirectories(ReposRoot, "*.git")
                .Select(d => (Name: Path.GetFileNameWithoutExtension(d), Path: d))
                .Where(d => Guid.TryParseExact(d.Name, "D", out _))
                .Select(d => new GitCopySize(Guid.Parse(d.Name), DirectorySize(d.Path)))
                .ToList()
            : [];
        return new GitStorage(free, total, copies);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        using var held = await LockAsync(id, ct);
        DeleteQuietly(CopyPath(id));
        if (Directory.Exists(ReposRoot))
        {
            foreach (var temp in Directory.EnumerateDirectories(ReposRoot, $".incoming-{id:D}-*"))
            {
                DeleteQuietly(temp);
            }
        }
        secrets.Delete(id);
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
