using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Knowledge;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Models.Db;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;
using PNMTD.Services.Events;
using PNMTD.Tests.Knowledge;

namespace PNMTD.Tests.Repositories;

/// <summary>
/// Git repositories end to end (docs/git-repositories-plan.md §5–§8, §17): the app against the real git service in this process, with local
/// remotes behind the URLs the app accepts. Adding over SSH with a host key to trust, testing, fetching, browsing, a page from a file that
/// follows its changes, moves away and comes back, refusals, credentials in a file, linking and unlinking, removing, archived pages, a new
/// branch, a force push, credentials and certificates, a linked page's images, and the sensor.
/// </summary>
[TestClass]
public sealed class RepositoryFlowTests
{
    private const int MaxPageBytes = 20_000;

    private static GitServiceFixture git = null!;
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static HttpClient user = null!;
    private static HttpClient viewer = null!;

    /// <summary>A 1×1 PNG.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private const string Vpn = """
        ---
        description: How the branch routers dial in
        tags: [vpn, wireguard]
        ---
        # VPN setup for branch offices

        See [the firewall](firewall.md) and the map:

        ![Network](images/net.png)
        """;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        git = await GitServiceFixture.StartAsync();
        app = new TestApp(settings: new Dictionary<string, string?>(git.Settings)
        {
            ["KnowledgeBase:MaxPageBytes"] = MaxPageBytes.ToString(),
            ["Development:DoNotSendNotifications"] = "true",
        });
        admin = app.Client(Roles.Admin);
        // Knowledge base: Edit and Repositories: View, as a group would give them.
        user = app.ClientWithRights("KnowledgeBase:Edit,Repositories:View");
        viewer = app.ClientWithRights("KnowledgeBase:View");
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        app.Dispose();
        await git.DisposeAsync();
    }

    [TestInitialize]
    public async Task Clean()
    {
        await using var db = app.NewDb();
        await LinkedPageRulesTests.ClearAsync(db);
    }

    private static RepositoryFetchTask Task => app.Services.GetRequiredService<RepositoryFetchTask>();

    private static GitFixtureRemote Docs(string name = "docs")
    {
        var remote = git.CreateRemote(name);
        remote.Commit("First", new Dictionary<string, string>
        {
            ["README.md"] = "# Network docs\n\nStart here.",
            ["docs/vpn.md"] = Vpn,
            ["docs/firewall.md"] = "# Firewall\n\nRules.",
            ["scripts/backup.sh"] = "#!/bin/sh\necho backup\n",
        }, binary: new Dictionary<string, byte[]> { ["docs/images/net.png"] = Png });
        return remote;
    }

    private static async Task<RepositoryDetail> AddAsync(string url, RepositoryAccess access, string? username = null, string? password = null,
        bool skipTlsVerify = false)
    {
        var response = await admin.PostJsonAsync("/api/v1/repositories", new RepositoryCreateRequest(
            $"Repo {Guid.NewGuid():N}"[..13], url, access, username, password, skipTlsVerify));
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain("PRIVATE KEY", await response.Content.ReadAsStringAsync());
        return await response.ReadAsync<RepositoryDetail>();
    }

    private static async Task<RepositoryTestResult> TestAsync(Guid id) =>
        await (await admin.PostAsync($"/api/v1/repositories/{id}/test", null)).ReadAsync<RepositoryTestResult>();

    private static async Task FetchAsync(Guid id, HttpClient? client = null)
    {
        var response = await (client ?? admin).PostAsync($"/api/v1/repositories/{id}/fetch", null);
        Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync());
        await Task.WhenDoneAsync(id);
    }

    private static async Task<RepositoryDetail> GetAsync(Guid id) =>
        await (await admin.GetAsync($"/api/v1/repositories/{id}")).ReadAsync<RepositoryDetail>();

    /// <summary>A public repository of <paramref name="remote"/>, tested and fetched.</summary>
    private static async Task<RepositoryDetail> FetchedAsync(GitFixtureRemote remote)
    {
        var repository = await AddAsync(remote.HttpsUrl, RepositoryAccess.HttpsPublic);
        Assert.IsTrue((await TestAsync(repository.Id)).Ok);
        await FetchAsync(repository.Id);
        var fetched = await GetAsync(repository.Id);
        Assert.AreEqual(RepositoryState.Ok, fetched.State, fetched.LastError);
        return fetched;
    }

    private static async Task<KbPageDetail> PageFromAsync(Guid repository, string path, string? summary = null, params string[] tags)
    {
        var response = await user.PostJsonAsync("/api/v1/kb/pages/from-repository",
            new KbFromRepositoryRequest(repository, path, summary, tags, KbPageStatus.Published));
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        return await response.ReadAsync<KbPageDetail>();
    }

    private static async Task<KbPageDetail> PageAsync(int number) =>
        await (await user.GetAsync($"/api/v1/kb/pages/{number}")).ReadAsync<KbPageDetail>();

    private static async Task<List<KbRevisionItem>> RevisionsAsync(Guid page) =>
        await (await user.GetAsync($"/api/v1/kb/pages/{page}/revisions")).ReadAsync<List<KbRevisionItem>>();

    [TestMethod]
    public async Task AnSshRepositoryIsAddedItsHostKeyTrustedAndFetched()
    {
        var remote = Docs("ssh");
        var repository = await AddAsync(remote.ScpUrl, RepositoryAccess.SshKey);
        Assert.StartsWith("ssh-ed25519 ", repository.PublicKey);
        Assert.StartsWith("SHA256:", repository.KeyFingerprint);
        Assert.AreEqual(RepositoryState.NotTested, repository.State);
        Assert.AreEqual(1440, repository.FetchMinutes);
        Assert.IsTrue(repository.AutoFetch);
        Assert.AreEqual(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/v1/repositories/{repository.Id}/fetch", null)).StatusCode, "not tested yet");

        var unknown = await TestAsync(repository.Id);
        Assert.IsFalse(unknown.Ok);
        Assert.AreEqual(GitFailures.HostKeyUnknown, unknown.Error);
        Assert.IsNotNull(unknown.HostKey);
        Assert.StartsWith("SHA256:", unknown.HostKey.Fingerprint);
        // github.com's published key: well formed, but not what this host offered.
        Assert.AreEqual(HttpStatusCode.Conflict,
            (await admin.PostJsonAsync($"/api/v1/repositories/{repository.Id}/host-key", new RepositoryHostKeyRequest("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl"))).StatusCode,
            "only the key the host offered");
        Assert.AreEqual(HttpStatusCode.BadRequest,
            (await admin.PostJsonAsync($"/api/v1/repositories/{repository.Id}/host-key", new RepositoryHostKeyRequest("ssh-ed25519 not-base64!"))).StatusCode);
        var trusted = await (await admin.PostJsonAsync($"/api/v1/repositories/{repository.Id}/host-key", new RepositoryHostKeyRequest(unknown.HostKey.Key)))
            .ReadAsync<RepositoryDetail>();
        Assert.AreEqual(unknown.HostKey.Fingerprint, trusted.HostKeyFingerprint);

        var tested = await TestAsync(repository.Id);
        Assert.IsTrue(tested.Ok, tested.Message);
        Assert.AreEqual("main", tested.DefaultBranch);
        Assert.AreEqual("main", tested.Repository.Branch);
        Assert.AreEqual(RepositoryState.Ready, tested.Repository.State);

        await FetchAsync(repository.Id);
        var fetched = await GetAsync(repository.Id);
        Assert.AreEqual(RepositoryState.Ok, fetched.State, fetched.LastError);
        Assert.AreEqual(remote.Head, fetched.HeadCommit);
        Assert.IsGreaterThan(0L, fetched.SizeBytes ?? 0);
        var log = await (await admin.GetAsync($"/api/v1/repositories/{repository.Id}/fetches")).ReadAsync<List<RepositoryFetchItem>>();
        var entry = log.Single();
        Assert.AreEqual(RepositoryFetchTrigger.Manual, entry.Trigger);
        Assert.AreEqual(remote.Head, entry.ToCommit);
        Assert.IsNotNull(entry.ByName);

        var list = await (await admin.GetAsync("/api/v1/repositories")).ReadAsync<RepositoryList>();
        Assert.IsTrue(list.ServiceAvailable);
        Assert.IsGreaterThan(0L, list.Storage.UsedBytes);
        Assert.IsNotNull(list.Storage.FreeBytes);

        await using var db = app.NewDb();
        var events = await db.AuditLog.AsNoTracking().Where(a => a.TargetId == repository.Id.ToString()).Select(a => a.EventType).ToListAsync();
        CollectionAssert.IsSubsetOf(new[] { AuditEvents.RepositoryAdded, AuditEvents.RepositoryHostKeyTrusted }, events);
        Assert.IsTrue(await db.Sensors.AnyAsync(s => s.Type == SensorType.SYSTEM && s.Parameters == SystemSensorKeys.Repositories), "the sensor came with it");
    }

    [TestMethod]
    public async Task BrowsingShowsFoldersFilesAndBytesTypedByTheirContent()
    {
        var remote = Docs("browse");
        var repository = await AddAsync(remote.HttpsUrl, RepositoryAccess.HttpsPublic);
        Assert.IsTrue((await TestAsync(repository.Id)).Ok);
        Assert.AreEqual(HttpStatusCode.Conflict, (await user.GetAsync($"/api/v1/repositories/{repository.Id}/tree")).StatusCode, "not fetched yet");
        await FetchAsync(repository.Id, user);

        var root = await (await user.GetAsync($"/api/v1/repositories/{repository.Id}/tree")).ReadAsync<RepositoryTree>();
        CollectionAssert.AreEqual(new[] { "docs", "scripts", "README.md" }, root.Entries.Select(e => e.Name).ToArray(), "folders first");
        Assert.IsNotNull(root.Readme);
        Assert.AreEqual(RepositoryFileKind.Markdown, root.Readme.Kind);
        var docs = await (await user.GetAsync($"/api/v1/repositories/{repository.Id}/tree?path=docs")).ReadAsync<RepositoryTree>();
        Assert.IsTrue(docs.Entries.Single(e => e.Name == "vpn.md").Markdown);
        Assert.AreEqual(RepositoryEntryKind.Folder, docs.Entries.Single(e => e.Name == "images").Kind);

        var vpn = await (await user.GetAsync($"/api/v1/repositories/{repository.Id}/file?path=docs/vpn.md")).ReadAsync<RepositoryFile>();
        Assert.AreEqual(RepositoryFileKind.Markdown, vpn.Kind);
        Assert.AreEqual("VPN setup for branch offices", vpn.Title);
        Assert.AreEqual("How the branch routers dial in", vpn.FrontMatterSummary);
        CollectionAssert.AreEqual(new[] { "vpn", "wireguard" }, vpn.FrontMatterTags.ToArray());
        Assert.AreEqual("First", vpn.LastCommit?.Subject);
        Assert.IsNull(vpn.Page);

        var image = await (await user.GetAsync($"/api/v1/repositories/{repository.Id}/file?path=docs/images/net.png")).ReadAsync<RepositoryFile>();
        Assert.AreEqual(RepositoryFileKind.Image, image.Kind);
        var raw = await user.GetAsync($"/api/v1/repositories/{repository.Id}/raw/{image.Commit}/docs/images/net.png");
        Assert.AreEqual(HttpStatusCode.OK, raw.StatusCode);
        Assert.AreEqual("image/png", raw.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("inline", raw.Content.Headers.ContentDisposition?.DispositionType);
        CollectionAssert.AreEqual(Png, await raw.Content.ReadAsByteArrayAsync());

        var script = await (await user.GetAsync($"/api/v1/repositories/{repository.Id}/file?path=scripts/backup.sh")).ReadAsync<RepositoryFile>();
        Assert.AreEqual(RepositoryFileKind.Text, script.Kind);
        var download = await user.GetAsync($"/api/v1/repositories/{repository.Id}/raw/{script.Commit}/scripts/backup.sh");
        Assert.AreEqual("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.AreEqual("nosniff", download.Headers.GetValues("X-Content-Type-Options").Single());

        Assert.AreEqual(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/repositories/{repository.Id}/file?path=docs/none.md")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.GetAsync($"/api/v1/repositories/{repository.Id}/file?path=../etc/passwd")).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.GetAsync($"/api/v1/repositories/{repository.Id}/raw/HEAD/docs/vpn.md")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/repositories/{repository.Id}/tree")).StatusCode);
    }

    [TestMethod]
    public async Task APageFromAFileFollowsItsChangesMovesAwayAndComesBack()
    {
        var remote = Docs("follow");
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/vpn.md", "How the branch routers dial in", "vpn", "wireguard");
        Assert.AreEqual("VPN setup for branch offices", page.Title, "the first heading");
        Assert.AreEqual(Vpn, page.Content);
        Assert.AreEqual("How the branch routers dial in", page.Summary);
        Assert.IsNotNull(page.Source);
        Assert.AreEqual(remote.Head, page.Source.Commit);
        Assert.IsTrue(page.Source.Available);
        Assert.AreEqual("First", page.Source.LastCommit?.Subject);
        StringAssert.Contains((await RevisionsAsync(page.Id)).Single().Changes.Single(c => c.Kind == KbChangeKinds.Source).Text, "Linked to");

        var changed = remote.Commit("Fix the VPN steps", new Dictionary<string, string> { ["docs/vpn.md"] = "# VPN for branches\n\nNew steps." });
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        Assert.AreEqual("VPN for branches", page.Title, "the title follows the heading");
        Assert.AreEqual("# VPN for branches\n\nNew steps.", page.Content);
        Assert.AreEqual(changed, page.Source!.Commit);
        var revision = (await RevisionsAsync(page.Id))[0];
        Assert.AreEqual(repository.Name, revision.ByName);
        Assert.AreEqual("repository", revision.Via);
        Assert.StartsWith($"{changed[..7]} Fix the VPN steps", revision.Note);
        var detail = await (await user.GetAsync($"/api/v1/kb/pages/{page.Id}/revisions/{revision.Number}")).ReadAsync<KbRevisionDetail>();
        Assert.AreEqual(changed, detail.SourceCommit);

        var revisions = (await RevisionsAsync(page.Id)).Count;
        var other = remote.Commit("Firewall only", new Dictionary<string, string> { ["docs/firewall.md"] = "# Firewall\n\nMore rules." });
        await FetchAsync(repository.Id);
        Assert.AreEqual(revisions, (await RevisionsAsync(page.Id)).Count, "an unchanged file makes no revision");
        Assert.AreEqual(other, (await PageAsync(page.Number)).Source!.Commit);

        remote.Commit("Remove the VPN page", delete: ["docs/vpn.md"]);
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        Assert.AreEqual(KbSourceState.Missing, page.Source!.State);
        Assert.AreEqual(KbPageStatus.NeedsReview, page.Status);
        Assert.AreEqual("# VPN for branches\n\nNew steps.", page.Content, "the page keeps its text");
        StringAssert.Contains(page.Source.Message, "is gone from main");

        remote.Commit("Back again", new Dictionary<string, string> { ["docs/vpn.md"] = "# VPN for branches\n\nBack." });
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        Assert.AreEqual(KbSourceState.Ok, page.Source!.State);
        Assert.AreEqual("# VPN for branches\n\nBack.", page.Content);
        Assert.AreEqual(KbPageStatus.NeedsReview, page.Status, "the status stays as it is");
        var linked = await (await admin.GetAsync($"/api/v1/repositories/{repository.Id}/pages")).ReadAsync<List<RepositoryLinkedPage>>();
        Assert.AreEqual(page.Number, linked.Single().Number);
    }

    [TestMethod]
    public async Task LargeFilesOtherBytesAndCredentialsAreHandled()
    {
        var remote = Docs("refuse");
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/firewall.md");

        remote.Commit("Huge", new Dictionary<string, string> { ["docs/firewall.md"] = "# Firewall\n\n" + new string('x', MaxPageBytes + 10) });
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        Assert.AreEqual(KbSourceState.Refused, page.Source!.State);
        StringAssert.Contains(page.Source.Message, "KnowledgeBase:MaxPageBytes");
        Assert.AreEqual("# Firewall\n\nRules.", page.Content);
        Assert.AreEqual(1, (await (await admin.GetAsync($"/api/v1/repositories/{repository.Id}/fetches")).ReadAsync<List<RepositoryFetchItem>>())[0].PagesRefused);

        remote.Commit("Binary", binary: new Dictionary<string, byte[]> { ["docs/firewall.md"] = [0x23, 0x20, 0xC3, 0x28, 0x0A] });
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        StringAssert.Contains(page.Source!.Message, "UTF-8");

        remote.Commit("Oops", new Dictionary<string, string> { ["docs/firewall.md"] = "# Firewall\n\nRouter: admin\npassword: Sup3rS3cret!x9\n" });
        await FetchAsync(repository.Id);
        page = await PageAsync(page.Number);
        Assert.AreEqual(KbSourceState.Ok, page.Source!.State);
        Assert.IsTrue(page.Sensitive, "a credential in the file marks the page sensitive");
        StringAssert.Contains(page.Content, "Sup3rS3cret", "the text is updated anyway");
        var revision = (await RevisionsAsync(page.Id))[0];
        var line = revision.Changes.Single(c => c.Kind == KbChangeKinds.Source && c.Text.StartsWith("Marked sensitive", StringComparison.Ordinal)).Text;
        StringAssert.Contains(line, "line 4");
        Assert.IsFalse(revision.Changes.Any(c => c.Text.Contains("Sup3r", StringComparison.Ordinal)), "never the text");

        var big = remote.Commit("Big file", new Dictionary<string, string> { ["docs/big.md"] = new string('y', MaxPageBytes + 1) });
        await FetchAsync(repository.Id);
        var refused = await user.PostJsonAsync("/api/v1/kb/pages/from-repository", new KbFromRepositoryRequest(repository.Id, "docs/big.md", null, [], KbPageStatus.Published));
        Assert.AreEqual(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.AreEqual(KbSources.FileRefused, (await refused.ProblemAsync()).GetProperty("code").GetString());
        Assert.IsNotNull(big);
    }

    [TestMethod]
    public async Task LinkingAnExistingPageReplacesItsTitleAndTextOnce()
    {
        var remote = Docs("link");
        var repository = await FetchedAsync(remote);
        var own = (await (await user.PostJsonAsync("/api/v1/kb/pages", KbPageTests.Request("Written here", "My own text.", "own"))).ReadAsync<KbSaveResult>()).Page;
        var stale = own.Revision;

        Assert.AreEqual(HttpStatusCode.BadRequest,
            (await user.PutJsonAsync($"/api/v1/kb/pages/{own.Id}/source", new KbSourceLinkRequest(repository.Id, "scripts/backup.sh", own.Revision))).StatusCode,
            "only Markdown");
        var linked = await (await user.PutJsonAsync($"/api/v1/kb/pages/{own.Id}/source", new KbSourceLinkRequest(repository.Id, "docs/vpn.md", own.Revision)))
            .ReadAsync<KbPageDetail>();
        Assert.AreEqual("VPN setup for branch offices", linked.Title);
        Assert.AreEqual(Vpn, linked.Content);
        CollectionAssert.Contains(linked.Tags.Select(t => t.Name).ToList(), "own", "tags stay");
        var before = await (await user.GetAsync($"/api/v1/kb/pages/{own.Id}/revisions/{stale}")).ReadAsync<KbRevisionDetail>();
        Assert.AreEqual("My own text.", before.Content, "the old text stays in the history");

        var other = (await (await user.PostJsonAsync("/api/v1/kb/pages", KbPageTests.Request("Another page", "Text."))).ReadAsync<KbSaveResult>()).Page;
        var taken = await user.PutJsonAsync($"/api/v1/kb/pages/{other.Id}/source", new KbSourceLinkRequest(repository.Id, "docs/vpn.md", other.Revision));
        Assert.AreEqual(HttpStatusCode.Conflict, taken.StatusCode);
        var problem = await taken.ProblemAsync();
        Assert.AreEqual(KbSources.AlreadyLinked, problem.GetProperty("code").GetString());
        Assert.AreEqual(own.Number, problem.GetProperty("number").GetInt32());
        Assert.AreEqual(HttpStatusCode.Conflict, (await user.PostJsonAsync("/api/v1/kb/pages/from-repository",
            new KbFromRepositoryRequest(repository.Id, "docs/vpn.md", null, [], KbPageStatus.Published))).StatusCode);

        var conflict = await user.PutJsonAsync($"/api/v1/kb/pages/{own.Id}/source", new KbSourceLinkRequest(repository.Id, "docs/firewall.md", stale));
        Assert.AreEqual("edit_conflict", (await conflict.ProblemAsync()).GetProperty("code").GetString());

        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.KbPageSourceLinked && a.TargetId == own.Id.ToString()));
    }

    [TestMethod]
    public async Task RemovingARepositoryUnlinksItsPagesAndTheGitServiceForgetsIt()
    {
        var remote = Docs("remove");
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/vpn.md");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await user.DeleteAsync($"/api/v1/repositories/{repository.Id}")).StatusCode, "Manage removes");
        Assert.AreEqual(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/repositories/{repository.Id}")).StatusCode);
        page = await PageAsync(page.Number);
        Assert.IsNull(page.Source);
        Assert.AreEqual(Vpn, page.Content, "it keeps its text");
        StringAssert.Contains((await RevisionsAsync(page.Id))[0].Changes.Single(c => c.Kind == KbChangeKinds.Source).Text, "was removed");
        var gone = await Assert.ThrowsExactlyAsync<GitServiceException>(() => git.Client().CredentialsAsync(repository.Id, default));
        Assert.AreEqual(GitFailures.UnknownRepository, gone.Code);
        Assert.IsFalse(Directory.Exists(git.CopyPath(repository.Id)));
        await using var db = app.NewDb();
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.RepositoryRemoved && a.TargetId == repository.Id.ToString()));
    }

    [TestMethod]
    public async Task AnArchivedPageWaitsAndItsRestoreCatchesUp()
    {
        var remote = Docs("archive");
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/firewall.md");
        Assert.AreEqual(HttpStatusCode.OK, (await user.PostAsync($"/api/v1/kb/pages/{page.Id}/archive", null)).StatusCode);
        remote.Commit("While archived", new Dictionary<string, string> { ["docs/firewall.md"] = "# Firewall\n\nChanged meanwhile." });
        await FetchAsync(repository.Id);
        Assert.AreEqual("# Firewall\n\nRules.", (await PageAsync(page.Number)).Content, "archived pages aren't followed");
        Assert.AreEqual(HttpStatusCode.OK, (await user.PostAsync($"/api/v1/kb/pages/{page.Id}/restore", null)).StatusCode);
        await Task.WhenDoneAsync(repository.Id);
        Assert.AreEqual("# Firewall\n\nChanged meanwhile.", (await PageAsync(page.Number)).Content, "restored, it is brought up at once");
    }

    [TestMethod]
    public async Task ANewBranchAndAForcePushAreFollowed()
    {
        var remote = Docs("branch");
        var first = remote.Head;
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/firewall.md");
        remote.Branch("release");
        remote.Commit("On release", new Dictionary<string, string> { ["docs/firewall.md"] = "# Firewall\n\nRelease rules." });
        remote.Checkout("main");
        var changed = await (await admin.PutJsonAsync($"/api/v1/repositories/{repository.Id}",
            new RepositoryUpdateRequest(repository.Name, "release", 60, true, false))).ReadAsync<RepositoryDetail>();
        Assert.AreEqual("release", changed.Branch);
        await Task.WhenDoneAsync(repository.Id);
        Assert.AreEqual("# Firewall\n\nRelease rules.", (await PageAsync(page.Number)).Content, "a new branch is fetched at once");

        remote.Checkout("release");
        remote.ResetHard(first);
        await FetchAsync(repository.Id);
        Assert.AreEqual("# Firewall\n\nRules.", (await PageAsync(page.Number)).Content, "a force push: blobs are compared, not history");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutJsonAsync($"/api/v1/repositories/{repository.Id}",
            new RepositoryUpdateRequest(repository.Name, "--upload-pack=x", 60, true, false))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutJsonAsync($"/api/v1/repositories/{repository.Id}",
            new RepositoryUpdateRequest(repository.Name, null, 7, true, false))).StatusCode, "only the choices");
    }

    [TestMethod]
    public async Task PasswordsKeysAndCertificatesAreReplacedAndAudited()
    {
        var remote = Docs("creds");
        var basic = await AddAsync(remote.HttpsUrl, RepositoryAccess.HttpsBasic, FakeGitFixtures.Username, "wrong-password");
        Assert.AreEqual(GitFailures.AuthRefused, (await TestAsync(basic.Id)).Error);
        var replaced = await admin.PutJsonAsync($"/api/v1/repositories/{basic.Id}/credentials",
            new RepositoryCredentialsRequest(FakeGitFixtures.Username, FakeGitFixtures.Password));
        Assert.DoesNotContain(FakeGitFixtures.Password, await replaced.Content.ReadAsStringAsync());
        Assert.IsTrue((await replaced.ReadAsync<RepositoryDetail>()).PasswordSet);
        Assert.IsTrue((await TestAsync(basic.Id)).Ok);

        var selfSigned = await AddAsync(remote.SelfSignedUrl, RepositoryAccess.HttpsPublic);
        Assert.AreEqual(GitFailures.CertificateInvalid, (await TestAsync(selfSigned.Id)).Error);
        await (await admin.PutJsonAsync($"/api/v1/repositories/{selfSigned.Id}",
            new RepositoryUpdateRequest(selfSigned.Name, null, 1440, true, true))).ReadAsync<RepositoryDetail>();
        Assert.IsTrue((await TestAsync(selfSigned.Id)).Ok, "skipped for this repository");

        var ssh = await AddAsync(remote.SshUrl, RepositoryAccess.SshKey);
        var renewed = await (await admin.PutJsonAsync($"/api/v1/repositories/{ssh.Id}/credentials", new RepositoryCredentialsRequest(null, null)))
            .ReadAsync<RepositoryDetail>();
        Assert.AreNotEqual(ssh.KeyFingerprint, renewed.KeyFingerprint);
        Assert.AreEqual(HttpStatusCode.Conflict, (await admin.PutJsonAsync($"/api/v1/repositories/{selfSigned.Id}/credentials",
            new RepositoryCredentialsRequest(null, null))).StatusCode, "a public repository has none");

        await using var db = app.NewDb();
        var entries = await db.AuditLog.AsNoTracking()
            .Where(a => a.TargetId == basic.Id.ToString() || a.TargetId == selfSigned.Id.ToString() || a.TargetId == ssh.Id.ToString()).ToListAsync();
        Assert.IsTrue(entries.Any(e => e.EventType == AuditEvents.RepositoryCredentialsReplaced && e.TargetId == basic.Id.ToString()));
        Assert.IsTrue(entries.Any(e => e.EventType == AuditEvents.RepositoryChanged && e.TargetId == selfSigned.Id.ToString()));
        Assert.IsFalse(entries.Any(e => (e.Detail ?? "").Contains(FakeGitFixtures.Password) || (e.Detail ?? "").Contains("wrong-password")), "never a password");
    }

    [TestMethod]
    public async Task ALinkedPagesImagesAreOnlyImagesOfItsRepository()
    {
        var remote = Docs("images");
        var repository = await FetchedAsync(remote);
        var page = await PageFromAsync(repository.Id, "docs/vpn.md");
        var image = await viewer.GetAsync($"/api/v1/kb/pages/{page.Id}/source/{repository.HeadCommit}/docs/images/net.png");
        Assert.AreEqual(HttpStatusCode.OK, image.StatusCode, "Knowledge base: View is enough");
        Assert.AreEqual("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/kb/pages/{page.Id}/source/{repository.HeadCommit}/scripts/backup.sh")).StatusCode,
            "nothing but images");
        Assert.AreEqual(HttpStatusCode.BadRequest, (await viewer.GetAsync($"/api/v1/kb/pages/{page.Id}/source/main/docs/images/net.png")).StatusCode);
        var own = (await (await user.PostJsonAsync("/api/v1/kb/pages", KbPageTests.Request("Not linked", "Text."))).ReadAsync<KbSaveResult>()).Page;
        Assert.AreEqual(HttpStatusCode.NotFound, (await viewer.GetAsync($"/api/v1/kb/pages/{own.Id}/source/{repository.HeadCommit}/docs/images/net.png")).StatusCode);
    }

    [TestMethod]
    public async Task OneFetchAtATimeAndRepeatedFailuresRaise431()
    {
        var remote = Docs("failing");
        var repository = await FetchedAsync(remote);
        Assert.IsTrue(Task.Request(repository.Id, RepositoryFetchTrigger.Manual, "a"));
        Assert.IsFalse(Task.Request(repository.Id, RepositoryFetchTrigger.Manual, "b"), "the second joins the first");
        await Task.WhenDoneAsync(repository.Id);

        Directory.Delete(remote.Path, recursive: true);
        for (var i = 0; i < 3; i++)
        {
            await FetchAsync(repository.Id);
        }
        var failing = await GetAsync(repository.Id);
        Assert.AreEqual(RepositoryState.Failing, failing.State);
        Assert.AreEqual(3, failing.Failures);
        Assert.IsNotNull(failing.LastError);
        await app.Services.GetRequiredService<RepositorySensor>().RefreshAsync(default);
        await using var db = app.NewDb();
        var sensor = await db.Sensors.AsNoTracking().SingleAsync(s => s.Type == SensorType.SYSTEM && s.Parameters == SystemSensorKeys.Repositories);
        var last = await db.Events.AsNoTracking().Where(e => e.SensorId == sensor.Id).OrderByDescending(e => e.Created).FirstAsync();
        Assert.AreEqual(PNMTStatusCodes.REPOSITORY_FETCH_FAILING, last.Code);
        StringAssert.Contains(last.Message, repository.Name);
    }
}
