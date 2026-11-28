using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Tasks;

namespace PNMTD.Tests.Api.V1;

/// <summary>
/// The Warning state through the API (docs/fix-run1-plan.md §3, §13 step 1): the states and counts, the events' kind and filter, the
/// frozen sensor API's <c>/read</c>, the rules' <i>Warnings</i> switch with the messages it sends, and the warnings no rule sends.
/// </summary>
[TestClass]
public sealed class WarningTests
{
    private static readonly DebugTests.FakePushover pushover = new();
    private static TestApp app = null!;
    private static HttpClient user = null!;
    private static HostDetail host = null!;

    private const string WithoutKey = "wQiRzpo4DXghDmr9QzzfQu27cmVRs1";
    private const string WithKey = "wQiRzpo4DXghDmr9QzzfQu27cmVRs2";

    [ClassInitialize]
    public static async Task Start(TestContext _)
    {
        var settings = new Dictionary<string, string?>(DebugTests.Settings) { ["Development:DoNotSendNotifications"] = "false" };
        app = new TestApp(settings: settings, services: s => pushover.Install(s));
        user = app.Client(Roles.User);
        host = await V1.CreateHostAsync(user);
    }

    [ClassCleanup]
    public static async Task Stop()
    {
        await using (var db = app.NewDb())
        {
            await db.NotificationRules.Where(r => r.Name.StartsWith("warnings-")).ExecuteDeleteAsync();
        }
        await user.DeleteAsync($"/api/v1/hosts/{host.Id}");
        app.Dispose();
    }

    [TestMethod]
    public async Task AWarningShowsAsWarningEverywhereAndCountsAsUp()
    {
        var own = await V1.CreateHostAsync(user);
        try
        {
            var warning = await V1.CreateSensorAsync(user, own.Id);
            var fine = await V1.CreateSensorAsync(user, own.Id);
            V1.AddEvents(app, warning.Id, (Clock.UtcNow.AddMinutes(-30), 200, "fine"), (Clock.UtcNow.AddMinutes(-20), 500, "broken"),
                (Clock.UtcNow.AddMinutes(-10), 954, "a look"));
            V1.AddEvents(app, fine.Id, (Clock.UtcNow.AddMinutes(-10), 200, "fine"));

            var detail = await (await user.GetAsync($"/api/v1/sensors/{warning.Id}")).ReadAsync<SensorDetail>();
            Assert.AreEqual(SensorState.Warning, detail.State);
            Assert.IsNotNull(detail.FailingSince, "not OK since");
            var hostDetail = await (await user.GetAsync($"/api/v1/hosts/{own.Id}")).ReadAsync<HostDetail>();
            Assert.AreEqual(HostState.Warning, hostDetail.State);
            Assert.AreEqual((1, 1, 0, 2), (hostDetail.SensorCounts.Ok, hostDetail.SensorCounts.Warning, hostDetail.SensorCounts.Failing, hostDetail.SensorCounts.Total));
            var hosts = await (await user.GetAsync($"/api/v1/hosts?state=Warning&search={own.Name}")).ReadAsync<Paged<HostListItem>>();
            CollectionAssert.AreEqual(new[] { own.Id }, hosts.Items.Select(h => h.Id).ToArray());

            var events = await (await user.GetAsync($"/api/v1/sensors/{warning.Id}/events")).ReadAsync<Paged<EventItem>>();
            CollectionAssert.AreEqual(new[] { CodeKind.Warning, CodeKind.Failure, CodeKind.Success }, events.Items.Select(e => e.Kind).ToArray());
            Assert.IsFalse(events.Items[0].Success);
            var warnings = await (await user.GetAsync($"/api/v1/sensors/{warning.Id}/events?status=warning")).ReadAsync<Paged<EventItem>>();
            CollectionAssert.AreEqual(new[] { 954 }, warnings.Items.Select(e => e.Code).ToArray());
            var failed = await (await user.GetAsync($"/api/v1/sensors/{warning.Id}/events?status=failed")).ReadAsync<Paged<EventItem>>();
            CollectionAssert.AreEqual(new[] { 500 }, failed.Items.Select(e => e.Code).ToArray(), "failed: the failures only");

            var changes = await (await user.GetAsync($"/api/v1/events/state-changes?sensorId={warning.Id}")).ReadAsync<List<StateChange>>();
            CollectionAssert.AreEqual(new[] { CodeKind.Warning, CodeKind.Failure }, changes.Select(c => c.Kind).ToArray(), "Failure → Warning is a change");

            app.ClearDashboardCache();
            var dashboard = await (await user.GetAsync("/api/v1/dashboard")).ReadAsync<Dashboard>();
            var problem = dashboard.Problems.Single(p => p.Id == own.Id);
            Assert.AreEqual(SensorState.Warning, problem.Sensors.Single().State);
            Assert.IsTrue(dashboard.Summary.Sensors.Warning >= 1 && dashboard.Summary.Hosts.Warning >= 1);
            var row = dashboard.Hosts.Single(h => h.Id == own.Id);
            Assert.AreEqual((HostState.Warning, 1, 0), (row.State, row.WarningCount, row.FailingCount));

            // The frozen sensor API (§3.2): lastEventSuccess stays a bool, false for a warning.
            var read = await app.Client().GetStringAsync($"/read/{warning.Integration!.ReadToken}/json");
            Assert.AreEqual("""{"lastEventSuccess":false,"lastEventMessage":"a look"}""", read);
        }
        finally
        {
            await user.DeleteAsync($"/api/v1/hosts/{own.Id}");
        }
    }

    [TestMethod]
    public async Task TheCatalogTellsTheKind()
    {
        var codes = await (await user.GetAsync("/api/v1/system/status-codes")).ReadAsync<List<StatusCodeInfo>>();
        Assert.AreEqual(CodeKind.Success, codes.Single(c => c.Code == PNMTStatusCodes.ACKNOWLEDGED).Kind);
        Assert.AreEqual(CodeKind.Failure, codes.Single(c => c.Code == PNMTStatusCodes.ERROR).Kind);
        Assert.IsTrue(codes.All(c => c.Success == (c.Kind == CodeKind.Success)), "Success and Kind agree");
    }

    /// <summary>docs/fix-run1-plan.md §3.5: the upgrade's notice comes once, with the migration that adds the rules' switch.</summary>
    [TestMethod]
    public async Task TheUpgradeNoticeCountsTheSensorsThatWarned()
    {
        var sensor = await V1.CreateSensorAsync(user, host.Id);
        await using var db = app.NewDb();
        var before = PNMTD.Data.WarningsUpgrade.Count(db);
        V1.AddEvents(app, sensor.Id, (Clock.UtcNow.AddDays(-30), 954, "a look"), (Clock.UtcNow.AddDays(-20), 999, "another"));

        Assert.IsFalse(PNMTD.Data.WarningsUpgrade.Pending(db), "migrated: nothing to tell any more");
        Assert.AreEqual(before + 1, PNMTD.Data.WarningsUpgrade.Count(db), "a sensor once, however many warnings");
    }

    private static async Task<NotificationRuleDetail> RuleAsync(string key, bool warnings, Guid sensorId)
    {
        using var response = await user.PostJsonAsync("/api/v1/notification-rules", new
        {
            name = V1.Unique("warnings-rule"), recipient = $"pushover://{key}", type = NotificationRuleType.ONLY_FAILURES_ON_CHANGE_AND_BACK_TO_OK,
            enabled = true, warnings,
        });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
        var rule = await response.ReadAsync<NotificationRuleDetail>();
        Assert.AreEqual(warnings, rule.Warnings);
        Assert.AreEqual(HttpStatusCode.NoContent, (await user.PutAsync($"/api/v1/notification-rules/{rule.Id}/sensors/{sensorId}", null)).StatusCode);
        return rule;
    }

    private static List<string> Titles(string key) =>
        pushover.Sent.Where(m => m.GetProperty("user").GetString() == key).Select(m => m.GetProperty("title").GetString()!).ToList();

    /// <summary>
    /// docs/fix-run1-plan.md §3.3.1, one event at a time as the task meets them: without <i>Warnings</i> a warning is OK (Failure → Warning
    /// is <i>Resolved</i>, no other warning is sent); with it a warning alerts as <i>Warning</i>.
    /// </summary>
    [TestMethod]
    public async Task OnlyARuleWithWarningsSendsThem()
    {
        var sensor = await V1.CreateSensorAsync(user, host.Id);
        var without = await RuleAsync(WithoutKey, false, sensor.Id);
        var with = await RuleAsync(WithKey, true, sensor.Id);
        var start = Clock.UtcNow.AddMinutes(-5);
        var step = 0;
        foreach (var code in new[] { 200, 954, 454, 955, 200 })
        {
            V1.AddEvents(app, sensor.Id, (start.AddSeconds(30 * step++), code, $"code {code}"));
            ActivatorUtilities.CreateInstance<NotificationTask>(app.Services).RunOnce();
        }

        var name = sensor.Name;
        CollectionAssert.AreEqual(new[] { $"Alert ({name})", $"Resolved ({name})" }, Titles(WithoutKey), "without Warnings");
        CollectionAssert.AreEqual(new[] { $"Warning ({name})", $"Alert ({name})", $"Warning ({name})", $"Resolved ({name})" }, Titles(WithKey), "with Warnings");

        // The switch is the rule's, as its other fields: a change keeps it only when sent.
        using var change = await user.PutJsonAsync($"/api/v1/notification-rules/{with.Id}", new
        {
            name = V1.Unique("warnings-rule"), recipient = $"pushover://{WithKey}", type = NotificationRuleType.ALWAYS, enabled = true,
        });
        Assert.IsFalse((await change.ReadAsync<NotificationRuleDetail>()).Warnings);
        Assert.IsFalse((await (await user.GetAsync($"/api/v1/notification-rules/{without.Id}")).ReadAsync<NotificationRuleDetail>()).Warnings);
    }

    /// <summary>docs/fix-run1-plan.md §3.3.1, §3.5: the Notification manager lists the sensors that warn, or did in 90 days, and whose warnings no rule sends.</summary>
    [TestMethod]
    public async Task TheManagerListsTheWarningsNoRuleSends()
    {
        var unsent = await V1.CreateSensorAsync(user, host.Id);
        var earlier = await V1.CreateSensorAsync(user, host.Id);
        var sent = await V1.CreateSensorAsync(user, host.Id);
        var quiet = await V1.CreateSensorAsync(user, host.Id);
        V1.AddEvents(app, unsent.Id, (Clock.UtcNow.AddMinutes(-40), 954, "a look"));
        V1.AddEvents(app, earlier.Id, (Clock.UtcNow.AddDays(-10), 960, "a look"), (Clock.UtcNow.AddDays(-9), 200, "fine"));
        V1.AddEvents(app, sent.Id, (Clock.UtcNow.AddMinutes(-40), 954, "a look"));
        V1.AddEvents(app, quiet.Id, (Clock.UtcNow.AddMinutes(-40), 500, "broken"));
        await RuleAsync("wQiRzpo4DXghDmr9QzzfQu27cmVRs3", false, unsent.Id);
        await RuleAsync("wQiRzpo4DXghDmr9QzzfQu27cmVRs4", true, sent.Id);

        var coverage = await (await user.GetAsync("/api/v1/notifications/coverage")).ReadAsync<NotificationCoverage>();
        var listed = coverage.WarningsUnsent!.Select(r => r.SensorId).ToHashSet();

        Assert.IsTrue(listed.Contains(unsent.Id), "covered, but by a rule without Warnings");
        Assert.IsTrue(listed.Contains(earlier.Id), "warned 10 days ago, covered by nothing");
        Assert.IsFalse(listed.Contains(sent.Id), "a rule with Warnings sends them");
        Assert.IsFalse(listed.Contains(quiet.Id), "never warned");
        Assert.AreEqual(SensorState.Warning, coverage.WarningsUnsent!.Single(r => r.SensorId == unsent.Id).State);
        Assert.IsTrue(coverage.WarningsUnsentCount >= 2);
    }
}
