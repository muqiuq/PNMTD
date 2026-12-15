using System.Net;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;

namespace PNMTD.Tests.Auth;

/// <summary>
/// The design of the admin UI on the user (docs/user-designs-plan.md §5, §7.3), with the real cookie scheme: saved with
/// <c>PUT /account/design</c>, returned by the sign-in and <c>/auth/me</c>, Default as null, unknown ids refused, the own row only.
/// </summary>
[TestClass]
public sealed class UserDesignTests
{
    private static TestApp app = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => app = new TestApp(testSignIn: false);

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    private static async Task<(Guid Id, Browser Browser, string Name, string Password)> SignedInAsync()
    {
        var name = $"d{Guid.NewGuid():N}"[..20];
        var password = $"pw-{Guid.NewGuid():N}";
        await using (var db = app.NewDb())
        {
            var (user, _) = await new UserAccounts(db).CreateAsync(name, null, false, Roles.GroupIds(Roles.Viewer), password, AuditContext.Cli);
            var browser = new Browser(app);
            var login = await browser.LoginAsync(name, password);
            Assert.AreEqual("done", login.Next);
            Assert.IsNull(login.User!.DesignId, "a new user has Default");
            return (user.Id, browser, name, password);
        }
    }

    private static async Task<string?> MeAsync(Browser browser)
    {
        using var me = await browser.GetAsync("/api/v1/auth/me");
        Assert.AreEqual(HttpStatusCode.OK, me.StatusCode);
        return (await me.ReadAsync<MeResponse>()).User.DesignId;
    }

    private static async Task<HttpResponseMessage> SaveAsync(Browser browser, string? designId) =>
        await browser.SendAsync(HttpMethod.Put, "/api/v1/account/design", new AccountDesignRequest(designId));

    [TestMethod]
    public async Task A_design_is_saved_on_the_own_account_and_comes_with_the_session()
    {
        var (id, browser, name, password) = await SignedInAsync();
        var (otherId, other, _, _) = await SignedInAsync();

        using (var saved = await SaveAsync(browser, "suse"))
        {
            Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
            Assert.AreEqual("suse", (await saved.ReadAsync<AccountDesignItem>()).DesignId);
        }
        Assert.AreEqual("suse", await MeAsync(browser));
        Assert.IsNull(await MeAsync(other), "another user keeps Default");
        var again = await new Browser(app).LoginAsync(name, password);
        Assert.AreEqual("suse", again.User!.DesignId, "another browser signs in with it");
        Assert.AreEqual("suse", await MeAsync(browser), "the session goes on");

        using (var reset = await SaveAsync(browser, "default"))
        {
            Assert.IsNull((await reset.ReadAsync<AccountDesignItem>()).DesignId);
        }
        Assert.IsNull(await MeAsync(browser));
        using (var terminal = await SaveAsync(browser, "terminal"))
        {
            Assert.AreEqual(HttpStatusCode.OK, terminal.StatusCode);
        }
        using (var none = await SaveAsync(browser, null))
        {
            Assert.IsNull((await none.ReadAsync<AccountDesignItem>()).DesignId, "null is Default too");
        }

        await using var db = app.NewDb();
        Assert.IsNull(await db.Users.Where(u => u.Id == otherId).Select(u => u.DesignId).SingleAsync());
        Assert.IsTrue(await db.AuditLog.AnyAsync(l => l.EventType == "DesignChanged" && l.UserId == id));
    }

    [TestMethod]
    public async Task An_unknown_design_is_refused_and_a_stored_one_no_longer_known_is_returned_as_it_is()
    {
        var (id, browser, _, _) = await SignedInAsync();
        await SaveAsync(browser, "win95");
        using (var bad = await SaveAsync(browser, "no-such-design"))
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.IsTrue((await bad.ProblemAsync()).GetProperty("errors").TryGetProperty("designId", out _));
        }
        Assert.AreEqual("win95", await MeAsync(browser), "unchanged");

        // A design of a later version, or one taken out: the server keeps it, the UI shows Default.
        await using (var db = app.NewDb())
        {
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DesignId, "retired-design"));
        }
        Assert.AreEqual("retired-design", await MeAsync(browser));
    }

    [TestMethod]
    public async Task Saving_needs_the_request_token()
    {
        var (_, browser, _, _) = await SignedInAsync();
        browser.SendCsrfToken = false;
        using var without = await SaveAsync(browser, "suse");
        Assert.AreEqual(HttpStatusCode.Forbidden, without.StatusCode);
        browser.SendCsrfToken = true;
        Assert.IsNull(await MeAsync(browser));
    }

    [TestMethod]
    public void Default_and_the_designs_normalise()
    {
        Assert.IsNull(UserDesigns.Normalize(null, out var known));
        Assert.IsTrue(known);
        Assert.IsNull(UserDesigns.Normalize(" default ", out known));
        Assert.IsTrue(known);
        Assert.AreEqual("amiga", UserDesigns.Normalize("amiga", out known));
        Assert.IsTrue(known);
        Assert.IsNull(UserDesigns.Normalize("Amiga", out known));
        Assert.IsFalse(known);
        Assert.HasCount(20, UserDesigns.Ids);
    }

    /// <summary>§5: the server validates against the same designs as the UI draws (src/design/catalogue.ts, which designs.ts re-exports).</summary>
    [TestMethod]
    public void The_server_knows_the_UIs_designs()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PNMTD.slnx")))
        {
            root = root.Parent;
        }
        var registry = File.ReadAllText(Path.Combine(root!.FullName, "PNMTD.WebUI", "src", "design", "catalogue.ts"));
        var list = registry[registry.IndexOf("export const designs", StringComparison.Ordinal)..];
        var ids = System.Text.RegularExpressions.Regex.Matches(list, @"^\s+id: '([a-z0-9-]+)'", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToArray();
        CollectionAssert.AreEqual(UserDesigns.Ids.ToArray(), ids);
    }
}
