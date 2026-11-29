using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PNMTD.Lib.Helper;
using PNMTD.Tests.Auth;
using PNMTD.Tests.Mcp;

namespace PNMTD.Tests.Checklists;

/// <summary>
/// The checklist writes over MCP with real tokens (docs/checklists-plan.md §9, §10.2), through the services the pages use: each in the audit
/// log as MCP with its own event, the services' detail and the checklist as its target, the read-only token offered the reads only.
/// </summary>
[TestClass]
public sealed class McpChecklistsTests
{
    private static TestApp app = null!;

    [ClassInitialize]
    public static void Start(TestContext _) =>
        app = new TestApp(testSignIn: false, new Dictionary<string, string?> { ["Mcp:Enabled"] = "true", ["Development:DoNotSendNotifications"] = "true" });

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    /// <summary>A fake clock, which enrolling 2FA steps on, from a whole second now.</summary>
    [TestInitialize]
    public void Freeze()
    {
        var now = DateTime.UtcNow;
        Clock.Provider = new FakeTimeProvider(new DateTimeOffset(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero));
    }

    [TestCleanup]
    public void Thaw() => Clock.Provider = TimeProvider.System;

    private static async Task<JsonElement> OkAsync(McpClient client, string tool, object args)
    {
        var dictionary = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!;
        var result = await client.CallToolAsync(tool, dictionary);
        Assert.IsFalse(result.IsError ?? false, $"{tool}: {((TextContentBlock)result.Content[0]).Text}");
        return McpServerTests.Json(result);
    }

    [TestMethod]
    public async Task EachWriteIsInTheAuditAsMcpAndTheReadOnlyTokenOnlyReads()
    {
        var (userId, _, _, browser) = await McpServerTests.PersonAsync(app, Roles.Admin);
        await TwoFactorLoginTests.EnrollAsync(browser);
        var write = await McpServerTests.TurnOnAsync(browser, "write");
        var read = await McpServerTests.TurnOnAsync(browser, "read");
        await using var client = await McpServerTests.ClientAsync(app, write.Value!);
        await using var reader = await McpServerTests.ClientAsync(app, read.Value!);

        var readable = (await reader.ListToolsAsync()).Select(t => t.Name).ToList();
        CollectionAssert.IsSubsetOf(new[] { "checklists_list", "checklist_get", "checklists_today", "checklist_runs_list", "checklist_run_get", "checklist_log" }, readable);
        Assert.IsFalse(readable.Any(n => n is "checklist_create" or "checklist_update" or "checklist_link" or "checklist_assignment_set"), "the read-only token reads");
        var writable = (await client.ListToolsAsync()).ToDictionary(t => t.Name);
        Assert.IsTrue(writable["checklist_assignment_remove"].ProtocolTool.Annotations?.DestructiveHint == true, "removing asks the person first");

        var name = $"MCP checklist {Guid.NewGuid():N}"[..30];
        var created = await OkAsync(client, "checklist_create", new
        {
            name, sections = new[] { new { title = "Room", items = new object[] { new { text = "Doors closed" }, new { text = "Temperature", kind = "Value", unit = "°C", min = 18, max = 26 } } } },
        });
        var id = created.GetProperty("id").GetGuid();
        StringAssert.EndsWith(created.GetProperty("url").GetString(), $"/pnmt-admin/operations/checklists/{id}");
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        await OkAsync(client, "checklist_update", new
        {
            id, baseRevision = 1, sections = new[] { new { key = "s1", title = "Room", items = new object[] { new { key = "i1", text = "All doors closed" } } } },
        });
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        var host = await OkAsync(client, "host_create", new { name = "mcp-cl-" + Guid.NewGuid().ToString("N")[..8] });
        await OkAsync(client, "checklist_link", new { id, hostId = host.GetProperty("id").GetGuid() });
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        var morning = await OkAsync(client, "checklist_assignment_set", new { checklistId = id, name = "Morning", assignedTo = "DayResponsible", schedule = new { kind = "WorkdayStart" } });
        var assignment = morning.GetProperty("assignmentId").GetGuid();
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        await OkAsync(client, "checklist_assignment_set", new { checklistId = id, assignmentId = assignment, dueAfterMinutes = 45 });
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        await OkAsync(client, "checklist_assignment_remove", new { checklistId = id, assignmentId = assignment });
        Clock.Provider = new FakeTimeProvider(Clock.UtcNow.AddSeconds(1));
        await OkAsync(client, "checklist_unlink", new { id, hostId = host.GetProperty("id").GetGuid() });

        await using var db = app.NewDb();
        var entries = await db.AuditLog.AsNoTracking().Where(l => l.Subjects.Contains(id)).OrderBy(l => l.CreatedAt).ToListAsync();
        CollectionAssert.AreEqual(new[]
        {
            AuditEvents.ChecklistCreated, AuditEvents.ChecklistChanged, AuditEvents.ChecklistLinked, AuditEvents.ChecklistAssignmentCreated,
            AuditEvents.ChecklistAssignmentChanged, AuditEvents.ChecklistAssignmentRemoved, AuditEvents.ChecklistUnlinked,
        }, entries.Select(e => e.EventType).ToArray());
        Assert.IsTrue(entries.All(e => e.Actor == AuditActor.Mcp && e.UserId == userId && e.Category == AuditCategory.Checklists && e.TargetType == AuditTargets.Checklist),
            string.Join("; ", entries.Select(e => $"{e.EventType} {e.Actor} {e.TargetType}")));
        StringAssert.Contains(entries[0].Detail, "revision 1, 1 section, 2 items");
        StringAssert.Contains(entries[1].Detail, "revision 2: ");
        StringAssert.Contains(entries[1].Detail, "1 item removed");
        StringAssert.Contains(entries[1].Detail, "1 item reworded");
        StringAssert.Contains(entries[2].Detail, "linked host mcp-cl-");
        StringAssert.Contains(entries[4].Changes, "45", "the assignment's changed fields");
        StringAssert.Contains(entries[5].Detail, "assignment Morning removed");
    }
}
