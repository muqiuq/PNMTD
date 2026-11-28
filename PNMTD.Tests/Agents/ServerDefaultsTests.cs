using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Alarms;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Agent;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Agents;

/// <summary>
/// <i>Admin → Servers → Defaults</i> (docs/fix-run1-plan.md §5.7, §13 step 3): a join copies its platform's defaults, which later
/// changes don't touch; <i>Apply</i> changes only the chosen panels and servers, and its preview lists exactly what it does. Servers:
/// Manage. The defaults are the run's, shared: what a test changes it puts back.
/// </summary>
[TestClass]
public sealed class ServerDefaultsTests
{
    private static TestApp app = null!;
    private static HttpClient admin = null!;
    private static Guid hostId;

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        app = new TestApp(settings: new Dictionary<string, string?>
        {
            ["Agents:JoinRateLimitPerMinute"] = "1000",
            ["Agents:AgentDownloadBaseUrl"] = "http://127.0.0.1:9/releases/download",
        });
        admin = app.Client(Roles.Admin);
        hostId = await AgentHarness.CreateHostAsync(admin, "defaults-tests");
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await db.Hosts.Where(h => h.Id == hostId).ExecuteUpdateAsync(u => u.SetProperty(h => h.Enabled, false));
        }
        app.Dispose();
    }

    private static Task<ServerAlarmTests.Server> JoinAsync(string name, AgentPlatform platform = AgentPlatform.Windows) =>
        ServerAlarmTests.JoinAsync(app, admin, hostId, $"{name}-{Guid.NewGuid():N}"[..20], platform);

    private static async Task<ServerAlarmSettings> SettingsOfAsync(Guid sensor) =>
        await (await app.Client(Roles.Viewer).GetAsync($"/api/v1/agents/servers/{sensor}/settings")).ReadAsync<ServerAlarmSettings>();

    private static async Task<IReadOnlyList<AgentSettingDefaults>> DefaultsAsync() =>
        await (await admin.GetAsync("/api/v1/agents/defaults")).ReadAsync<List<AgentSettingDefaults>>();

    private static Task<HttpResponseMessage> SaveAsync(AgentPlatform platform, AgentSettingDefaultsRequest request) => admin.PutJsonAsync($"/api/v1/agents/defaults/{platform}", request);

    [TestMethod]
    public async Task AJoinCopiesItsPlatformsDefaults()
    {
        Assert.AreEqual(HttpStatusCode.Forbidden, (await app.Client(Roles.User).GetAsync("/api/v1/agents/defaults")).StatusCode, "Servers: Manage");
        var original = (await DefaultsAsync()).Single(d => d.Platform == AgentPlatform.Linux);
        Assert.IsTrue((await DefaultsAsync()).Single(d => d.Platform == AgentPlatform.Windows).Alarms.Same(ServerAlarmSettings.Defaults), "the migration's, §5.3");
        var chosen = new ServerAlarmSettings
        {
            FailedLogins = AlarmLevel.Failure,
            CriticalEntries = AlarmLevel.Warning,
            Logins = new LoginAlarmSettings { Level = AlarmLevel.Warning, ExceptAccounts = ["backup"], ExceptNetworks = ["10.8.0.0/16"] },
        };
        try
        {
            (await SaveAsync(AgentPlatform.Linux, new AgentSettingDefaultsRequest(chosen, OsUpdatesEnabled: false, HighRiskEvents: false))).EnsureSuccessStatusCode();
            var linux = await JoinAsync("web-defaults", AgentPlatform.Linux);
            Assert.IsTrue((await SettingsOfAsync(linux.Id)).Same(chosen), JsonSerializer.Serialize(await SettingsOfAsync(linux.Id)));
            await using (var db = app.NewDb())
            {
                var row = await db.Agents.AsNoTracking().SingleAsync(a => a.SensorId == linux.Id);
                Assert.AreEqual((false, false, true), (row.OsUpdatesEnabled, row.HighRiskEvents, row.UpdateFailedEvents));
            }

            // Copied: a later change of the defaults leaves the server's own.
            (await SaveAsync(AgentPlatform.Linux, new AgentSettingDefaultsRequest(chosen with { FailedLogins = AlarmLevel.Off }))).EnsureSuccessStatusCode();
            Assert.AreEqual(AlarmLevel.Failure, (await SettingsOfAsync(linux.Id)).FailedLogins);
            var windows = await JoinAsync("SRV-DEFAULTS");
            Assert.IsTrue((await SettingsOfAsync(windows.Id)).Same(ServerAlarmSettings.Defaults), "the other platform's");
            Assert.AreEqual(HttpStatusCode.BadRequest, (await SaveAsync(AgentPlatform.Linux, new AgentSettingDefaultsRequest(chosen with { FailedLoginThreshold = 1 }))).StatusCode);
        }
        finally
        {
            (await SaveAsync(AgentPlatform.Linux, new AgentSettingDefaultsRequest(original.Alarms, original.OsUpdatesEnabled, original.HighRiskEvents,
                original.UpdateFailedEvents))).EnsureSuccessStatusCode();
        }
    }

    [TestMethod]
    public async Task ApplyChangesOnlyTheChosenPanelsAndServersAsItsPreviewSays()
    {
        var a = await JoinAsync("SRV-APPLY-A");
        var b = await JoinAsync("SRV-APPLY-B");
        var c = await JoinAsync("SRV-APPLY-C");
        var user = app.Client(Roles.User);
        var own = new ServerAlarmSettings { FailedLogins = AlarmLevel.Failure, Logins = new LoginAlarmSettings { Level = AlarmLevel.Warning } };
        (await user.PutJsonAsync($"/api/v1/agents/servers/{a.Id}/settings", own)).EnsureSuccessStatusCode();
        (await user.PutJsonAsync($"/api/v1/agents/servers/{c.Id}/settings", own)).EnsureSuccessStatusCode();
        var request = new AgentDefaultsApplyRequest([DefaultsPanel.Conditions], DefaultsScope.Selection, SensorIds: [a.Id, b.Id]);

        var preview = await (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/preview", request)).ReadAsync<AgentDefaultsPreview>();
        Assert.AreEqual(2, preview.Servers);
        Assert.IsFalse(preview.Applied);
        var change = preview.Changes.Single();
        Assert.AreEqual(a.Id, change.SensorId);
        CollectionAssert.AreEqual(new[] { "Bursts of failed logins: Failure → Warning" }, change.Changes.ToList(), "the conditions only, not the logins");
        Assert.AreEqual(AlarmLevel.Failure, (await SettingsOfAsync(a.Id)).FailedLogins, "a preview changes nothing");

        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/apply", request)).StatusCode, "confirmed");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await user.PostJsonAsync("/api/v1/agents/defaults/Windows/apply", request with { Confirmed = true })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/preview",
            request with { Panels = [DefaultsPanel.OsUpdates] })).StatusCode, "Windows has no OS updates panel");
        var applied = await (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/apply", request with { Confirmed = true })).ReadAsync<AgentDefaultsPreview>();
        Assert.IsTrue(applied.Applied);
        Assert.AreEqual(JsonSerializer.Serialize(preview.Changes), JsonSerializer.Serialize(applied.Changes), "it did what the preview said");

        var after = await SettingsOfAsync(a.Id);
        Assert.AreEqual((AlarmLevel.Warning, AlarmLevel.Warning), (after.FailedLogins, after.Logins.Level), "the conditions applied, the logins kept");
        Assert.AreEqual(AlarmLevel.Failure, (await SettingsOfAsync(c.Id)).FailedLogins, "not chosen");
        Assert.AreEqual(0, (await (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/preview", request)).ReadAsync<AgentDefaultsPreview>()).Changes.Count);

        var logins = await (await admin.PostJsonAsync("/api/v1/agents/defaults/Windows/apply",
            new AgentDefaultsApplyRequest([DefaultsPanel.Logins], DefaultsScope.Selection, SensorIds: [a.Id, c.Id], Confirmed: true))).ReadAsync<AgentDefaultsPreview>();
        CollectionAssert.AreEquivalent(new[] { a.Id, c.Id }, logins.Changes.Select(x => x.SensorId).ToList());
        Assert.AreEqual(AlarmLevel.Off, (await SettingsOfAsync(c.Id)).Logins.Level);
        Assert.AreEqual(AlarmLevel.Failure, (await SettingsOfAsync(c.Id)).FailedLogins, "its conditions stay");

        await using var db = app.NewDb();
        var entries = await db.AuditLog.AsNoTracking().Where(e => e.EventType == AuditEvents.ServerDefaultsApplied && e.Outcome == AuditOutcome.Succeeded)
            .OrderByDescending(e => e.CreatedAt).Take(5).Select(e => e.Detail).ToListAsync();
        Assert.IsTrue(entries.Any(d => d != null && d.StartsWith("Windows servers' defaults (conditions) applied to 1 of 2 servers", StringComparison.Ordinal)), string.Join("\n", entries));
    }
}
