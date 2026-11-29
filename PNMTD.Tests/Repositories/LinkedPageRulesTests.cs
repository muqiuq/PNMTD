using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Data;
using PNMTD.Knowledge;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Models.Db;
using PNMTD.Repositories;
using PNMTD.Tests.Knowledge;

namespace PNMTD.Tests.Repositories;

/// <summary>
/// Git repositories' rules that need no git service (docs/git-repositories-plan.md §4.5, §5.1, §5.9, §7.3, §7.4): a linked page's title and
/// content are read-only and everything else saves, restore is refused, unlinking works with the feature off, the list's filter, the
/// add dialog's checks, the sensor and the schedule. The git service here never answers (port 9). Linked pages are made in the database.
/// </summary>
[TestClass]
public sealed class LinkedPageRulesTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static HttpClient user = null!;

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>
        {
            ["Repositories:ServiceKey"] = "linked-page-rules-key",
            ["Repositories:ServiceUrl"] = "http://127.0.0.1:9",
            ["Repositories:AllowedHosts"] = "github.com git.example.com",
        });
        admin = app.Client(Roles.Admin);
        user = app.Client(Roles.User);
    }

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    /// <summary>Only these tests and RepositoryFlowTests make repositories: each starts without any.</summary>
    [TestInitialize]
    public async Task Clean()
    {
        await using var db = app.NewDb();
        await ClearAsync(db);
    }

    internal static async Task ClearAsync(PnmtdDbContext db)
    {
        await db.KbPages.Where(p => p.SourceRepositoryId != null).ExecuteUpdateAsync(u => u
            .SetProperty(p => p.SourceRepositoryId, (Guid?)null).SetProperty(p => p.SourcePath, (string?)null)
            .SetProperty(p => p.SourceCommit, (string?)null).SetProperty(p => p.SourceBlob, (string?)null).SetProperty(p => p.SourceState, (KbSourceState?)null));
        await db.Repositories.ExecuteDeleteAsync();
    }

    private static RepositoryEntity Repository(string name, Action<RepositoryEntity>? change = null)
    {
        var now = Clock.UtcNow;
        var repository = new RepositoryEntity
        {
            Id = Guid.NewGuid(), Name = name, NormalizedName = name.ToLowerInvariant(), Url = "git@git.example.com:infra/docs.git", Host = "git.example.com",
            Access = RepositoryAccess.SshKey, Branch = "main", State = RepositoryState.Ok, HeadCommit = new string('a', 40), CreatedAt = now, UpdatedAt = now,
        };
        change?.Invoke(repository);
        return repository;
    }

    /// <summary>A page linked to <paramref name="path"/> of a new repository, as a fetch would have left it.</summary>
    private static async Task<(KbPageDetail Page, RepositoryEntity Repository)> LinkedAsync(string path = "docs/vpn.md")
    {
        var title = $"VPN setup {Guid.NewGuid():N}"[..20];
        var page = (await (await user.PostJsonAsync("/api/v1/kb/pages", KbPageTests.Request(title, "# VPN setup\n\nDial in.", "vpn")))
            .ReadAsync<KbSaveResult>()).Page;
        var repository = Repository($"Docs {Guid.NewGuid():N}"[..13]);
        await using (var db = app.NewDb())
        {
            db.Repositories.Add(repository);
            await db.SaveChangesAsync();
            await db.KbPages.Where(p => p.Id == page.Id).ExecuteUpdateAsync(u => u
                .SetProperty(p => p.SourceRepositoryId, repository.Id).SetProperty(p => p.SourcePath, path)
                .SetProperty(p => p.SourceCommit, repository.HeadCommit).SetProperty(p => p.SourceBlob, new string('b', 40))
                .SetProperty(p => p.SourceState, KbSourceState.Ok));
        }
        return (await (await user.GetAsync($"/api/v1/kb/pages/{page.Number}")).ReadAsync<KbPageDetail>(), repository);
    }

    [TestMethod]
    public async Task ALinkedPagesTitleAndContentAreItsFilesAndEverythingElseSaves()
    {
        var (page, repository) = await LinkedAsync();
        Assert.IsNotNull(page.Source);
        Assert.AreEqual(repository.Name, page.Source.RepositoryName);
        Assert.AreEqual("docs/vpn.md", page.Source.Path);
        Assert.AreEqual("main", page.Source.Branch);
        Assert.IsFalse(page.Source.Available, "the git service doesn't answer");
        CollectionAssert.AreEqual(new[] { "docs/vpn.md" }, page.Source.LinkedFiles.Select(f => f.Path).ToArray());

        var content = KbPageTests.From(page);
        content.Content = "# VPN setup\n\nChanged here.";
        var refused = await user.PutJsonAsync($"/api/v1/kb/pages/{page.Id}", content);
        Assert.AreEqual(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.ProblemAsync();
        Assert.AreEqual(KbErrors.FromRepository, problem.GetProperty("code").GetString());
        Assert.AreEqual("content", problem.GetProperty("field").GetString());

        var title = KbPageTests.From(page);
        title.Title = "Another title";
        var titleProblem = await (await user.PutJsonAsync($"/api/v1/kb/pages/{page.Id}", title)).ProblemAsync();
        Assert.AreEqual("title", titleProblem.GetProperty("field").GetString());

        var details = KbPageTests.From(page);
        details.Summary = "How branch routers dial in";
        details.Tags = ["vpn", "wireguard"];
        details.Status = KbPageStatus.NeedsReview;
        details.WrittenWithAi = true;
        var saved = await (await user.PutJsonAsync($"/api/v1/kb/pages/{page.Id}", details)).ReadAsync<KbSaveResult>();
        Assert.AreEqual("How branch routers dial in", saved.Page.Summary);
        CollectionAssert.AreEquivalent(new[] { "vpn", "wireguard" }, saved.Page.Tags.Select(t => t.Name).ToArray());
        Assert.AreEqual(KbPageStatus.NeedsReview, saved.Page.Status);
        Assert.AreEqual(page.Content, saved.Page.Content);
        Assert.IsNotNull(saved.Page.Source, "still linked");
    }

    [TestMethod]
    public async Task RestoringAnOldRevisionOfALinkedPageIsRefused()
    {
        var (page, _) = await LinkedAsync();
        var response = await user.PostAsync($"/api/v1/kb/pages/{page.Id}/revisions/1/restore", null);
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        Assert.AreEqual(KbErrors.FromRepository, (await response.ProblemAsync()).GetProperty("code").GetString());
    }

    [TestMethod]
    public async Task UnlinkingKeepsTheTextAndWorksWithTheFeatureOff()
    {
        var (page, repository) = await LinkedAsync();
        using var off = new TestApp();
        var client = off.Client(Roles.User);
        Assert.AreEqual(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/repositories")).StatusCode);
        Assert.AreEqual(RepositorySetup.DisabledCode, (await (await off.Client(Roles.Admin).GetAsync("/api/v1/repositories")).ProblemAsync())
            .GetProperty("code").GetString());
        var linkedOff = await (await client.GetAsync($"/api/v1/kb/pages/{page.Number}")).ReadAsync<KbPageDetail>();
        Assert.IsNotNull(linkedOff.Source, "a linked page stays one while the feature is off");
        Assert.IsFalse(linkedOff.Source.Available);

        var unlinked = await (await client.DeleteAsync($"/api/v1/kb/pages/{page.Id}/source")).ReadAsync<KbPageDetail>();
        Assert.IsNull(unlinked.Source);
        Assert.AreEqual(page.Title, unlinked.Title);
        Assert.AreEqual(page.Content, unlinked.Content);
        var revisions = await (await client.GetAsync($"/api/v1/kb/pages/{page.Id}/revisions")).ReadAsync<List<KbRevisionItem>>();
        var change = revisions[0].Changes.Single(c => c.Kind == KbChangeKinds.Source);
        StringAssert.Contains(change.Text, $"Unlinked from {repository.Name} · docs/vpn.md");
        Assert.AreEqual(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/v1/kb/pages/{page.Id}/source")).StatusCode, "not linked any more");

        var edit = KbPageTests.From(unlinked);
        edit.Content = "# VPN setup\n\nNow written here.";
        Assert.AreEqual("# VPN setup\n\nNow written here.",
            (await (await client.PutJsonAsync($"/api/v1/kb/pages/{page.Id}", edit)).ReadAsync<KbSaveResult>()).Page.Content);
    }

    [TestMethod]
    public async Task TheListFiltersAndNamesTheRepository()
    {
        var (page, repository) = await LinkedAsync();
        var tag = page.Tags[0].Name;
        var linked = await (await user.GetAsync($"/api/v1/kb/pages?source=repository&pageSize=200")).ReadAsync<Paged<KbPageListItem>>();
        var row = linked.Items.Single(p => p.Id == page.Id);
        Assert.AreEqual(repository.Name, row.SourceRepository);
        Assert.IsTrue(linked.Items.All(p => p.SourceRepository is not null));
        var own = await (await user.GetAsync($"/api/v1/kb/pages?source=own&tags={tag}&pageSize=200")).ReadAsync<Paged<KbPageListItem>>();
        Assert.IsFalse(own.Items.Any(p => p.Id == page.Id));
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.GetAsync("/api/v1/kb/pages?source=elsewhere")).StatusCode);
    }

    [TestMethod]
    public async Task AddingChecksTheAddressAccessAndHostBeforeAskingTheGitService()
    {
        async Task<HttpStatusCode> Add(object body) => (await admin.PostJsonAsync("/api/v1/repositories", body)).StatusCode;
        Assert.AreEqual(HttpStatusCode.BadRequest, await Add(new { name = "X", url = "http://github.com/a/b.git", access = "HttpsPublic" }));
        Assert.AreEqual(HttpStatusCode.BadRequest, await Add(new { name = "X", url = "https://github.com/a/b.git", access = "SshKey" }), "SSH needs an SSH address");
        Assert.AreEqual(HttpStatusCode.BadRequest, await Add(new { name = "X", url = "https://github.com/a/b.git", access = "HttpsBasic", username = "u" }),
            "basic auth needs the password");
        Assert.AreEqual(HttpStatusCode.BadRequest, await Add(new { name = "X", url = "git@github.com:a/b.git", access = "SshKey", skipTlsVerify = true }));
        Assert.AreEqual(HttpStatusCode.BadRequest, await Add(new { name = "", url = "git@github.com:a/b.git", access = "SshKey" }));
        var notAllowed = await admin.PostJsonAsync("/api/v1/repositories", new { name = "X", url = "https://gitlab.com/a/b.git", access = "HttpsPublic" });
        Assert.AreEqual(HttpStatusCode.UnprocessableEntity, notAllowed.StatusCode);
        Assert.AreEqual(RepositoryErrors.HostNotAllowed, (await notAllowed.ProblemAsync()).GetProperty("code").GetString());
        var down = await admin.PostJsonAsync("/api/v1/repositories", new { name = "X", url = "https://github.com/a/b.git", access = "HttpsPublic" });
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, down.StatusCode);
        Assert.AreEqual(GitServiceUnavailableException.Code, (await down.ProblemAsync()).GetProperty("code").GetString());
        await using var db = app.NewDb();
        Assert.IsFalse(await db.Repositories.AnyAsync(), "nothing stored while the git service is down");
    }

    [TestMethod]
    public async Task TheListAnswersWhileTheGitServiceDoesnt()
    {
        var (_, repository) = await LinkedAsync();
        var list = await (await admin.GetAsync("/api/v1/repositories")).ReadAsync<RepositoryList>();
        Assert.IsFalse(list.ServiceAvailable);
        Assert.AreEqual(1, list.Items.Single(r => r.Id == repository.Id).LinkedPages);
        Assert.AreEqual(1440, list.DefaultFetchMinutes);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/repositories")).StatusCode, "no group holds the area by default");
    }

    [TestMethod]
    public async Task TheSensorNamesFailingRepositoriesAndTheGitServicesProblems()
    {
        var sensor = app.Services.GetRequiredService<RepositorySensor>();
        var status = new RepositoryStatus();
        var own = new RepositorySensor(app.Services.GetRequiredService<IDbContextFactory<PnmtdDbContext>>(),
            app.Services.GetRequiredService<PNMTD.Services.Events.SystemSensors>(), status,
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<RepositoryOptions>>());
        await using var db = app.NewDb();
        db.Repositories.Add(Repository("Never fetched", r => { r.Failures = 9; r.LastSuccessAt = null; r.State = RepositoryState.Failing; }));
        db.Repositories.Add(Repository("Manual only", r => { r.Failures = 9; r.LastSuccessAt = Clock.UtcNow; r.AutoFetch = false; }));
        db.Repositories.Add(Repository("Two failures", r => { r.Failures = 2; r.LastSuccessAt = Clock.UtcNow; }));
        await db.SaveChangesAsync();
        Assert.AreEqual(PNMTStatusCodes.SYSTEM_OK, (await own.StateAsync(db, default)).Code);

        db.Repositories.Add(Repository("Vendor notes", r => { r.Failures = 3; r.LastSuccessAt = Clock.UtcNow; r.LastError = "The host refuses the key."; }));
        await db.SaveChangesAsync();
        var failing = await own.StateAsync(db, default);
        Assert.AreEqual(PNMTStatusCodes.REPOSITORY_FETCH_FAILING, failing.Code);
        StringAssert.Contains(failing.Message, "Vendor notes");
        StringAssert.Contains(failing.Message, "The host refuses the key.");
        Assert.IsFalse(failing.Message.Contains("Never fetched") || failing.Message.Contains("Manual only") || failing.Message.Contains("Two failures"));

        status.Failed(Clock.UtcNow.AddMinutes(-2));
        Assert.AreEqual(PNMTStatusCodes.REPOSITORY_FETCH_FAILING, (await own.StateAsync(db, default)).Code, "within the 3 minutes' grace");
        status.Failed(Clock.UtcNow.AddMinutes(-4));
        var down = new RepositoryStatus();
        down.Failed(Clock.UtcNow.AddMinutes(-4));
        var own2 = new RepositorySensor(app.Services.GetRequiredService<IDbContextFactory<PnmtdDbContext>>(),
            app.Services.GetRequiredService<PNMTD.Services.Events.SystemSensors>(), down,
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<RepositoryOptions>>());
        var problem = await own2.StateAsync(db, default);
        Assert.AreEqual(PNMTStatusCodes.REPOSITORY_SERVICE_PROBLEM, problem.Code);
        StringAssert.Contains(problem.Message, "hasn't answered");

        var full = new RepositoryStatus();
        full.Read(new GitStorage(100L * 1024 * 1024, 10L << 30, []), Clock.UtcNow);
        var own3 = new RepositorySensor(app.Services.GetRequiredService<IDbContextFactory<PnmtdDbContext>>(),
            app.Services.GetRequiredService<PNMTD.Services.Events.SystemSensors>(), full,
            app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<RepositoryOptions>>());
        var low = await own3.StateAsync(db, default);
        Assert.AreEqual(PNMTStatusCodes.REPOSITORY_SERVICE_PROBLEM, low.Code);
        StringAssert.Contains(low.Message, "Repositories__MinFreeMb");
        Assert.IsNotNull(sensor);
    }

    [TestMethod]
    public async Task RepositoriesAreDueByTheirIntervalAndOnlyWhenTheyFetchByThemselves()
    {
        var now = Clock.UtcNow;
        await using var db = app.NewDb();
        var due = Repository("Due", r => { r.LastFetchAt = now.AddMinutes(-16); r.FetchMinutes = 15; });
        var notYet = Repository("Not yet", r => { r.LastFetchAt = now.AddMinutes(-10); r.FetchMinutes = 15; });
        var never = Repository("Never", r => { r.LastFetchAt = null; r.State = RepositoryState.Ready; });
        var manual = Repository("Manual", r => { r.LastFetchAt = null; r.AutoFetch = false; });
        var untested = Repository("Untested", r => { r.LastFetchAt = null; r.State = RepositoryState.NotTested; r.Branch = null; });
        var retry = Repository("Retry", r => { r.LastFetchAt = now.AddMinutes(-61); r.FetchMinutes = 1440; r.Failures = 1; r.State = RepositoryState.Failing; });
        var daily = Repository("Daily", r => { r.LastFetchAt = now.AddMinutes(-61); r.FetchMinutes = 1440; });
        db.Repositories.AddRange(due, notYet, never, manual, untested, retry, daily);
        await db.SaveChangesAsync();
        var ids = await RepositoryFetchTask.DueAsync(db, now, default);
        CollectionAssert.AreEquivalent(new[] { due.Id, never.Id, retry.Id }, ids.ToArray());
    }
}
