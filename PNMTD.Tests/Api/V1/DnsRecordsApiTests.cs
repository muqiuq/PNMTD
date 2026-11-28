using System.Net;
using DnsClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PNMTD.Api.V1.Contracts;
using PNMTD.Audit;
using PNMTD.Auth;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models.Enum;
using PNMTD.Services.DnsZones;
using PNMTD.Tasks;

namespace PNMTD.Tests.Api.V1;

/// <summary>
/// Editing a zone's records where they show (docs/fix-run1-plan.md §10.2 to §10.6): the zone file and its entries change
/// together, entries keep their ids and <i>Ignore</i>, an old page gets 409, the resolvers' round robin is accepted as a
/// whole, answers the zone file lacks can be added, and the check compares MX's priority and leaves ignored records alone.
/// DnsCheckTask runs here with made-up answers; no test asks a real resolver.
/// </summary>
[TestClass]
public sealed class DnsRecordsApiTests
{
    private static TestApp app = null!;
    private static HttpClient user = null!;
    private static HttpClient viewer = null!;
    private static readonly FakeLookups lookups = new();

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        app = new TestApp(services: s => s.AddSingleton<IDnsLookups>(lookups));
        user = app.Client(Roles.User);
        viewer = app.Client(Roles.Viewer);
    }

    [ClassCleanup]
    public static void Stop() => app.Dispose();

    private sealed class FakeLookups : IDnsLookups
    {
        public Func<string, DnsZoneResourceType, DnsLookup> Answer { get; set; } = (_, _) => new DnsLookup(false, []);

        public DnsLookup Query(IReadOnlyList<NameServer> servers, string name, DnsZoneResourceType type) => Answer(name, type);
    }

    private static string ZoneText(string zone) => $"""
        ; {zone}, for the record editor's tests
        $ORIGIN {zone}.
        $TTL 3600
        @       IN SOA  ns1.{zone}. hostmaster.{zone}. (
                        2026112701 ; serial
                        3600 900 1209600 300 )
        @               IN NS     ns1
        @               IN MX     10 mail
        www             IN A      203.0.113.11
        www             IN A      203.0.113.12    ; round robin
        mail            IN A      203.0.113.25
        @               IN TXT    "v=spf1 mx -all"

        """;

    /// <summary>A new zone as DnsCheckTask leaves it: read, then checked with the zone file's own records but for <paramref name="answers"/>.</summary>
    private static async Task<DnsZoneDetail> ZoneAsync(Dictionary<(string, DnsZoneResourceType), DnsLookup>? answers = null, int interval = 3600)
    {
        var name = $"z{Guid.NewGuid():N}"[..12] + ".example";
        var created = await (await user.PostJsonAsync("/api/v1/dns-zones", new { zoneFileContent = ZoneText(name), interval })).ReadAsync<DnsZoneDetail>();
        await using (var db = app.NewDb())
        {
            var zone = await db.DnsZones.Include(z => z.DnsZoneEntries).SingleAsync(z => z.Id == created.Id);
            DnsCheckTask.Reprocess(db, zone);
            await db.SaveChangesAsync();
        }
        await CheckAsync(created.Id, answers);
        return await GetAsync(created.Id);
    }

    /// <summary>A check of the zone: <paramref name="answers"/> where given, the zone file's records elsewhere.</summary>
    private static async Task<List<(string, DnsZoneResourceType)>> CheckAsync(Guid id, Dictionary<(string, DnsZoneResourceType), DnsLookup>? answers = null)
    {
        await using var db = app.NewDb();
        var zone = await db.DnsZones.SingleAsync(z => z.Id == id);
        var entries = await db.DnsZoneEntries.AsNoTracking().Where(e => e.DnsZoneId == id).ToListAsync();
        var asked = new List<(string, DnsZoneResourceType)>();
        DnsCheckTask.CheckZone(db, zone, (name, type) =>
        {
            asked.Add((name, type));
            var key = (name.Split('.')[0], type);
            return answers?.FirstOrDefault(a => a.Key == key || a.Key == (name, type)).Value
                ?? new DnsLookup(false, entries.Where(e => e.Name == name && e.RecordType == type).Select(e => new DnsAnswer(e.ReferenceValue, e.Priority)).ToList());
        });
        return asked;
    }

    private static async Task<DnsZoneDetail> GetAsync(Guid id) => await (await viewer.GetAsync($"/api/v1/dns-zones/{id}")).ReadAsync<DnsZoneDetail>();

    private static DnsRecord One(DnsZoneDetail zone, string label, DnsZoneResourceType type, string? value = null) =>
        zone.Records.Single(r => r.Name == (label == "@" ? zone.ZoneName : $"{label}.{zone.ZoneName}") && r.RecordType == type
            && (value is null || r.ReferenceValue == value));

    private static DnsLookup Answers(params string[] values) => new(false, values.Select(v => new DnsAnswer(v)).ToList());

    [TestMethod]
    public async Task AnEditChangesTheLineAndKeepsTheEntryWithItsIgnore()
    {
        var zone = await ZoneAsync();
        var mail = One(zone, "mail", DnsZoneResourceType.A);
        Assert.IsTrue((await (await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { ignore = true })).ReadAsync<DnsRecord>()).Ignore);
        var before = await GetAsync(zone.Id);

        var edited = await (await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}",
            new { ttl = 300, value = "203.0.113.26", zoneVersion = before.ZoneVersion })).ReadAsync<DnsRecord>();

        Assert.AreEqual((mail.Id, true, "203.0.113.26", 300), (edited.Id, edited.Ignore, edited.ReferenceValue, edited.Ttl));
        var after = await GetAsync(zone.Id);
        StringAssert.Contains(after.ZoneFileContent, "\nmail        300 IN A      203.0.113.26\n");
        Assert.IsFalse(after.ZoneFileContent.Contains("2026112701 ; serial"), "the serial went up");
        Assert.AreEqual(before.Records.Count, after.Records.Count);
        CollectionAssert.AreEquivalent(before.Records.Select(r => r.Id).ToList(), after.Records.Select(r => r.Id).ToList(), "every entry kept its id");
        Assert.IsTrue(after.ForceUpdate, "checked within seconds");
        Assert.AreNotEqual(before.ZoneVersion, after.ZoneVersion);

        // A page from before the edit.
        using var stale = await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { value = "203.0.113.27", zoneVersion = before.ZoneVersion });
        Assert.AreEqual((HttpStatusCode.Conflict, "zone_changed"), (stale.StatusCode, await V1.CodeOf(stale)));
        using var readOnly = await viewer.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { value = "203.0.113.27", zoneVersion = after.ZoneVersion });
        Assert.AreEqual(HttpStatusCode.Forbidden, readOnly.StatusCode);
        using var noVersion = await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { value = "203.0.113.27" });
        Assert.IsTrue((await V1.ErrorsOf(noVersion)).TryGetProperty("zoneVersion", out _));
        using var bad = await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { value = "not an address", zoneVersion = after.ZoneVersion });
        Assert.IsTrue((await V1.ErrorsOf(bad)).TryGetProperty("value", out _));

        await using var db = app.NewDb();
        var audit = await db.AuditLog.AsNoTracking().SingleAsync(a => a.EventType == AuditEvents.DnsRecordChanged && a.TargetId == zone.Id.ToString()
            && a.Outcome == AuditOutcome.Succeeded);
        StringAssert.Contains(audit.Detail, $"mail.{zone.ZoneName} A 203.0.113.25 → 203.0.113.26, TTL 3600 → 300");
        StringAssert.Contains(audit.Changes, "ZoneFileContent", "the text's diff");
    }

    [TestMethod]
    public async Task MxIsEditedAsPriorityAndHost()
    {
        var zone = await ZoneAsync();
        var mx = One(zone, "@", DnsZoneResourceType.MX);
        Assert.AreEqual((10, $"mail.{zone.ZoneName}.", 10), (mx.Priority, mx.ReferenceValue, mx.ActualPriority));

        var edited = await (await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mx.Id}",
            new { value = "20 mx.example.net", zoneVersion = zone.ZoneVersion })).ReadAsync<DnsRecord>();

        Assert.AreEqual((mx.Id, 20, "mx.example.net."), (edited.Id, edited.Priority, edited.ReferenceValue), "a name with a dot is taken as full");
        StringAssert.Contains((await GetAsync(zone.Id)).ZoneFileContent, "\n@               IN MX     20 mx.example.net.\n");
    }

    [TestMethod]
    public async Task ReprocessingKeepsAChangedValueOneToOne()
    {
        var zone = await ZoneAsync();
        var mail = One(zone, "mail", DnsZoneResourceType.A);
        await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{mail.Id}", new { ignore = true });
        var text = zone.ZoneFileContent.Replace("203.0.113.25", "203.0.113.35").Replace("203.0.113.11", "203.0.113.21").Replace("203.0.113.12", "203.0.113.22");
        await (await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}", new { zoneFileContent = text, interval = zone.Interval })).ReadAsync<DnsZoneDetail>();
        await using (var db = app.NewDb())
        {
            var tracked = await db.DnsZones.Include(z => z.DnsZoneEntries).SingleAsync(z => z.Id == zone.Id);
            DnsCheckTask.Reprocess(db, tracked);
            await db.SaveChangesAsync();
        }

        var after = await GetAsync(zone.Id);
        var moved = One(after, "mail", DnsZoneResourceType.A);
        Assert.AreEqual((mail.Id, true, "203.0.113.35"), (moved.Id, moved.Ignore, moved.ReferenceValue), "one record, one entry: the same");
        Assert.IsFalse(after.Records.Where(r => r.Name.StartsWith("www.")).Any(r => r.Id == One(zone, "www", DnsZoneResourceType.A, "203.0.113.11").Id),
            "two changed values of one name and type can't be told apart: new entries");
        Assert.IsTrue(after.ForceUpdate);
    }

    [TestMethod]
    public async Task ADeletedRecordLeavesTheFileAndItsEntryGoes()
    {
        var zone = await ZoneAsync();
        var www = One(zone, "www", DnsZoneResourceType.A, "203.0.113.11");

        Assert.AreEqual(HttpStatusCode.NoContent,
            (await user.DeleteAsync($"/api/v1/dns-zones/{zone.Id}/records/{www.Id}?zoneVersion={zone.ZoneVersion}")).StatusCode);

        var after = await GetAsync(zone.Id);
        Assert.IsFalse(after.ZoneFileContent.Contains("203.0.113.11"));
        StringAssert.Contains(after.ZoneFileContent, "www             IN A      203.0.113.12    ; round robin");
        Assert.IsFalse(after.Records.Any(r => r.Id == www.Id));
        Assert.AreEqual(One(zone, "www", DnsZoneResourceType.A, "203.0.113.12").Id, One(after, "www", DnsZoneResourceType.A).Id);
        var soa = after.Records.Single(r => r.RecordType == DnsZoneResourceType.SOA);
        using var noSoa = await user.DeleteAsync($"/api/v1/dns-zones/{zone.Id}/records/{soa.Id}?zoneVersion={after.ZoneVersion}");
        Assert.AreEqual(HttpStatusCode.BadRequest, noSoa.StatusCode);

        await using var db = app.NewDb();
        var log = await db.DnsZoneLogEntries.AsNoTracking().SingleAsync(l => l.DnsZoneId == zone.Id && l.EntryType == DnsZoneLogEntryType.REMOVED_ENTRY);
        StringAssert.Contains(log.Message, $"www.{zone.ZoneName} A 203.0.113.11 deleted from the zone file by");
        Assert.IsTrue(await db.AuditLog.AnyAsync(a => a.EventType == AuditEvents.DnsRecordDeleted && a.TargetId == zone.Id.ToString()));
    }

    [TestMethod]
    public async Task ARecordIsAddedAfterItsNameWithTheZonesTtl()
    {
        var zone = await ZoneAsync();
        Assert.AreEqual(3600, zone.DefaultTtl);

        using var response = await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/records",
            new { name = "www", type = "A", value = "203.0.113.13", zoneVersion = zone.ZoneVersion });
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode);
        var added = await response.ReadAsync<DnsRecord>();

        Assert.AreEqual(($"www.{zone.ZoneName}", "203.0.113.13", 3600), (added.Name, added.ReferenceValue, added.Ttl));
        var after = await GetAsync(zone.Id);
        StringAssert.Contains(after.ZoneFileContent, "www             IN A      203.0.113.12    ; round robin\nwww             IN A      203.0.113.13\n");
        Assert.AreEqual(zone.Records.Count + 1, after.Records.Count);

        var txt = await (await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/records",
            new { name = $"_dmarc.{zone.ZoneName}.", type = "TXT", ttl = 300, value = "v=DMARC1; p=none", zoneVersion = after.ZoneVersion })).ReadAsync<DnsRecord>();
        Assert.AreEqual(($"_dmarc.{zone.ZoneName}", "v=DMARC1; p=none", 300), (txt.Name, txt.ReferenceValue, txt.Ttl));
        var last = await GetAsync(zone.Id);
        Assert.IsTrue(last.ZoneFileContent.EndsWith("@               IN TXT    \"v=spf1 mx -all\"\n_dmarc      300 IN TXT    \"v=DMARC1; p=none\"\n"), last.ZoneFileContent);

        foreach (var (body, field) in new (object, string)[]
        {
            (new { name = "www", type = "A", value = "203.0.113.13", zoneVersion = last.ZoneVersion }, "value"),
            (new { name = "www", type = "CNAME", value = "mail", zoneVersion = last.ZoneVersion }, "type"),
            (new { name = "www.example.com.", type = "A", value = "203.0.113.13", zoneVersion = last.ZoneVersion }, "name"),
            (new { name = "soa", type = "SOA", value = "x", zoneVersion = last.ZoneVersion }, "type"),
        })
        {
            using var refused = await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/records", body);
            Assert.IsTrue((await V1.ErrorsOf(refused)).TryGetProperty(field, out _), $"{field}: {await refused.Content.ReadAsStringAsync()}");
        }

        await using var db = app.NewDb();
        Assert.AreEqual(2, await db.DnsZoneLogEntries.CountAsync(l => l.DnsZoneId == zone.Id && l.EntryType == DnsZoneLogEntryType.NEW_ENTRY),
            "logged as what they are (§10.6)");
        Assert.AreEqual(2, await db.AuditLog.CountAsync(a => a.EventType == AuditEvents.DnsRecordAdded && a.TargetId == zone.Id.ToString()
            && a.Outcome == AuditOutcome.Succeeded));
    }

    [TestMethod]
    public async Task AcceptingTakesTheResolversWholeRoundRobin()
    {
        var zone = await ZoneAsync(new() { [("www", DnsZoneResourceType.A)] = Answers("203.0.113.12", "203.0.113.13", "203.0.113.14") });
        var kept = One(zone, "www", DnsZoneResourceType.A, "203.0.113.12");
        var differs = One(zone, "www", DnsZoneResourceType.A, "203.0.113.11");
        Assert.AreEqual((true, false, "203.0.113.13"), (kept.IsMatch, differs.IsMatch, differs.ActualValue));
        var set = zone.Answers.Single(a => a.Name == $"www.{zone.ZoneName}" && a.RecordType == DnsZoneResourceType.A);
        CollectionAssert.AreEqual(new[] { false, false, true }, set.Answers.Select(a => a.Extra).ToList(), ".14: not in the zone file");
        CollectionAssert.AreEqual(new[] { true, false, false }, set.Answers.Select(a => a.InZoneFile).ToList(), ".13 differs from .11");
        Assert.IsFalse(zone.RecordsMatch);

        var url = $"/api/v1/dns-zones/{zone.Id}/records/accept";
        using var unconfirmed = await user.PostJsonAsync(url, new { name = $"www.{zone.ZoneName}", type = "A", zoneVersion = zone.ZoneVersion });
        Assert.AreEqual("confirmation_required", await V1.CodeOf(unconfirmed));
        using var otherAnswer = await user.PostJsonAsync(url, new { name = $"www.{zone.ZoneName}", type = "A", confirmed = true, zoneVersion = zone.ZoneVersion, values = new[] { "203.0.113.99" } });
        Assert.AreEqual((HttpStatusCode.Conflict, "answer_changed"), (otherAnswer.StatusCode, await V1.CodeOf(otherAnswer)));
        using var readOnly = await viewer.PostJsonAsync(url, new { name = $"www.{zone.ZoneName}", type = "A", confirmed = true, zoneVersion = zone.ZoneVersion });
        Assert.AreEqual(HttpStatusCode.Forbidden, readOnly.StatusCode);

        var accepted = await (await user.PostJsonAsync(url, new
        {
            name = $"www.{zone.ZoneName}", type = "A", confirmed = true, zoneVersion = zone.ZoneVersion,
            values = new[] { "203.0.113.14", "203.0.113.12", "203.0.113.13" },
        })).ReadAsync<DnsZoneDetail>();

        var www = accepted.Records.Where(r => r.Name == $"www.{zone.ZoneName}" && r.RecordType == DnsZoneResourceType.A).ToList();
        CollectionAssert.AreEquivalent(new[] { "203.0.113.12", "203.0.113.13", "203.0.113.14" }, www.Select(r => r.ReferenceValue).ToList());
        Assert.IsTrue(www.All(r => r.IsMatch), "the last answers show at once");
        Assert.AreEqual(kept.Id, www.Single(r => r.ReferenceValue == "203.0.113.12").Id);
        StringAssert.Contains(accepted.ZoneFileContent,
            "www             IN A      203.0.113.13\nwww             IN A      203.0.113.12    ; round robin\nwww             IN A      203.0.113.14\n");
        Assert.IsTrue(accepted.Answers.SelectMany(a => a.Answers).All(a => a.InZoneFile && !a.Extra));

        using var again = await user.PostJsonAsync(url, new { name = $"www.{zone.ZoneName}", type = "A", confirmed = true, zoneVersion = accepted.ZoneVersion });
        Assert.AreEqual((HttpStatusCode.Conflict, "no_change"), (again.StatusCode, await V1.CodeOf(again)));

        await using var db = app.NewDb();
        var audit = await db.AuditLog.AsNoTracking().SingleAsync(a => a.EventType == AuditEvents.DnsRecordAccepted && a.TargetId == zone.Id.ToString()
            && a.Outcome == AuditOutcome.Succeeded);
        StringAssert.Contains(audit.Detail, "accepted from the resolvers: 203.0.113.11, 203.0.113.12 → 203.0.113.12, 203.0.113.13, 203.0.113.14");
        StringAssert.Contains(audit.Changes, "203.0.113.11, 203.0.113.12", "the old values");
        var log = await db.DnsZoneLogEntries.AsNoTracking().SingleAsync(l => l.DnsZoneId == zone.Id && l.EntryType == DnsZoneLogEntryType.ENTRY_ACCEPTED);
        StringAssert.Contains(log.Message, "the resolvers' answer accepted by");
    }

    [TestMethod]
    public async Task AnOldCheckIsNotAccepted()
    {
        var zone = await ZoneAsync(new() { [("mail", DnsZoneResourceType.A)] = Answers("203.0.113.66") }, interval: 600);
        await using (var db = app.NewDb())
        {
            var tracked = await db.DnsZones.SingleAsync(z => z.Id == zone.Id);
            var answers = DnsZoneAnswers.Read(tracked.LastAnswers)!;
            answers.Checked = Clock.UtcNow.AddSeconds(-601);
            tracked.LastAnswers = answers.Write();
            await db.SaveChangesAsync();
        }

        using var old = await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/accept",
            new { name = $"mail.{zone.ZoneName}", type = "A", confirmed = true, zoneVersion = zone.ZoneVersion });
        Assert.AreEqual((HttpStatusCode.Conflict, "check_again"), (old.StatusCode, await V1.CodeOf(old)));
    }

    [TestMethod]
    public async Task AnAnswerTheZoneLacksCanBeAdded()
    {
        var zone = await ZoneAsync();
        await CheckAsync(zone.Id, new() { [(zone.ZoneName, DnsZoneResourceType.NS)] = Answers($"ns1.{zone.ZoneName}.", "ns2.example.net.") });
        zone = await GetAsync(zone.Id);
        var extra = zone.Answers.Single(a => a.RecordType == DnsZoneResourceType.NS).Answers.Single(a => a.Extra);
        Assert.AreEqual("ns2.example.net.", extra.Value);

        var added = await (await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/records",
            new { name = "@", type = "NS", value = extra.Value, zoneVersion = zone.ZoneVersion })).ReadAsync<DnsRecord>();

        Assert.AreEqual((true, "ns2.example.net."), (added.IsMatch, added.ActualValue));
        var after = await GetAsync(zone.Id);
        Assert.IsTrue(after.Answers.Single(a => a.RecordType == DnsZoneResourceType.NS).Answers.All(a => a.InZoneFile && !a.Extra));
        StringAssert.Contains(after.ZoneFileContent, "@               IN NS     ns1\n@               IN NS     ns2.example.net.\n");
    }

    [TestMethod]
    public async Task TheCheckComparesMxPriorityAndLeavesIgnoredRecordsAlone()
    {
        var zone = await ZoneAsync();
        var txt = One(zone, "@", DnsZoneResourceType.TXT);
        await user.PutJsonAsync($"/api/v1/dns-zones/{zone.Id}/records/{txt.Id}", new { ignore = true });
        await using (var db = app.NewDb())
        {
            await db.DnsZoneEntries.Where(e => e.Id == txt.Id).ExecuteUpdateAsync(u => u.SetProperty(e => e.ActualValue, "as it was"));
        }

        var asked = await CheckAsync(zone.Id, new()
        {
            [(zone.ZoneName, DnsZoneResourceType.MX)] = new DnsLookup(false, [new DnsAnswer($"mail.{zone.ZoneName}.", 20)]),
            [("www", DnsZoneResourceType.A)] = DnsLookup.Fail("timed out"),
        });

        Assert.IsFalse(asked.Any(a => a.Item2 is DnsZoneResourceType.TXT or DnsZoneResourceType.SOA), "ignored records aren't asked for (§10.6)");
        var after = await GetAsync(zone.Id);
        var mx = One(after, "@", DnsZoneResourceType.MX);
        Assert.AreEqual((false, 20, 10), (mx.IsMatch, mx.ActualPriority, mx.Priority), "a changed priority is a mismatch (§14.1, question 14)");
        Assert.IsFalse(after.RecordsMatch);
        Assert.AreEqual((txt.Updated, "as it was"), (One(after, "@", DnsZoneResourceType.TXT).Updated, One(after, "@", DnsZoneResourceType.TXT).ActualValue), "nor written");
        // A lookup that failed is no exception any more (§10.6): it counts, and fails the record after three.
        var www = after.Records.Where(r => r.Name.StartsWith("www.")).ToList();
        Assert.IsTrue(www.All(r => r.IsMatch && r.FailuresInARow == 1));
        for (var i = 0; i < 3; i++)
        {
            await CheckAsync(zone.Id, new() { [("www", DnsZoneResourceType.A)] = DnsLookup.Fail("timed out") });
        }
        Assert.IsTrue((await GetAsync(zone.Id)).Records.Where(r => r.Name.StartsWith("www.")).All(r => !r.IsMatch && r.ActualValue is null));

        await using var check = app.NewDb();
        var log = await check.DnsZoneLogEntries.AsNoTracking().Where(l => l.DnsZoneId == zone.Id).Select(l => l.Message).ToListAsync();
        CollectionAssert.Contains(log, $"Value mismatch {zone.ZoneName} (MX) (ref) 10 mail.{zone.ZoneName}. != (act) 20 mail.{zone.ZoneName}.");
        Assert.AreEqual(2, log.Count(m => m == $"Exception while looking up www.{zone.ZoneName} A: timed out"), "once per record, when it fails");
    }

    [TestMethod]
    public async Task LookUpAsksTheResolvers()
    {
        var zone = await ZoneAsync();
        lookups.Answer = (name, type) => name == $"www.{zone.ZoneName}" && type == DnsZoneResourceType.A ? Answers("203.0.113.11", "203.0.113.15") : DnsLookup.Fail("no");

        var result = await (await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/lookup", new { name = "www", type = "A" })).ReadAsync<DnsLookupResult>();

        Assert.AreEqual(($"www.{zone.ZoneName}", false), (result.Name, result.Failed));
        CollectionAssert.AreEqual(new[] { "203.0.113.11 True", "203.0.113.15 False" }, result.Answers.Select(a => $"{a.Value} {a.InZoneFile}").ToList());
        using var readOnly = await viewer.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/lookup", new { name = "www", type = "A" });
        Assert.AreEqual(HttpStatusCode.Forbidden, readOnly.StatusCode);
        using var soa = await user.PostJsonAsync($"/api/v1/dns-zones/{zone.Id}/lookup", new { name = "@", type = "SOA" });
        Assert.IsTrue((await V1.ErrorsOf(soa)).TryGetProperty("type", out _));
    }
}
