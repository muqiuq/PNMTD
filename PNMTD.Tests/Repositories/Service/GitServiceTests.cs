using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using PNMTD.Models.Db;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories.Service;

/// <summary>
/// The git service in this process, through the app's own <see cref="GitServiceClient"/> (docs/git-repositories-plan.md §4.4, §5, §15,
/// §17): its key, its inputs, the credentials it keeps and never answers, the copies it fetches from local remotes, the size watch,
/// and what it reads from them.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class GitServiceTests
{
    private static GitServiceFixture git = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _) => git = await GitServiceFixture.StartAsync();

    [ClassCleanup]
    public static async Task Stop() => await git.DisposeAsync();

    private static async Task<HttpResponseMessage> RawAsync(HttpMethod method, string path, string? key, object? body = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(git.ServiceUrl) };
        using var request = new HttpRequestMessage(method, path);
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: GitServiceClient.Json);
        }
        return await client.SendAsync(request);
    }

    private static async Task<GitProblem> ProblemAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<GitProblem>(GitServiceClient.Json))!;

    // --- the key ------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task HealthNeedsNoKeyAndNamesTheVersions()
    {
        using var response = await RawAsync(HttpMethod.Get, "/healthz", null);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var health = (await response.Content.ReadFromJsonAsync<GitHealth>(GitServiceClient.Json))!;
        StringAssert.StartsWith(health.Git, "git version");
        StringAssert.Contains(health.Ssh, "OpenSSH");
    }

    [TestMethod]
    [DataRow("GET", "/v1/storage")]
    [DataRow("POST", "/v1/repos/0c8a0b8a-1111-2222-3333-444444444444")]
    [DataRow("GET", "/v1/repos/0c8a0b8a-1111-2222-3333-444444444444/credentials")]
    [DataRow("POST", "/v1/repos/0c8a0b8a-1111-2222-3333-444444444444/fetch")]
    [DataRow("DELETE", "/v1/repos/0c8a0b8a-1111-2222-3333-444444444444")]
    [DataRow("GET", "/v1/nothing")]
    public async Task EveryOtherCallRefusesAMissingOrWrongKey(string method, string path)
    {
        foreach (var key in new[] { null, "", "wrong", git.Key + "x", git.Key[..^1] })
        {
            using var response = await RawAsync(new HttpMethod(method), path, key);
            Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode, $"{method} {path} with {key ?? "no key"}");
            Assert.AreEqual("unauthorized", (await ProblemAsync(response)).Code);
        }
    }

    [TestMethod]
    public async Task TheAppsClientSaysWhenTheKeysDiffer()
    {
        var refused = await Assert.ThrowsExactlyAsync<GitServiceUnavailableException>(() => git.Client("wrong").StorageAsync(CancellationToken.None));
        StringAssert.Contains(refused.Message, "PNMTD_GIT_KEY");
    }

    [TestMethod]
    public void TheServiceDoesntStartWithoutItsKey() =>
        Assert.ThrowsExactly<InvalidOperationException>(() => GitService.Build(new RepositoryOptions { ServiceKey = " " }, urls: "http://127.0.0.1:0"));

    // --- inputs -------------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task IdsCommitsAndPathsAreChecked()
    {
        foreach (var path in new[] { "/v1/repos/..%2F..%2Fetc/credentials", "/v1/repos/not-a-guid/credentials", "/v1/repos/00000000-0000-0000-0000-000000000000/credentials" })
        {
            using var response = await RawAsync(HttpMethod.Get, path, git.Key);
            Assert.IsTrue(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"{path}: {response.StatusCode}");
        }
        var (id, _, head) = await ClonedAsync();
        foreach (var (commit, path) in new[] { ("HEAD", ""), ("HEAD~1", ""), ("--all", ""), (head, "../x"), (head, "-x"), (head, "/etc") })
        {
            using var response = await RawAsync(HttpMethod.Get, $"/v1/repos/{id}/tree?commit={Uri.EscapeDataString(commit)}&path={Uri.EscapeDataString(path)}", git.Key);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, $"{commit} {path}");
            Assert.AreEqual(GitFailures.Invalid, (await ProblemAsync(response)).Code);
        }
        foreach (var branch in new[] { "-x", "HEAD~1", "a..b", "@{u}" })
        {
            var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().FetchAsync(id, new GitFetchRequest(branch), CancellationToken.None));
            Assert.AreEqual(GitFailures.Invalid, refused.Code, branch);
        }
    }

    [TestMethod]
    [DataRow("http://example.com/x.git")]
    [DataRow("git://example.com/x.git")]
    [DataRow("ext::sh -c id")]
    [DataRow("https://user:secret@example.com/x.git")]
    public async Task RemotesOfOtherKindsAreRefused(string url)
    {
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
            git.Client().CreateAsync(Guid.NewGuid(), new GitRepoCreate(url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None));
        Assert.AreEqual(GitFailures.Invalid, refused.Code);
    }

    [TestMethod]
    public async Task FileRemotesOnlyWhereTheCodeAllowsThem()
    {
        await using var strict = await GitServiceFixture.StartAsync(allowFileRemotes: false);
        var remote = strict.CreateRemote("strict");
        remote.Commit("One", new Dictionary<string, string> { ["a.md"] = "# A\n" });
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
            strict.Client().CreateAsync(Guid.NewGuid(), new GitRepoCreate(remote.Url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None));
        Assert.AreEqual(GitFailures.Invalid, refused.Code);
    }

    [TestMethod]
    public async Task HostsOutsideTheAllowlistAreRefused()
    {
        await using var narrow = await GitServiceFixture.StartAsync(o => o.AllowedHosts = "github.com");
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() => narrow.Client().CreateAsync(Guid.NewGuid(),
            new GitRepoCreate("https://gitlab.com/a/b.git", RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None));
        Assert.AreEqual(GitFailures.HostNotAllowed, refused.Code);
        Assert.AreEqual(422, refused.Status);
        await narrow.Client().CreateAsync(Guid.NewGuid(), new GitRepoCreate("https://github.com/a/b.git", RepositoryAccess.HttpsPublic, null, null, false, null),
            CancellationToken.None);
    }

    [TestMethod]
    public async Task TheAccessFitsTheUrl()
    {
        foreach (var (url, access) in new[]
        {
            ("ssh://git@example.com/a.git", RepositoryAccess.HttpsPublic),
            ("https://example.com/a.git", RepositoryAccess.SshKey),
            ("https://example.com/a.git", RepositoryAccess.HttpsBasic),
        })
        {
            var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
                git.Client().CreateAsync(Guid.NewGuid(), new GitRepoCreate(url, access, null, null, false, null), CancellationToken.None));
            Assert.AreEqual(GitFailures.Invalid, refused.Code, $"{url} {access}");
        }
    }

    // --- credentials --------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AnSshRepositoryGetsAKeyPairOfItsOwnThatNeverLeaves()
    {
        var id = Guid.NewGuid();
        var created = await git.Client().CreateAsync(id,
            new GitRepoCreate("ssh://git@git.example.invalid/infra/docs.git", RepositoryAccess.SshKey, null, null, false, "pnmt:network docs"), CancellationToken.None);
        StringAssert.StartsWith(created.PublicKey, "ssh-ed25519 AAAA");
        StringAssert.EndsWith(created.PublicKey, "pnmt:network-docs");
        Assert.AreEqual(Fingerprint(Path.Combine(git.SecretsPath(id), "id_ed25519.pub")), created.KeyFingerprint);
        Assert.IsNotNull(created.KeyCreatedAt);
        Assert.IsNull(created.HostKeyFingerprint, "an unknown host has nothing pinned");
        var folder = File.GetUnixFileMode(git.SecretsPath(id));
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, folder);
        foreach (var file in Directory.GetFiles(git.SecretsPath(id)))
        {
            Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file), Path.GetFileName(file));
        }
        StringAssert.Contains(await File.ReadAllTextAsync(Path.Combine(git.SecretsPath(id), "id_ed25519")), "PRIVATE KEY");

        var replaced = await git.Client().ReplaceCredentialsAsync(id, new GitCredentialsReplace(null, null, "pnmt:docs"), CancellationToken.None);
        Assert.AreNotEqual(created.KeyFingerprint, replaced.KeyFingerprint);
        Assert.AreEqual(Fingerprint(Path.Combine(git.SecretsPath(id), "id_ed25519.pub")), replaced.KeyFingerprint);
        Assert.AreEqual(2, Directory.GetFiles(git.SecretsPath(id), "id_ed25519*").Length, "the old pair is gone, nothing left beside the new one");

        foreach (var path in new[] { $"/v1/repos/{id}/credentials", "/v1/storage" })
        {
            using var response = await RawAsync(HttpMethod.Get, path, git.Key);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PRIVATE KEY", body);
        }
    }

    [TestMethod]
    public async Task AKnownHostIsPinnedToItsPublishedKeysWhenAdded()
    {
        var github = await git.Client().CreateAsync(Guid.NewGuid(),
            new GitRepoCreate("git@github.com:acme/docs.git", RepositoryAccess.SshKey, null, null, false, null), CancellationToken.None);
        Assert.AreEqual("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU", github.HostKeyFingerprint);
        var port443 = await git.Client().CreateAsync(Guid.NewGuid(),
            new GitRepoCreate("ssh://git@ssh.github.com:443/acme/docs.git", RepositoryAccess.SshKey, null, null, false, null), CancellationToken.None);
        Assert.AreEqual("SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU", port443.HostKeyFingerprint);
        var gitlab = await git.Client().CreateAsync(Guid.NewGuid(),
            new GitRepoCreate("git@gitlab.com:acme/docs.git", RepositoryAccess.SshKey, null, null, false, null), CancellationToken.None);
        Assert.AreEqual("SHA256:eUXGGm1YGsMAS7vkcx6JOJdOGHPem5gQp4taiCfCLB8", gitlab.HostKeyFingerprint);
    }

    [TestMethod]
    public async Task ABasicAuthPasswordIsKeptAndNeverAnswered()
    {
        var id = Guid.NewGuid();
        const string password = "ghp_neverAnswered0123456789abcdef";
        var created = await git.Client().CreateAsync(id,
            new GitRepoCreate("https://git.example.invalid/a/b.git", RepositoryAccess.HttpsBasic, "pnmt", password, false, null), CancellationToken.None);
        Assert.AreEqual("pnmt", created.Username);
        Assert.IsTrue(created.PasswordSet);
        Assert.IsNull(created.PublicKey);
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(git.SecretsPath(id), "basic")));
        using var response = await RawAsync(HttpMethod.Get, $"/v1/repos/{id}/credentials", git.Key);
        Assert.DoesNotContain(password, await response.Content.ReadAsStringAsync());
        var replaced = await git.Client().ReplaceCredentialsAsync(id, new GitCredentialsReplace("other", "new-token", null), CancellationToken.None);
        Assert.AreEqual("other", replaced.Username);
        var missing = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
            git.Client().ReplaceCredentialsAsync(id, new GitCredentialsReplace("other", "", null), CancellationToken.None));
        Assert.AreEqual(GitFailures.Invalid, missing.Code);
        var tls = await git.Client().SettingsAsync(id, new GitSettings(true), CancellationToken.None);
        Assert.IsTrue(tls.SkipTlsVerify);
    }

    [TestMethod]
    public async Task APublicRepositoryHasNoCredentialsToReplace()
    {
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate("https://git.example.invalid/a/b.git", RepositoryAccess.HttpsPublic, null, null, false, null),
            CancellationToken.None);
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
            git.Client().ReplaceCredentialsAsync(id, new GitCredentialsReplace("x", "y", null), CancellationToken.None));
        Assert.AreEqual(409, refused.Status);
        var twice = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().CreateAsync(id,
            new GitRepoCreate("https://git.example.invalid/a/b.git", RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None));
        Assert.AreEqual(GitFailures.Exists, twice.Code);
        var unknown = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().CredentialsAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.AreEqual(GitFailures.UnknownRepository, unknown.Code);
    }

    [TestMethod]
    public async Task OnlyTheOfferedHostKeyIsTrusted()
    {
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate("ssh://git@git.example.invalid/a.git", RepositoryAccess.SshKey, null, null, false, null),
            CancellationToken.None);
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().TrustHostKeyAsync(id,
            new GitHostKeyTrust("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl"), CancellationToken.None));
        Assert.AreEqual(GitFailures.HostKeyNotOffered, refused.Code);
        var invalid = await Assert.ThrowsExactlyAsync<GitServiceException>(() =>
            git.Client().TrustHostKeyAsync(id, new GitHostKeyTrust("not a key"), CancellationToken.None));
        Assert.AreEqual(GitFailures.Invalid, invalid.Code);
    }

    // --- fetching -----------------------------------------------------------------------------------------------------------------------

    private static async Task<(Guid Id, GitFixtureRemote Remote, string Head)> ClonedAsync(bool sha256 = false)
    {
        var remote = git.CreateRemote("docs", sha256);
        remote.Commit("First", new Dictionary<string, string>
        {
            ["README.md"] = "# Docs\n",
            ["docs/vpn.md"] = "# VPN\n\nOne.\n",
            ["docs/firewall.md"] = "# Firewall\n",
        }, binary: new Dictionary<string, byte[]> { ["docs/net.png"] = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3] },
            links: new Dictionary<string, string> { ["docs/latest.md"] = "vpn.md" });
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate(remote.Url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        var fetched = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(fetched.Ok, fetched.Message);
        return (id, remote, fetched.After!);
    }

    [TestMethod]
    public async Task CheckListsTheDefaultBranchAndTheBranches()
    {
        var remote = git.CreateRemote("branches");
        remote.Commit("One", new Dictionary<string, string> { ["a.md"] = "# A\n" });
        remote.Branch("docs");
        remote.Commit("Two", new Dictionary<string, string> { ["b.md"] = "# B\n" });
        remote.Checkout("main");
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate(remote.Url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        var check = await git.Client().CheckAsync(id, CancellationToken.None);
        Assert.IsTrue(check.Ok, check.Message);
        Assert.AreEqual("main", check.DefaultBranch);
        CollectionAssert.AreEqual(new[] { "main", "docs" }, check.Branches.Select(b => b.Name).ToArray());
        Assert.IsFalse(git.CopyPath(id) is var copy && Directory.Exists(copy), "a check clones nothing");
    }

    [TestMethod]
    public async Task AFetchClonesThenFetchesOnlyWhatMoved()
    {
        var (id, remote, head) = await ClonedAsync();
        Assert.AreEqual(remote.Head, head);
        Assert.IsTrue(Directory.Exists(git.CopyPath(id)));
        Assert.IsFalse(Directory.Exists(Path.Combine(git.CopyPath(id), "hooks")) && Directory.EnumerateFileSystemEntries(Path.Combine(git.CopyPath(id), "hooks")).Any(),
            "a copy has no hooks");
        var again = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(again.Ok);
        Assert.IsFalse(again.Changed);
        Assert.AreEqual(head, again.After);

        var second = remote.Commit("Second", new Dictionary<string, string> { ["docs/vpn.md"] = "# VPN\n\nTwo.\n" }, delete: ["docs/firewall.md"]);
        var moved = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(moved.Ok, moved.Message);
        Assert.IsTrue(moved.Changed);
        Assert.AreEqual(head, moved.Before);
        Assert.AreEqual(second, moved.After);
        Assert.IsGreaterThan(0L, moved.SizeBytes);
        var refs = Run(git.CopyPath(id), "for-each-ref", "--format=%(refname)");
        Assert.AreEqual("refs/heads/main", refs.Trim(), "only the branch, no incoming ref, no tags");
    }

    [TestMethod]
    public async Task TheReadsOfACopy()
    {
        var (id, remote, head) = await ClonedAsync();
        var client = git.Client();
        var root = await client.TreeAsync(id, head, "", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "docs", "README.md" }, root.Entries.Select(e => e.Name).ToArray(), "folders first");
        var docs = await client.TreeAsync(id, head, "docs", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "firewall.md", "latest.md", "net.png", "vpn.md" }, docs.Entries.Select(e => e.Name).ToArray());
        Assert.AreEqual(GitEntryKind.Symlink, docs.Entries.Single(e => e.Name == "latest.md").Kind);
        Assert.AreEqual("docs/vpn.md", docs.Entries.Single(e => e.Name == "vpn.md").Path);
        var notFolder = await Assert.ThrowsExactlyAsync<GitServiceException>(() => client.TreeAsync(id, head, "docs/vpn.md", CancellationToken.None));
        Assert.AreEqual(GitFailures.NotFound, notFolder.Code);

        var stat = await client.StatAsync(id, new GitStatRequest(head, ["docs/vpn.md", "docs", "gone.md", "docs/latest.md", "README.md"]), CancellationToken.None);
        Assert.AreEqual(GitEntryKind.File, stat.Items[0].Kind);
        Assert.IsNotNull(stat.Items[0].Blob);
        Assert.IsNull(stat.Items[1].Blob, "a folder is no file");
        Assert.AreEqual(GitEntryKind.Folder, stat.Items[1].Kind);
        Assert.IsNull(stat.Items[2].Blob);
        Assert.IsNull(stat.Items[2].Kind);
        Assert.AreEqual(GitEntryKind.Symlink, stat.Items[3].Kind);
        Assert.IsNotNull(stat.Items[4].Blob);

        Assert.AreEqual("# VPN\n\nOne.\n", Encoding.UTF8.GetString(await client.BlobAsync(id, head, "docs/vpn.md", 1000, CancellationToken.None)));
        Assert.AreEqual("vpn.md", Encoding.UTF8.GetString(await client.BlobAsync(id, head, "docs/latest.md", 1000, CancellationToken.None)));
        Assert.AreEqual(11, (await client.BlobAsync(id, head, "docs/net.png", 1000, CancellationToken.None)).Length);
        var large = await Assert.ThrowsExactlyAsync<GitServiceException>(() => client.BlobAsync(id, head, "docs/vpn.md", 5, CancellationToken.None));
        Assert.AreEqual(GitFailures.BlobTooLarge, large.Code);
        var folder = await Assert.ThrowsExactlyAsync<GitServiceException>(() => client.BlobAsync(id, head, "docs", 1000, CancellationToken.None));
        Assert.AreEqual(GitFailures.NotFound, folder.Code);
        using (var stream = await client.OpenBlobAsync(id, head, "docs/vpn.md", 1000, CancellationToken.None))
        {
            Assert.AreEqual(12, stream.Content.Headers.ContentLength);
        }

        var second = remote.Commit("Second change", new Dictionary<string, string> { ["docs/vpn.md"] = "# VPN\n\nTwo.\n" });
        await client.FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        var log = await client.LogAsync(id, second, "docs/vpn.md", 10, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "Second change", "First" }, log.Select(c => c.Subject).ToArray());
        Assert.AreEqual("Fixture Author", log[0].AuthorName);
        Assert.AreEqual(second, log[0].Sha);
        Assert.AreEqual(1, (await client.LogAsync(id, second, "README.md", 10, CancellationToken.None)).Count);
        // The old commit stays readable after the branch moved.
        Assert.AreEqual("# VPN\n\nOne.\n", Encoding.UTF8.GetString(await client.BlobAsync(id, head, "docs/vpn.md", 1000, CancellationToken.None)));
        var unknown = await Assert.ThrowsExactlyAsync<GitServiceException>(() => client.TreeAsync(id, new string('a', 40), "", CancellationToken.None));
        Assert.AreEqual(GitFailures.NotFound, unknown.Code);
    }

    [TestMethod]
    public async Task ReadsBeforeTheFirstFetchSayNotCloned()
    {
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate("https://git.example.invalid/x.git", RepositoryAccess.HttpsPublic, null, null, false, null),
            CancellationToken.None);
        var refused = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().TreeAsync(id, new string('a', 40), "", CancellationToken.None));
        Assert.AreEqual(GitFailures.NotCloned, refused.Code);
    }

    [TestMethod]
    public async Task ABranchChangeForcePushAndAGoneBranch()
    {
        var (id, remote, first) = await ClonedAsync();
        remote.Branch("release");
        var release = remote.Commit("On release", new Dictionary<string, string> { ["release.md"] = "# Release\n" });
        remote.Checkout("main");
        var switched = await git.Client().FetchAsync(id, new GitFetchRequest("release"), CancellationToken.None);
        Assert.IsTrue(switched.Ok, switched.Message);
        Assert.AreEqual(release, switched.After);
        Assert.AreEqual("refs/heads/release", Run(git.CopyPath(id), "for-each-ref", "--format=%(refname)").Trim(), "only the new branch stays");

        var main2 = remote.Commit("Main moves", new Dictionary<string, string> { ["main.md"] = "x\n" });
        var back = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.AreEqual(main2, back.After);
        remote.ResetHard(first);
        var forced = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(forced.Ok, forced.Message);
        Assert.AreEqual(first, forced.After, "a force push is followed");

        var gone = await git.Client().FetchAsync(id, new GitFetchRequest("nowhere"), CancellationToken.None);
        Assert.IsFalse(gone.Ok);
        Assert.AreEqual(GitFailures.NoSuchBranch, gone.Failure);
        Assert.AreEqual(first, gone.After, "the copy is as it was");
    }

    [TestMethod]
    public async Task Sha256Repositories()
    {
        var (id, _, head) = await ClonedAsync(sha256: true);
        Assert.AreEqual(64, head.Length);
        var tree = await git.Client().TreeAsync(id, head, "docs", CancellationToken.None);
        Assert.AreEqual(64, tree.Entries[0].Blob.Length);
    }

    [TestMethod]
    public async Task AFailedFetchOfAMissingRemoteSaysSo()
    {
        var id = Guid.NewGuid();
        var url = new Uri(Path.Combine(git.Root, "remotes", "missing-" + Guid.NewGuid().ToString("N"))).AbsoluteUri;
        await git.Client().CreateAsync(id, new GitRepoCreate(url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        var check = await git.Client().CheckAsync(id, CancellationToken.None);
        Assert.IsFalse(check.Ok);
        Assert.AreEqual(GitFailures.NotFound, check.Failure, check.Message);
        var fetch = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsFalse(fetch.Ok);
        Assert.IsFalse(Directory.Exists(git.CopyPath(id)));
    }

    // --- the size watch -----------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task TheSizeWatchRefusesALargeCloneAndLeavesNothing()
    {
        await using var small = await GitServiceFixture.StartAsync(o => o.MaxRepositoryMb = 1);
        var remote = small.CreateRemote("large");
        remote.Commit("Large", binary: new Dictionary<string, byte[]> { ["blob.bin"] = RandomNumberGenerator.GetBytes(3 * 1024 * 1024) });
        var id = Guid.NewGuid();
        await small.Client().CreateAsync(id, new GitRepoCreate(remote.Url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        var fetched = await small.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsFalse(fetched.Ok);
        Assert.AreEqual(GitFailures.TooLarge, fetched.Failure);
        Assert.IsFalse(Directory.Exists(small.CopyPath(id)));
        Assert.IsEmpty(Directory.GetDirectories(Path.Combine(small.Options.DataPath, "repos")), "no partial clone");
    }

    [TestMethod]
    public async Task TheSizeWatchLeavesACopyAsItWas()
    {
        await using var small = await GitServiceFixture.StartAsync(o => o.MaxRepositoryMb = 1);
        var remote = small.CreateRemote("grows");
        var first = remote.Commit("Small", new Dictionary<string, string> { ["a.md"] = "# A\n" });
        var id = Guid.NewGuid();
        await small.Client().CreateAsync(id, new GitRepoCreate(remote.Url, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        Assert.IsTrue((await small.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None)).Ok);
        var before = GitCopies.DirectorySize(small.CopyPath(id));
        remote.Commit("Large", binary: new Dictionary<string, byte[]> { ["blob.bin"] = RandomNumberGenerator.GetBytes(3 * 1024 * 1024) });
        var fetched = await small.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.AreEqual(GitFailures.TooLarge, fetched.Failure);
        Assert.AreEqual(first, fetched.After);
        Assert.AreEqual(first, Run(small.CopyPath(id), "rev-parse", "refs/heads/main").Trim());
        Assert.IsLessThan(before + 256 * 1024, GitCopies.DirectorySize(small.CopyPath(id)), "what the fetch brought is gone");
        Assert.AreEqual("refs/heads/main", Run(small.CopyPath(id), "for-each-ref", "--format=%(refname)").Trim());
    }

    // --- storage and removal ------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task StorageNamesEachCopyAndRemovalTakesEverything()
    {
        var (id, _, _) = await ClonedAsync();
        var storage = await git.Client().StorageAsync(CancellationToken.None);
        Assert.IsGreaterThan(0L, storage.FreeBytes ?? 0);
        Assert.IsGreaterThanOrEqualTo(storage.FreeBytes ?? 0, storage.TotalBytes ?? 0);
        Assert.IsGreaterThan(0L, storage.Copies.Single(c => c.Id == id).SizeBytes);
        await git.Client().DeleteAsync(id, CancellationToken.None);
        Assert.IsFalse(Directory.Exists(git.CopyPath(id)));
        Assert.IsFalse(Directory.Exists(git.SecretsPath(id)));
        Assert.IsFalse((await git.Client().StorageAsync(CancellationToken.None)).Copies.Any(c => c.Id == id));
        await git.Client().DeleteAsync(id, CancellationToken.None);
    }

    // --- how git runs -------------------------------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GitIgnoresTheSystemsAndTheUsersConfiguration()
    {
        using var runner = new GitRunner(new RepositoryOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<GitRunner>.Instance);
        await File.WriteAllTextAsync(Path.Combine(runner.HomePath, ".gitconfig"), "[alias]\n\tpnmtfixture = !touch /tmp/pnmt-alias-ran\n[core]\n\thooksPath = /tmp/hooks\n");
        var alias = await runner.RunAsync(new GitCall("git", ["config", "--get", "alias.pnmtfixture"], TimeSpan.FromSeconds(10)), CancellationToken.None);
        Assert.AreEqual("", alias.Text.Trim(), "HOME's .gitconfig doesn't apply");
        var list = await runner.RunAsync(new GitCall("git", ["config", "--list", "--show-origin"], TimeSpan.FromSeconds(10)), CancellationToken.None);
        Assert.DoesNotContain("file:", list.Text, "no system or global file");
        var env = runner.Environment(null);
        Assert.AreEqual("1", env["GIT_CONFIG_NOSYSTEM"]);
        Assert.AreEqual("/dev/null", env["GIT_CONFIG_GLOBAL"]);
        Assert.AreEqual("0", env["GIT_TERMINAL_PROMPT"]);
        Assert.AreEqual("", env["GIT_ASKPASS"]);
        Assert.AreEqual("", env["SSH_ASKPASS"]);
        StringAssert.StartsWith(env["HOME"], runner.TempRoot);
        Assert.IsFalse(env.ContainsKey("GIT_CONFIG_COUNT"), "the basic auth header only where a repository has one");
        CollectionAssert.IsSubsetOf(new[] { "protocol.allow=never", "protocol.ssh.allow=always", "protocol.https.allow=always", "protocol.file.allow=never",
            "core.hooksPath=/dev/null", "http.followRedirects=false" }, GitRunner.BaseConfig(false).ToArray());
    }

    [TestMethod]
    public void TheSshCommandHasEveryOptionOfThePlan()
    {
        var command = GitCopies.SshCommand("/var/lib/pnmtd/git/secrets/0c8a0b8a-1111-2222-3333-444444444444/id_ed25519",
            "/var/lib/pnmtd/git/secrets/0c8a0b8a-1111-2222-3333-444444444444/known_hosts");
        StringAssert.StartsWith(command, "ssh -F /dev/null -i '/var/lib/pnmtd/git/secrets/0c8a0b8a-1111-2222-3333-444444444444/id_ed25519' ");
        foreach (var option in new[]
        {
            "IdentitiesOnly=yes", "IdentityAgent=none", "BatchMode=yes", "StrictHostKeyChecking=yes",
            "UserKnownHostsFile='/var/lib/pnmtd/git/secrets/0c8a0b8a-1111-2222-3333-444444444444/known_hosts'", "GlobalKnownHostsFile=/dev/null",
            "UpdateHostKeys=no", "PasswordAuthentication=no", "KbdInteractiveAuthentication=no", "ForwardAgent=no", "ForwardX11=no",
            "ClearAllForwardings=yes", "PermitLocalCommand=no", "ProxyCommand=none", "ConnectTimeout=15", "ServerAliveInterval=15", "ServerAliveCountMax=4",
        })
        {
            StringAssert.Contains(command, $"-o {option}");
        }
        Assert.AreEqual("'it'\\''s'", typeof(GitCopies).GetMethod("Quote", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, ["it's"]));
    }

    [TestMethod]
    [DataRow("git@github.com: Permission denied (publickey).\nfatal: Could not read from remote repository.", RepositoryAccess.SshKey, GitFailures.AuthRefused)]
    [DataRow("ERROR: Repository not found.\nfatal: Could not read from remote repository.", RepositoryAccess.SshKey, GitFailures.NotFound)]
    [DataRow("No ED25519 host key is known for git.example.com and you have requested strict checking.\nHost key verification failed.", RepositoryAccess.SshKey, GitFailures.HostKeyUnknown)]
    [DataRow("@@@@\n@    WARNING: REMOTE HOST IDENTIFICATION HAS CHANGED!     @\nHost key verification failed.", RepositoryAccess.SshKey, GitFailures.HostKeyChanged)]
    [DataRow("ssh: Could not resolve hostname git.example.invalid: nodename nor servname provided", RepositoryAccess.SshKey, GitFailures.Network)]
    [DataRow("ssh: connect to host 10.0.0.1 port 22: Connection refused", RepositoryAccess.SshKey, GitFailures.Network)]
    [DataRow("fatal: unable to access 'https://x/a.git/': SSL certificate problem: self-signed certificate", RepositoryAccess.HttpsPublic, GitFailures.CertificateInvalid)]
    [DataRow("fatal: unable to access 'https://x/a.git/': SSL certificate verification failed: certificate signer not trusted. (CAfile: /etc/ssl/certs/ca-certificates.crt CRLfile: none)", RepositoryAccess.HttpsPublic, GitFailures.CertificateInvalid)]
    [DataRow("fatal: unable to access 'https://x/a.git/': server certificate verification failed. CAfile: /etc/ssl/certs/ca-certificates.crt CRLfile: none", RepositoryAccess.HttpsPublic, GitFailures.CertificateInvalid)]
    [DataRow("fatal: unable to access 'https://x/a.git/': Could not resolve host: x", RepositoryAccess.HttpsPublic, GitFailures.Network)]
    [DataRow("fatal: could not read Username for 'https://github.com': terminal prompts disabled", RepositoryAccess.HttpsPublic, GitFailures.NotFound)]
    [DataRow("remote: Invalid username or token.\nfatal: Authentication failed for 'https://github.com/a/b.git/'", RepositoryAccess.HttpsBasic, GitFailures.AuthRefused)]
    [DataRow("fatal: unable to access 'https://x/a.git/': The requested URL returned error: 301", RepositoryAccess.HttpsPublic, GitFailures.Redirected)]
    [DataRow("fatal: repository 'https://x/a.git/' not found", RepositoryAccess.HttpsPublic, GitFailures.NotFound)]
    public void GitsComplaintsBecomeCodes(string error, RepositoryAccess access, string code) =>
        Assert.AreEqual(code, GitErrors.Classify(new GitRunResult(128, [], error, false, false, false), access, "The check").Code);

    [TestMethod]
    public void ATimeoutIsATimeout() =>
        Assert.AreEqual(GitFailures.Timeout, GitErrors.Classify(new GitRunResult(-1, [], "", true, false, false), RepositoryAccess.SshKey, "The fetch").Code);

    [TestMethod]
    public void TheBuiltInHostKeysAreThePublishedOnes()
    {
        // From GitHub's, GitLab's and Bitbucket's documentation (docs/git-repositories-plan.md §5.4): a change of either side fails here.
        var expected = new[]
        {
            "github.com ED25519 SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
            "github.com ECDSA SHA256:p2QAMXNIC1TJYWeIOttrVc98/R1BUFWu3/LiyKgUfQM",
            "github.com RSA SHA256:uNiVztksCsDhcc0u9e8BujQXVUpKZIDTMczCvj3tD2s",
            "[ssh.github.com]:443 ED25519 SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
            "[ssh.github.com]:443 ECDSA SHA256:p2QAMXNIC1TJYWeIOttrVc98/R1BUFWu3/LiyKgUfQM",
            "[ssh.github.com]:443 RSA SHA256:uNiVztksCsDhcc0u9e8BujQXVUpKZIDTMczCvj3tD2s",
            "gitlab.com ED25519 SHA256:eUXGGm1YGsMAS7vkcx6JOJdOGHPem5gQp4taiCfCLB8",
            "gitlab.com ECDSA SHA256:HbW3g8zUjNSksFbqTiUWPWg2Bq1x8xdGUrliXFzSnUw",
            "gitlab.com RSA SHA256:ROQFvPThGrW4RuWLoL9tq9I9zJ42fK4XywyRtbOz/EQ",
            "bitbucket.org ED25519 SHA256:ybgmFkzwOSotHTHLJgHO0QN8L0xErw6vd0VhFA9m3SM",
            "bitbucket.org ECDSA SHA256:FC73VB6C4OQLSCrjEayhMp9UMxS97caD/Yyi2bhW/J0",
            "bitbucket.org RSA SHA256:46OSHA1Rmj8E8ERTC6xkNcmGOw9oFxYr0WF6zWW8l1E",
        };
        var actual = BuiltInHostKeys.All.Select(l => $"{l.HostSpec} {l.Type switch
        {
            "ssh-ed25519" => "ED25519",
            "ssh-rsa" => "RSA",
            _ => "ECDSA",
        }} {l.Fingerprint}").ToList();
        CollectionAssert.AreEquivalent(expected, actual);
        // The fingerprints as ssh-keygen computes them.
        var file = Path.Combine(Path.GetTempPath(), $"kh-{Guid.NewGuid():N}");
        File.WriteAllText(file, KnownHostsFile.Write(BuiltInHostKeys.All));
        try
        {
            var keygen = RunProgram("ssh-keygen", "-lf", file);
            foreach (var line in BuiltInHostKeys.All)
            {
                StringAssert.Contains(keygen, line.Fingerprint);
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string Fingerprint(string publicKeyFile) => RunProgram("ssh-keygen", "-lf", publicKeyFile).Split(' ')[1];

    private static string Run(string copy, params string[] arguments) => RunProgram("git", ["-C", copy, .. arguments]);

    private static string RunProgram(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }
}
