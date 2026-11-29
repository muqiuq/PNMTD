using System.Diagnostics;
using PNMTD.Models.Db;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Tests.Repositories.Service;

/// <summary>
/// HTTPS against a real host in this process (docs/git-repositories-plan.md §5.3, §15.2): a self-signed certificate refused unless one
/// repository skips verification, the basic auth header only through git's environment and only to the host entered, redirects refused
/// with their address, and a host that hangs stopped by the timeout.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class GitHttpsTests
{
    private static GitServiceFixture git = null!;
    private static HttpsGitServer host = null!;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        git = await GitServiceFixture.StartAsync(o => o.FetchTimeoutSeconds = 5);
        host = await HttpsGitServer.StartAsync();
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await host.DisposeAsync();
        await git.DisposeAsync();
    }

    private static string Published(string name, out GitFixtureRemote remote)
    {
        remote = git.CreateRemote(name);
        remote.Commit("First", new Dictionary<string, string> { ["README.md"] = "# Readme\n", ["docs/a.md"] = "# A\n" });
        return host.Publish(remote.Name, remote.Local);
    }

    private static async Task<Guid> AddAsync(string url, RepositoryAccess access, bool skip, string? user = null, string? password = null)
    {
        var id = Guid.NewGuid();
        await git.Client().CreateAsync(id, new GitRepoCreate(url, access, user, password, skip, null), CancellationToken.None);
        return id;
    }

    [TestMethod]
    public async Task ASelfSignedCertificateIsRefusedUnlessThatRepositorySkipsIt()
    {
        var url = Published("tls", out var remote);
        var verified = await AddAsync(url, RepositoryAccess.HttpsPublic, skip: false);
        var check = await git.Client().CheckAsync(verified, CancellationToken.None);
        Assert.IsFalse(check.Ok);
        Assert.AreEqual(GitFailures.CertificateInvalid, check.Failure, check.Message);

        var skipped = await AddAsync(url, RepositoryAccess.HttpsPublic, skip: true);
        var fetched = await git.Client().FetchAsync(skipped, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(fetched.Ok, fetched.Message);
        Assert.AreEqual(remote.Head, fetched.After);

        // The other repository on the same host still verifies.
        Assert.AreEqual(GitFailures.CertificateInvalid, (await git.Client().CheckAsync(verified, CancellationToken.None)).Failure);
        // And turning it on for that one is a setting of the git service.
        await git.Client().SettingsAsync(verified, new GitSettings(true), CancellationToken.None);
        Assert.IsTrue((await git.Client().CheckAsync(verified, CancellationToken.None)).Ok);
    }

    [TestMethod]
    public async Task BasicAuthReachesTheHostThroughGitsEnvironmentOnly()
    {
        var url = Published("private", out var remote);
        host.RequireBasic(remote.Name, "pnmt", "s3cret-token");
        var right = await AddAsync(url, RepositoryAccess.HttpsBasic, skip: true, "pnmt", "s3cret-token");
        var fetched = await git.Client().FetchAsync(right, new GitFetchRequest("main"), CancellationToken.None);
        Assert.IsTrue(fetched.Ok, fetched.Message);
        var expected = "Basic " + Convert.ToBase64String("pnmt:s3cret-token"u8.ToArray());
        Assert.IsTrue(host.Requests.Any(r => r.Path.StartsWith($"/{remote.Name}.git/", StringComparison.Ordinal) && r.Header == expected));

        // Never in the copy's configuration or anywhere in its files, never in an answer.
        var copy = git.CopyPath(right);
        foreach (var file in Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories).Where(f => !f.Contains("/objects/", StringComparison.Ordinal)))
        {
            var text = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("s3cret-token", text, file);
            Assert.DoesNotContain(expected["Basic ".Length..], text, file);
            Assert.DoesNotContain("extraHeader", text, file);
        }
        var credentials = await git.Client().CredentialsAsync(right, CancellationToken.None);
        Assert.AreEqual("pnmt", credentials.Username);

        var wrong = await AddAsync(url, RepositoryAccess.HttpsBasic, skip: true, "pnmt", "wrong");
        var refused = await git.Client().CheckAsync(wrong, CancellationToken.None);
        Assert.IsFalse(refused.Ok);
        Assert.AreEqual(GitFailures.AuthRefused, refused.Failure, refused.Message);
        Assert.DoesNotContain("wrong", refused.Message!);

        var anonymous = await AddAsync(url, RepositoryAccess.HttpsPublic, skip: true);
        Assert.AreEqual(GitFailures.NotFound, (await git.Client().CheckAsync(anonymous, CancellationToken.None)).Failure, "private: not found, or not public");
    }

    [TestMethod]
    public async Task ARedirectIsntFollowedAndNamesItsAddress()
    {
        var target = Published("moved", out var moved);
        host.Redirect("old-place", moved.Name);
        var id = await AddAsync($"{host.BaseUrl}/old-place.git", RepositoryAccess.HttpsBasic, skip: true, "pnmt", "redirect-secret");
        var before = host.Requests.Count;
        var check = await git.Client().CheckAsync(id, CancellationToken.None);
        Assert.IsFalse(check.Ok);
        Assert.AreEqual(GitFailures.Redirected, check.Failure, check.Message);
        Assert.AreEqual(target, check.RedirectedTo);
        StringAssert.Contains(check.Message, target);
        // Nothing went to the other address, and the probe of the redirect had no credentials.
        var after = host.Requests.Skip(before).ToList();
        Assert.IsFalse(after.Any(r => r.Path.StartsWith($"/{moved.Name}.git", StringComparison.Ordinal)), string.Join(", ", after.Select(r => r.Path)));
        Assert.IsTrue(after.Any(r => !r.Authorization), "the probe of where it redirects is anonymous");
    }

    [TestMethod]
    public async Task AHostThatHangsIsStoppedByTheTimeout()
    {
        var url = Published("slow", out var remote);
        host.Delay(remote.Name, TimeSpan.FromSeconds(60));
        var id = await AddAsync(url, RepositoryAccess.HttpsPublic, skip: true);
        var watch = Stopwatch.StartNew();
        var check = await git.Client().CheckAsync(id, CancellationToken.None);
        Assert.IsFalse(check.Ok);
        Assert.AreEqual(GitFailures.Timeout, check.Failure, check.Message);
        Assert.IsLessThan(30_000L, watch.ElapsedMilliseconds);
        // No git of this call is left running.
        await Task.Delay(500);
        var ps = Process.Start(new ProcessStartInfo("ps", "-ax -o command") { RedirectStandardOutput = true })!;
        var processes = await ps.StandardOutput.ReadToEndAsync();
        await ps.WaitForExitAsync();
        Assert.DoesNotContain(remote.Name, processes);
    }
}
