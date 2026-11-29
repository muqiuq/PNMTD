using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using System.Net.Http.Json;
using PNMTD.Models.Db;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories.Service;

/// <summary>
/// The fixture mode that <c>pnmtd dev fake-git</c> and <see cref="GitServiceFixture"/> share (docs/git-repositories-plan.md §17): remotes
/// on <c>fixtures.test</c> are local repositories, with a host key to trust, a password to get right and a self-signed certificate,
/// as the browser tests and the app's tests expect them.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class FakeGitTests
{
    private static GitServiceFixture git = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _) => git = await GitServiceFixture.StartAsync(allowFileRemotes: false);

    [ClassCleanup]
    public static async Task Stop() => await git.DisposeAsync();

    private static GitFixtureRemote Remote()
    {
        var remote = git.CreateRemote("fixture");
        remote.Commit("First", new Dictionary<string, string> { ["docs/vpn.md"] = "# VPN setup\n" });
        return remote;
    }

    [TestMethod]
    public async Task SshNeedsTheHostKeyTrustedFirst()
    {
        var remote = Remote();
        foreach (var url in new[] { remote.SshUrl, remote.ScpUrl })
        {
            var id = Guid.NewGuid();
            var created = await git.Client().CreateAsync(id, new GitRepoCreate(url, RepositoryAccess.SshKey, null, null, false, "pnmt:test"), CancellationToken.None);
            StringAssert.StartsWith(created.PublicKey, "ssh-ed25519 ");
            var check = await git.Client().CheckAsync(id, CancellationToken.None);
            Assert.AreEqual(GitFailures.HostKeyUnknown, check.Failure);
            Assert.AreEqual(FakeGitFixtures.HostKey, check.HostKey!.Key);
            Assert.AreEqual(SshKeyText.Fingerprint(FakeGitFixtures.HostKey), check.HostKey.Fingerprint);
            Assert.IsNull(check.HostKey.PinnedFingerprint);
            var fetch = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
            Assert.AreEqual(GitFailures.HostKeyUnknown, fetch.Failure);
            var trusted = await git.Client().TrustHostKeyAsync(id, new GitHostKeyTrust(check.HostKey.Key), CancellationToken.None);
            Assert.AreEqual(check.HostKey.Fingerprint, trusted.HostKeyFingerprint);
            var ok = await git.Client().CheckAsync(id, CancellationToken.None);
            Assert.IsTrue(ok.Ok, ok.Message);
            Assert.AreEqual("main", ok.DefaultBranch);
            var fetched = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
            Assert.IsTrue(fetched.Ok, fetched.Message);
            Assert.AreEqual(remote.Head, fetched.After);
        }
    }

    [TestMethod]
    public async Task HttpsPublicBasicAndSelfSigned()
    {
        var remote = Remote();
        var open = Guid.NewGuid();
        await git.Client().CreateAsync(open, new GitRepoCreate(remote.HttpsUrl, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        Assert.IsTrue((await git.Client().FetchAsync(open, new GitFetchRequest("main"), CancellationToken.None)).Ok);

        var basic = Guid.NewGuid();
        await git.Client().CreateAsync(basic, new GitRepoCreate(remote.HttpsUrl, RepositoryAccess.HttpsBasic, FakeGitFixtures.Username, "wrong", false, null),
            CancellationToken.None);
        Assert.AreEqual(GitFailures.AuthRefused, (await git.Client().CheckAsync(basic, CancellationToken.None)).Failure);
        await git.Client().ReplaceCredentialsAsync(basic, new GitCredentialsReplace(FakeGitFixtures.Username, FakeGitFixtures.Password, null), CancellationToken.None);
        Assert.IsTrue((await git.Client().CheckAsync(basic, CancellationToken.None)).Ok);

        var selfSigned = Guid.NewGuid();
        await git.Client().CreateAsync(selfSigned, new GitRepoCreate(remote.SelfSignedUrl, RepositoryAccess.HttpsPublic, null, null, false, null),
            CancellationToken.None);
        Assert.AreEqual(GitFailures.CertificateInvalid, (await git.Client().CheckAsync(selfSigned, CancellationToken.None)).Failure);
        await git.Client().SettingsAsync(selfSigned, new GitSettings(true), CancellationToken.None);
        Assert.IsTrue((await git.Client().FetchAsync(selfSigned, new GitFetchRequest("main"), CancellationToken.None)).Ok);

        var missing = Guid.NewGuid();
        await git.Client().CreateAsync(missing, new GitRepoCreate("https://fixtures.test/nothing-here.git", RepositoryAccess.HttpsPublic, null, null, false, null),
            CancellationToken.None);
        Assert.AreEqual(GitFailures.NotFound, (await git.Client().CheckAsync(missing, CancellationToken.None)).Failure);
    }

    [TestMethod]
    public async Task TheFixtureRemotesChangeAsAHostsWould()
    {
        var remote = Remote();
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate(remote.HttpsUrl, RepositoryAccess.HttpsPublic, null, null, false, null), CancellationToken.None);
        var first = (await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None)).After!;
        remote.Commit("Rename", rename: new Dictionary<string, string> { ["docs/vpn.md"] = "runbooks/vpn.md" });
        var renamed = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        var stat = await git.Client().StatAsync(id, new GitStatRequest(renamed.After!, ["docs/vpn.md", "runbooks/vpn.md"]), CancellationToken.None);
        Assert.IsNull(stat.Items[0].Blob);
        Assert.IsNotNull(stat.Items[1].Blob);
        var rewritten = remote.NewHistory("Rewritten", new Dictionary<string, string> { ["only.md"] = "# Only\n" });
        var forced = await git.Client().FetchAsync(id, new GitFetchRequest("main"), CancellationToken.None);
        Assert.AreEqual(rewritten, forced.After);
        var tree = await git.Client().TreeAsync(id, rewritten, "", CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "only.md" }, tree.Entries.Select(e => e.Name).ToArray());
        Assert.AreNotEqual(first, rewritten);
    }

    [TestMethod]
    public async Task TheFakeGitCommandsSeedAndCommitEndpoint()
    {
        var data = Path.Combine(Path.GetTempPath(), $"pnmtd-fake-git-test-{Guid.NewGuid():N}");
        var fixtures = new FakeGitFixtures(Path.Combine(data, "fixtures"));
        fixtures.Seed();
        var options = new RepositoryOptions { ServiceKey = "fake-key", DataPath = Path.Combine(data, "service") };
        var app = GitService.Build(options, new GitServiceExtras { Fixtures = fixtures }, "http://127.0.0.1:0",
            map: a => a.MapPost("/fixtures/{name}/commit", (string name) => Microsoft.AspNetCore.Http.Results.Json(new { commit = fixtures.Append(name, null, "Added.") })),
            logLevel: Microsoft.Extensions.Logging.LogLevel.Warning);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(GitService.Address(app)) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fake-key");
            var id = Guid.NewGuid();
            Assert.IsTrue((await http.PostAsJsonAsync($"/v1/repos/{id}",
                new GitRepoCreate("https://fixtures.test/network-docs.git", RepositoryAccess.HttpsPublic, null, null, false, null), GitServiceClient.Json)).IsSuccessStatusCode);
            var fetched = await (await http.PostAsJsonAsync($"/v1/repos/{id}/fetch", new GitFetchRequest("main"), GitServiceClient.Json))
                .Content.ReadFromJsonAsync<GitFetchResult>(GitServiceClient.Json);
            Assert.IsTrue(fetched!.Ok, fetched.Message);
            var docs = await http.GetFromJsonAsync<GitTree>($"/v1/repos/{id}/tree?commit={fetched.After}&path=docs", GitServiceClient.Json);
            CollectionAssert.AreEqual(new[] { "images", "firewall.md", "latest.md", "vpn.md" }, docs!.Entries.Select(e => e.Name).ToArray());
            var vpn = await http.GetStringAsync($"/v1/repos/{id}/blob?commit={fetched.After}&path=docs/vpn.md&max=100000");
            StringAssert.Contains(vpn, "# VPN setup for branch offices");
            StringAssert.Contains(vpn, "description: How the branch routers dial in");
            using var commit = await http.PostAsync("/fixtures/network-docs/commit", null);
            Assert.IsTrue(commit.IsSuccessStatusCode);
            var again = await (await http.PostAsJsonAsync($"/v1/repos/{id}/fetch", new GitFetchRequest("main"), GitServiceClient.Json))
                .Content.ReadFromJsonAsync<GitFetchResult>(GitServiceClient.Json);
            Assert.IsTrue(again!.Changed);
            StringAssert.Contains(await http.GetStringAsync($"/v1/repos/{id}/blob?commit={again.After}&path=docs/vpn.md&max=100000"), "Added.");
            // Seeding again keeps what is there.
            fixtures.Seed();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            Directory.Delete(data, recursive: true);
        }
    }
}
