using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PNMTD.Cli;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Cli;

/// <summary>
/// `pnmtd dev seed` (§6.2): the browser tests and the dashboard's acceptance targets (§5.5) rely on its
/// shape: 50 hosts (and pve-01), 300 sensors (and the servers with an agent), exactly 6 sensors failing now in 3 hosts, 3 warning
/// with open alarms, and an empty database only.
/// </summary>
[TestClass]
public sealed class DevSeedTests
{
    [TestMethod]
    public async Task TheSeedFillsAnEmptyDatabaseOnceWithSixFailingSensorsInThreeHosts()
    {
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
        await using var db = TestDatabases.Fresh("pnmtd_seed_cli_test");
        var connection = TestDatabases.ConnectionString("pnmtd_seed_cli_test");

        // With Redmine and the fake Zabbix (docs/audit-redmine-zabbix-plan.md §11, F): their links and sensor too.
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Redmine:Url"] = "http://fakes:7390/redmine", ["Redmine:ApiKey"] = PNMTD.Dev.FakeRedmine.Key, ["Redmine:Projects"] = "it-support network",
                ["Zabbix:Url"] = "http://fakes:7390/zabbix", ["Zabbix:ApiToken"] = PNMTD.Dev.FakeZabbix.Token,
            }).Build();
        Assert.AreEqual(0, DevSeedCommand.Run(["seed"], () => Data.PnmtdDbContext.Create(connection), NullLogger.Instance, configuration));

        // 50, and pve-01 for its Proxmox VE server (docs/linux-sensor-plan.md §12).
        Assert.AreEqual(51, await db.Hosts.CountAsync());
        // 300; two Windows servers with their diagnostics sensors (docs/windows-sensor-plan.md §11); two Linux servers, and web-01's
        // diagnostics sensor (docs/linux-sensor-plan.md §12).
        Assert.AreEqual(320, await db.Sensors.CountAsync(), "and nas-01's Zabbix sensor, seven SSL certificate sensors, and five advanced sensors");
        Assert.AreEqual(long.Parse(new PNMTD.Dev.FakeZabbix().HostId("nas01")), (await db.ZabbixSensors.SingleAsync()).ZabbixHostId);
        // SSL certificates (docs/ssl-certificate-plan.md §9): every state, the failing ones ignored, a private CA, a change waiting.
        Assert.AreEqual(7, await db.CertificateSensors.CountAsync());
        Assert.AreEqual("PNMT demo root", (await db.CertificateAuthorities.SingleAsync()).Name);
        CollectionAssert.AreEquivalent(new[] { 285, 285, 285, 485, 486, 487, 489 },
            await db.CertificateSensors.Select(c => c.LastCode!.Value).ToListAsync());
        Assert.IsTrue(await db.Sensors.Where(s => s.Type == Lib.Models.Enum.SensorType.SSL_CERTIFICATE && s.Ignore).CountAsync() == 4, "the four failing ones");
        Assert.IsTrue(await db.CertificateSensors.AnyAsync(c => c.CurrentVersionId != c.AcceptedVersionId), "vpn's change waits");
        // Advanced sensors (docs/advanced-sensor-plan.md §11): OK, warning, failing, names people, stale; the failing ones ignored.
        CollectionAssert.AreEquivalent(new[] { 295, 295, 296, 460, 495 }, await db.AdvancedSensors.Select(a => a.LastCode!.Value).ToListAsync());
        Assert.AreEqual(2, await db.Sensors.CountAsync(s => s.Type == Lib.Models.Enum.SensorType.ADVANCED && s.Ignore), "the failing ones");
        Assert.IsTrue(await db.AdvancedSensors.AnyAsync(a => a.NamesPeople));
        Assert.IsTrue(await db.AdvancedSamples.CountAsync() > 2_000, "a week of charted values");
        Assert.IsFalse(await db.AdvancedReports.AnyAsync(r => r.EvaluatedAt == null), "judged as the evaluator would");
        Assert.AreEqual(5, await db.RedmineLinks.CountAsync(), "a sensor, three hosts and a page");
        Assert.AreEqual(5, await db.RedmineIssues.CountAsync(), "with PNMT's copy");
        Assert.IsTrue(await db.RedmineLinks.AnyAsync(l => l.IssueId == 9 && db.Sensors.Any(x => x.Id == l.SensorId && x.Name == "disk /")),
            "a failing sensor's ticket: its chip on the dashboard");
        Assert.AreEqual(global::PNMTD.Audit.AuditCatalog.All.Select(e => e.Category).Distinct().Count(), await db.AuditLog.Select(e => e.Category).Distinct().CountAsync(),
            "an audit entry of every category");
        Assert.IsTrue(await db.AuditLog.AnyAsync(e => e.Outcome == global::PNMTD.Audit.AuditOutcome.Denied));
        Assert.AreEqual(4, await db.Agents.CountAsync());
        // docs/connectors-plan.md §15: two connectors, two callers (one from anywhere), calls of each kind, one queued behind a running one.
        Assert.AreEqual(2, await db.Connectors.CountAsync());
        Assert.AreEqual(2, await db.ConnectorCallers.CountAsync());
        Assert.IsTrue(await db.ConnectorCalls.AnyAsync(c => c.State == Models.Db.ConnectorCallState.Queued && c.WaitingFor == "turn"));
        Assert.IsTrue(await db.ConnectorCalls.AnyAsync(c => c.State == Models.Db.ConnectorCallState.Running && c.RunId != null));
        Assert.IsTrue(await db.AgentScriptRuns.AnyAsync(r => r.ConnectorId != null && r.Function == "Clear-ShopCache"));
        Assert.AreEqual(2, await db.Agents.CountAsync(a => a.Platform == Lib.Agent.AgentPlatform.Linux));
        Assert.AreEqual(2 * Lib.Agent.SectionNames.Windows.Count + 2 * Lib.Agent.SectionNames.Linux.Count, await db.AgentSections.CountAsync());
        Assert.IsTrue(await db.AgentLogins.AnyAsync(l => l.KeyFingerprint != null && l.Kind == Lib.Agent.LogonKind.Ssh), "SSH logins with keys");
        Assert.IsTrue(await db.AgentLogins.AnyAsync(l => l.Kind == Lib.Agent.LogonKind.Sudo && l.TargetUser == "root"), "sudo");
        Assert.IsTrue(await db.AgentLogins.AnyAsync(l => l.FailureReason == Lib.Agent.LinuxLogins.InvalidUser && l.TriedUsers != null), "the scanners");
        // The key manager (docs/linux-sensor-plan.md §12): the demo users (the first admin before them), their keys and two services',
        // Jan's retired key still authorized on web-01, an unregistered weak key, a key unused for 200 days, three removals, bash scripts.
        Assert.IsTrue(await db.Users.AnyAsync(u => u.NormalizedUsername == "admin" && u.IsAdmin), "the first admin, as the app would create it");
        Assert.IsTrue(await db.Users.AnyAsync(u => u.NormalizedUsername == "jdoe" && !u.IsActive));
        Assert.AreEqual(5, await db.SshKeys.CountAsync());
        Assert.AreEqual(2, await db.SshKeys.CountAsync(k => k.UserId != null && k.Name.StartsWith("Philipp")));
        var retired = await db.SshKeys.SingleAsync(k => k.State == Models.Db.SshKeyState.Retired);
        Assert.IsTrue(await db.SshKeyAuthorizations.AnyAsync(a => a.Fingerprint == retired.Fingerprint), "retired, still authorized");
        Assert.IsTrue(await db.SshKeyAuthorizations.AnyAsync(a => a.Type == "ssh-rsa" && a.Bits == 1024 && !db.SshKeys.Any(k => k.Fingerprint == a.Fingerprint)),
            "an unregistered weak key");
        Assert.IsTrue(await db.SshKeyAuthorizations.AnyAsync(a => a.LastUsedAt < DateTime.UtcNow.AddDays(-180)), "unused for 200 days");
        CollectionAssert.AreEquivalent(new[] { Models.Db.SshKeyRemovalState.Removed, Models.Db.SshKeyRemovalState.Refused, Models.Db.SshKeyRemovalState.Pending },
            await db.SshKeyRemovals.Select(r => r.State).ToListAsync());
        Assert.AreEqual(2, await db.AgentScripts.CountAsync(s => s.Language == Lib.Agent.ScriptLanguage.Bash));
        Assert.AreEqual(3, await db.DiagnosticAssignments.CountAsync());
        Assert.IsTrue(await db.DiagnosticRuns.AnyAsync(r => r.Outcome == Lib.Agent.DiagnosticOutcome.Fail), "the Basel gateway's half hour");
        Assert.IsGreaterThan(150_000, await db.Events.CountAsync());
        // UDP nodes (docs/udp-iot-plan.md U6): four fan sensors became nodes, with the real codec's packets.
        Assert.AreEqual(4, await db.UdpNodes.CountAsync());
        Assert.AreEqual(4, await db.Sensors.CountAsync(s => s.Type == Lib.Models.Enum.SensorType.UDP_NODE));
        Assert.AreEqual(8, await db.UdpLastPackets.CountAsync());
        Assert.IsGreaterThanOrEqualTo(16, await db.UdpCommandLog.CountAsync());
        Assert.AreEqual(1, await db.UdpFirmware.CountAsync());
        // MikroTik routers (docs/mikrotik-plan.md M7): the office gateways, with backups that differ, an update and commands.
        Assert.AreEqual(5, await db.MikrotikRouters.CountAsync());
        Assert.IsTrue(await db.MikrotikRouters.AllAsync(r => r.Reading != null && r.SetupState == Models.Enums.MikrotikSetupState.Ready));
        Assert.IsGreaterThanOrEqualTo(11, await db.MikrotikBackups.CountAsync());
        Assert.IsTrue(await db.MikrotikBackups.AnyAsync(b => b.LinesAdded == 1 && b.LinesRemoved == 1), "the admin command's change");
        Assert.AreEqual(1, await db.MikrotikJobs.CountAsync(j => j.Kind == Models.Enums.MikrotikJobKind.Update));
        Assert.AreEqual(7, await db.MikrotikJobs.CountAsync(j => j.Kind == Models.Enums.MikrotikJobKind.Command));
        foreach (var packet in await db.UdpLastPackets.ToListAsync())
        {
            Assert.IsTrue(Lib.Udp.PacketCodec.TryParse(packet.Datagram, out _, out _));
        }
        // Failing now: the newest event a failure (docs/fix-run1-plan.md §3.1), on an enabled, not ignored sensor of an enabled host;
        // warning: the newest event 900 to 999.
        string Now(int kind) => $"""
            SELECT h."Name" || '/' || s."Name" || ' ' || last."Code" AS "Value"
            FROM sensors s JOIN hosts h ON h."Id" = s."ParentId"
            CROSS JOIN LATERAL (SELECT e."Code" FROM events e WHERE e."SensorId" = s."Id" ORDER BY e."Created" DESC LIMIT 1) last
            WHERE s."Enabled" AND NOT s."Ignore" AND h."Enabled" AND {Lib.Models.StatusCodeRules.Sql("last.\"Code\"")} = {kind}
            ORDER BY 1
            """;
        CollectionAssert.AreEqual(
            new[] { "backup-srv/backup 460", "backup-srv/disk / 475", "fw-01/ping 470", "web-03/cert 500", "web-03/http 500", "web-03/load 475" },
            await db.Database.SqlQueryRaw<string>(Now(2)).ToListAsync());
        // The open alarms (docs/fix-run1-plan.md §5.2, §6.2), raised through the alarm service: each sensor's condition is its newest
        // alarm's, "(and 2 more open)" on web-01.
        CollectionAssert.AreEqual(new[] { "backup-srv/Windows 954", "office-lugano-gw/router 944", "web-01/Linux 968" },
            await db.Database.SqlQueryRaw<string>(Now(1)).ToListAsync());
        CollectionAssert.AreEquivalent(new[] { 954, 944, 964, 964, 968 }, await db.SensorAlarms.Where(a => a.EndedAt == null).Select(a => a.Code).ToListAsync());
        var web01 = await db.Sensors.SingleAsync(s => s.Type == Lib.Models.Enum.SensorType.LINUX && s.Parent.Name == "web-01");
        Assert.AreEqual("deploy logged in from 10.0.5.12 via SSH (admin) (and 2 more open)",
            (await db.Events.Where(e => e.SensorId == web01.Id).OrderByDescending(e => e.Created).FirstAsync()).Message);
        Assert.IsTrue(await db.MikrotikRouters.AllAsync(r => r.LastPollMilliseconds > 0), "each poll's SSH time");
        Assert.IsTrue(await db.MailLogs.AllAsync(m => m.Processed), "the mail task must find nothing to do");
        // Locations and the knowledge base (docs/locations-knowledge-plan.md K7), which the browser tests use: two sites, one with two
        // sub-locations and a level below; hosts assigned, and others with only their texts for From the hosts' texts…
        // The network map (docs/network-map-plan.md §10.3): St. Gallen's hub, its fibre to the DC, and what is open.
        Assert.AreEqual(8, await db.NetworkConnections.CountAsync());
        Assert.AreEqual(4, await db.NetworkConnections.CountAsync(c => c.Type == "wireguard" && c.ConfirmedAt != null && c.UnconfirmedSince == null),
            "the WireGuard star, confirmed by the analysis");
        Assert.AreEqual(1, await db.NetworkConnections.CountAsync(c => c.UnconfirmedSince != null));
        Assert.IsTrue(await db.NetworkSuggestions.AnyAsync(s => s.State == Models.Enums.NetworkSuggestionState.Open && s.Type == "smf-10g"
            && s.Confidence == PNMTD.Lib.Network.Confidence.High), "Basel ↔ Bern's fibre");
        // Its two VLANs are on the fibre too: one suggestion between the two, not three (docs/network-suggestion-rules-plan.md §3).
        var fibre = (await db.NetworkSuggestions.Where(s => s.State == Models.Enums.NetworkSuggestionState.Open && s.ASensorId != null && s.BSensorId != null)
            .ToListAsync()).Where(s => s.Evidence.Contains("on 2 VLANs on that port")).ToList();
        Assert.AreEqual(1, fibre.Count, "Basel ↔ Bern, with vlan10 and vlan20 in its evidence");
        Assert.AreEqual(("sfp-sfpplus1", "sfp-sfpplus1"), (fibre[0].AInterface, fibre[0].BInterface));
        Assert.IsTrue((await db.NetworkSuggestions.Select(s => s.Evidence).ToListAsync()).Any(e => e.Contains("behind-host")), "nas-01 behind router-core");
        Assert.IsGreaterThanOrEqualTo(20, await db.NetworkInterfaces.CountAsync());
        Assert.AreEqual(5, await db.NetworkRouterSnapshots.CountAsync());
        // The lounge (docs/lounge-plan.md §13): three days of conversation with a comment on a message, three keepsakes each, stopped.
        Assert.IsGreaterThanOrEqualTo(13, await db.LoungeMessages.CountAsync(m => m.From == "cookie" || m.From == "seraph"));
        Assert.IsTrue(await db.LoungeMessages.AnyAsync(m => m.Kind == "comment" && m.OnId != null && m.TakenById != null));
        Assert.AreEqual(3, await db.LoungeMemories.CountAsync(m => m.Voice == "cookie" && m.Keepsake));
        Assert.AreEqual(3, await db.LoungeMemories.CountAsync(m => m.Voice == "seraph" && m.Keepsake));
        Assert.IsFalse(await db.LoungeRuntime.AnyAsync(r => r.Running));
        Assert.IsTrue(await db.CookieSettings.AnyAsync(s => s.Section == "lounge"));

        Assert.AreEqual(5, await db.Locations.CountAsync());
        Assert.AreEqual(2, await db.Locations.CountAsync(l => l.ParentId == null));
        Assert.IsTrue(await db.Locations.AnyAsync(l => l.Name == "Rack B4" && l.Parent!.Name == "Cage B" && l.Parent.Parent!.Name == "Zurich DC"));
        Assert.IsGreaterThanOrEqualTo(20, await db.Hosts.CountAsync(h => h.LocationId != null));
        Assert.IsTrue(await db.Hosts.AnyAsync(h => h.LocationId == null && h.Location == "Lugano office"), "a text for From the hosts' texts…");
        // The typical fields with values: Markdown, inherited, sensitive, and one overridden in a sub-location.
        Assert.IsGreaterThanOrEqualTo(12, await db.LocationFields.CountAsync());
        Assert.IsTrue(await db.LocationValues.AnyAsync(v => v.Field!.Sensitive && v.Value != null));
        Assert.IsTrue(await db.LocationValues.AnyAsync(v => v.Field!.Inherited && db.Locations.Any(l => l.Id == v.LocationId && l.ParentId != null)),
            "an inherited field overridden");
        // Responsibilities (docs/responsibilities-plan.md §14): three, Printers with nobody, their links, the global people.
        Assert.AreEqual(3, await db.Responsibilities.CountAsync());
        Assert.IsTrue(await db.Responsibilities.AnyAsync(r => r.Name == "Printers" && r.ResponsibleId == null && r.DeputyId == null));
        Assert.AreEqual(14, await db.ResponsibilityLinks.CountAsync(), "eight of Network, four of Backup, two of Printers");
        Assert.IsNotNull((await db.ResponsibilitySettings.SingleAsync()).GlobalResponsibleId);
        Assert.AreEqual(2, await db.ResponsibilityRedmine.CountAsync(c => c.UserId != null), "Network's and Printers' Redmine projects");
        Assert.AreEqual(3, await db.Responsibilities.CountAsync(r => r.Color != null), "each a colour (docs/responsibilities-extensions-plan.md §9)");
        Assert.AreEqual(2, await db.ResponsibilityMapNotes.CountAsync(), "two notes on the overview");
        // Checklists (docs/checklists-plan.md §4, §5): five, the morning check in two revisions, runs done, with problems and in progress.
        CollectionAssert.AreEquivalent(new[] { "Morning check", "Evening check", "Server room weekly", "Onboarding", "Patch day checklist" },
            await db.Checklists.Select(c => c.Name).ToListAsync());
        Assert.AreEqual(2, (await db.Checklists.SingleAsync(c => c.Name == "Morning check")).RevisionNumber);
        Assert.IsTrue(await db.ChecklistLinks.AnyAsync(l => l.LocationId != null) && await db.ChecklistLinks.AnyAsync(l => l.HostId != null));
        Assert.IsTrue(await db.ChecklistRuns.AnyAsync(r => r.State == ChecklistRunState.DoneWithProblems && r.HandoverNote != null));
        Assert.IsTrue(await db.ChecklistRuns.AnyAsync(r => r.State == ChecklistRunState.InProgress));
        Assert.IsTrue(await db.GroupRights.AnyAsync(r => r.Area == PNMTD.Auth.Rights.Area.Checklists && r.Level == PNMTD.Auth.Rights.Level.Run), "Operators fill them");
        // Licences & services (docs/licences-plan.md §16): off by default, so not seeded; on, every type, state and status, failing ones ignored.
        Assert.AreEqual(0, await db.Licenses.CountAsync(), "off by default");
        var on = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licenses:Enabled"] = "true", ["DataProtection:KeysPath"] = Path.Combine(Path.GetTempPath(), $"pnmtd-seed-keys-{Guid.NewGuid():N}"),
        }).Build();
        await using (var licenses = Data.PnmtdDbContext.Create(connection))
        {
            StringAssert.StartsWith(DevSeedLicenses.Seed(licenses, on, DateTime.UtcNow), "Seeded 8 licence templates, 25 licences and services");
        }
        Assert.AreEqual(3, await db.Licenses.Select(l => l.Type).Distinct().CountAsync());
        Assert.AreEqual(3, await db.Licenses.Select(l => l.Status).Distinct().CountAsync());
        Assert.IsTrue(await db.Licenses.AnyAsync(l => l.VerdictCode == 446) && await db.Licenses.AnyAsync(l => l.VerdictCode == 448)
            && await db.Licenses.AnyAsync(l => l.VerdictCode == 449) && await db.Licenses.AnyAsync(l => l.VerdictCode == 447));
        Assert.IsTrue(await db.Licenses.AnyAsync(l => l.OwnerId == null && !db.LicenseAssignments.Any(a => a.LicenseId == l.Id)), "nobody hears about one");
        Assert.IsTrue(await db.LicenseCharges.AnyAsync(c => c.Estimated));
        Assert.AreEqual(1, await db.LicenseSensorLinks.CountAsync(), "the internet line on office-basel-gw's ping");
        var failingItems = await db.Sensors.Where(s => s.Type == Lib.Models.Enum.SensorType.LICENSE && db.Events.Any(e => e.SensorId == s.Id && e.Code >= 400)).ToListAsync();
        Assert.IsTrue(failingItems.Count > 0 && failingItems.All(s => s.Ignore), "the seed's failing item sensors are ignored");
        // Boards (docs/boards-plan.md §15): NOC from anywhere, Helpdesk TV from private networks only; layouts that read back.
        var boards = await db.Boards.AsNoTracking().OrderBy(b => b.Name).ToListAsync();
        CollectionAssert.AreEqual(new[] { "Helpdesk TV", "NOC" }, boards.Select(b => b.Name).ToArray());
        Assert.AreEqual("[]", boards.Single(b => b.Name == "NOC").Networks);
        Assert.IsTrue(boards.All(b => PNMTD.Boards.BoardLayouts.Elements(PNMTD.Boards.BoardLayouts.Read(b.Layout)).Any()));
        // Checklists' assignments (docs/checklists-plan.md §6.2, §8.3): Morning and Evening for the day's responsible, a weekly walk; the last
        // 30 days' runs in every state, with handover notes; today's morning run open for the plan's responsible. No sensors: the app makes them.
        Assert.AreEqual(3, await db.ChecklistAssignments.CountAsync());
        Assert.AreEqual(2, await db.ChecklistAssignments.CountAsync(a => a.Assignee == Models.Db.ChecklistAssignee.DayResponsible));
        foreach (var state in new[] { Models.Db.ChecklistRunState.Done, Models.Db.ChecklistRunState.DoneWithProblems, Models.Db.ChecklistRunState.Missed,
                     Models.Db.ChecklistRunState.Skipped, Models.Db.ChecklistRunState.Open })
        {
            Assert.IsTrue(await db.ChecklistRuns.AnyAsync(r => r.State == state), $"a run {state}");
        }
        Assert.IsTrue(await db.ChecklistRuns.AnyAsync(r => r.Late) && await db.ChecklistRuns.AnyAsync(r => r.HandoverNote != null));
        var today = DateOnly.FromDateTime(PNMTD.Lib.Helper.Clock.LocalNow);
        var open = await db.ChecklistRuns.SingleAsync(r => r.State == Models.Db.ChecklistRunState.Open);
        Assert.AreEqual(today, open.OccurrenceDate);
        Assert.IsTrue(await db.Users.AnyAsync(u => u.Id == open.AssigneeUserId && u.NormalizedUsername == "admin"));
        Assert.IsTrue(await db.ChecklistRunItems.AnyAsync(i => i.Outcome == Models.Db.ChecklistItemOutcome.Problem && i.Comment != null));
        // Logic (docs/logic-plan.md §14, L6): U1, off, on ups-01's battery monitor and the NOC board, a definition the validator passes.
        var logic = await db.Logics.AsNoTracking().SingleAsync();
        Assert.AreEqual((PNMTD.Cli.DevSeedLogics.Name, false, Models.Db.LogicMode.WhileItLasts), (logic.Name, logic.Enabled, logic.Mode));
        var definition = PNMTD.Logics.LogicQueries.Definition(logic.Definition);
        var errors = new PNMTD.Api.ApiValidator();
        PNMTD.Logics.LogicValidator.CheckDefinition(errors, logic.Mode, definition, PNMTD.Logics.LogicLimits.Default);
        Assert.IsFalse(errors.HasErrors, "the seed's logic is valid");
        Assert.AreEqual("471", definition.Trigger.Codes);
        var references = await db.LogicReferences.AsNoTracking().Where(r => r.LogicId == logic.Id).ToListAsync();
        Assert.IsTrue(references.Any(r => r.Kind == Models.Db.LogicReferenceKind.Sensor
            && db.Sensors.Any(s => s.Id == r.TargetId && s.Name == "battery monitor" && s.Parent.Name == "ups-01")), "ups-01's battery monitor");
        Assert.IsTrue(references.Any(r => r.Kind == Models.Db.LogicReferenceKind.Board && db.Boards.Any(b => b.Id == r.TargetId && b.Name == "NOC")), "the NOC board");
        // About twenty pages: statuses, one sensitive and one archived, revisions with notes, links, views over the last 30 days.
        Assert.IsGreaterThanOrEqualTo(20, await db.KbPages.CountAsync());
        Assert.AreEqual(1, await db.KbPages.CountAsync(p => p.Sensitive));
        Assert.AreEqual(1, await db.KbPages.CountAsync(p => p.ArchivedAt != null));
        Assert.AreEqual(3, await db.KbPages.Select(p => p.Status).Distinct().CountAsync());
        Assert.IsGreaterThanOrEqualTo(10, await db.KbRevisions.CountAsync(r => r.Number > 1 && r.Note != null));
        Assert.IsTrue(await db.KbLinks.AnyAsync(l => l.SensorId != null) && await db.KbLinks.AnyAsync(l => l.LocationId != null));
        Assert.IsTrue(await db.KbPageRefs.AnyAsync(), "pages linking pages");
        Assert.IsGreaterThan(10, await db.KbPageViews.Select(v => v.Day).Distinct().CountAsync());
        Assert.IsTrue(await db.KbPages.AnyAsync(p => p.Content.Contains("```mermaid")));
        // An image on a page and one on a location, an attachment: through the store, so they are in the files folder.
        var files = await db.Files.ToListAsync();
        Assert.AreEqual(2, files.Count(f => f.Kind == Models.Db.FileKind.Image));
        Assert.AreEqual(1, files.Count(f => f.Kind == Models.Db.FileKind.Attachment));
        var folder = Environment.GetEnvironmentVariable("KnowledgeBase__FilesPath")!;
        Assert.IsTrue(files.All(f => new FileInfo(Path.Combine(folder, f.Path)).Length == f.Size), "the files on disk");
        Assert.AreEqual(files.Count, await db.FileUses.Select(u => u.FileId).Distinct().CountAsync(), "every file used");

        Assert.AreEqual(1, DevSeedCommand.Run(["seed"], () => Data.PnmtdDbContext.Create(connection), NullLogger.Instance),
            "only into a database without hosts");
    }

    [TestMethod]
    public void TheSeedRunsInDevelopmentOnly()
    {
        var before = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
            Assert.AreEqual(1, DevSeedCommand.Run(["seed"], () => throw new InvalidOperationException("no database expected"), NullLogger.Instance));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", before);
        }
    }
}
