using PNMTD.Lib.Models.Enum;
using PNMTD.Services.DnsZones;

namespace PNMTD.Tests.Services;

/// <summary>The zone file parser (docs/fix-run1-plan.md §10.2, step 1): BIND's syntax, and today's zones as before.</summary>
[TestClass]
public sealed class DnsZoneFileTests
{
    internal static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Dns", name));

    private static string Row(DnsZoneResourceRecord r) => $"{r.Name} {r.Timeout} {r.RecordType} {r.Value} {r.Priority}";

    public static IEnumerable<object[]> TodaysZones() =>
    [
        ["DbTestHelper", DbTestHelper.DnsExampleZoneFile],
        ["DbTestHelper with CRLF", DbTestHelper.DnsExampleZoneFile.ReplaceLineEndings("\n").Replace("\n", "\r\n")],
        ["contract tests", Fixture("contract-example-com.txt")],
        ["dev seed example.org (1.30)", Fixture("seed-example-org-1.30.txt")],
        ["dev seed example.net (1.30)", Fixture("seed-example-net-1.30.txt")],
    ];

    [TestMethod]
    [DynamicData(nameof(TodaysZones))]
    public void TodaysZonesReadToTheSameEntries(string what, string zone)
    {
        var legacy = LegacyDnsZoneFile.Parse(zone);
        var parsed = new DnsZoneFile(zone).Records;
        Assert.IsTrue(legacy.Count > 0, what);
        // The SOA's value loses the parentheses the old one kept (it is ignored, and kept by name and type).
        static string Soa(string value) => string.Join(' ', value.Replace("(", " ").Replace(")", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        CollectionAssert.AreEqual(
            legacy.Select(r => r.RecordType == DnsZoneResourceType.SOA ? Row(new DnsZoneResourceRecord { Name = r.Name, Timeout = r.Timeout, RecordType = r.RecordType, Value = Soa(r.Value) }) : Row(r)).ToList(),
            parsed.Select(Row).ToList(), what);
    }

    [TestMethod]
    public void TheExampleZoneHasItsRecords()
    {
        var file = new DnsZoneFile(DbTestHelper.DnsExampleZoneFile);
        Assert.AreEqual(6, file.Records.Count(r => r.RecordType == DnsZoneResourceType.A));
        Assert.AreEqual(8, file.Records.Count(r => r.RecordType == DnsZoneResourceType.CNAME));
        Assert.AreEqual(2, file.Records.Count(r => r.RecordType == DnsZoneResourceType.NS));
        Assert.AreEqual(3, file.Records.Count(r => r.RecordType == DnsZoneResourceType.TXT));
        Assert.AreEqual(7, file.Records.Count(r => r.RecordType == DnsZoneResourceType.MX));
        Assert.AreEqual("mx02.sui-inter.net.", file.Records.Single(r => r.Name == "example.com" && r.Priority == 20).Value);
        Assert.AreEqual("ns1.example.com. ns2.example.com. 1681728879 3600 300 1814400 300", file.Records.Single(r => r.RecordType == DnsZoneResourceType.SOA).Value);
        Assert.AreEqual("example.com", file.Name);
    }

    [TestMethod]
    public void ReadsWhatBindWrites()
    {
        var file = new DnsZoneFile(Fixture("bind-example-org.txt"));
        var rows = file.Records.Select(Row).ToList();

        Assert.AreEqual("example.org", file.Name);
        CollectionAssert.AreEqual(new[]
        {
            "example.org 3600 SOA ns1.example.org. hostmaster.example.org. 2026112701 3600 900 1209600 300 ",
            "example.org 3600 NS ns1.example.org. ",
            "example.org 3600 NS ns2.example.net. ",
            "example.org 3600 MX mail.example.org. 10",
            "example.org 3600 MX backup-mx.example.net. 20",
            "example.org 300 A 203.0.113.10 ",
            "example.org 3600 AAAA 2001:db8::10 ",
            "www.example.org 3600 A 203.0.113.11 ",
            "www.example.org 3600 A 203.0.113.12 ",
            "mail.example.org 3600 A 203.0.113.25 ",
            "example.org 3600 TXT v=spf1 mx -all ",
            "_dmarc.example.org 3600 TXT v=DMARC1; p=quarantine; rua=mailto:dmarc@example.org ",
            "sel._domainkey.example.org 3600 TXT v=DKIM1; k=rsa; p=MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQC ",
            "_sip._tcp.example.org 3600 SRV 10 5 5060 sip.example.org. ",
            "example.org 3600 CAA 0 issue \"letsencrypt.org\" ",
            "shop.example.org 3600 CNAME shops.example.net. ",
            "legacy.example.org 3600 A 203.0.113.40 ",
        }, rows);
        Assert.AreEqual(3600, file.DefaultTtl);
        // Its lines are the file, one after the other.
        Assert.AreEqual(file.Raw, string.Concat(file.Lines.Select(l => file.Raw[l.Start..l.Next])));
        var soa = file.Records[0].Line!;
        Assert.AreEqual((4, 7), (soa.LineNumber, soa.Data.Count()));
        Assert.AreEqual("2026112701", soa.Data.ElementAt(2).Value);
        Assert.IsTrue(file.Lines.Single(l => l.Tokens.Any(t => t.Value == "DS")).Record is null, "a type PNMT doesn't check");
    }

    [TestMethod]
    public void WithoutOriginTheSoaNamesTheZone()
    {
        var file = new DnsZoneFile("example.com. 300 IN SOA ns1 hostmaster 1 2 3 4 5\nwww IN A 192.0.2.1\n@ MX 10 mail\n");
        CollectionAssert.AreEqual(new[]
        {
            "example.com 300 SOA ns1.example.com. hostmaster.example.com. 1 2 3 4 5 ",
            "www.example.com 300 A 192.0.2.1 ",
            "example.com 300 MX mail.example.com. 10",
        }, file.Records.Select(Row).ToList());
        Assert.IsFalse(file.Lines[1].OriginFromDirective);
    }

    [TestMethod]
    public void WithoutTtlDirectiveARecordTakesTheLastTtlWritten()
    {
        var file = new DnsZoneFile("$ORIGIN example.com.\n@ 600 IN SOA ns1 hostmaster 1 2 3 4 5\nwww IN A 192.0.2.1\nftp 60 IN A 192.0.2.2\nmail IN A 192.0.2.3\n");
        CollectionAssert.AreEqual(new[] { 600, 600, 60, 60 }, file.Records.Select(r => r.Timeout).ToList());
        Assert.AreEqual(60, file.DefaultTtl);
        var units = new DnsZoneFile("$ORIGIN example.com.\n$TTL 1d\n@ IN SOA ns1 hostmaster 1 1h 15m 2w 300\nwww 1h30m A 192.0.2.1\n");
        Assert.AreEqual("ns1.example.com. hostmaster.example.com. 1 3600 900 1209600 300", units.Records[0].Value);
        CollectionAssert.AreEqual(new[] { 86_400, 5_400 }, units.Records.Select(r => r.Timeout).ToList());
    }

    [TestMethod]
    public void TextKeepsItsEscapesAndCommentsStayOutside()
    {
        var file = new DnsZoneFile("$ORIGIN example.com.\n$TTL 60\n"
            + "a IN TXT \"say \\\"hi\\\"; \\\\ \\065\" ; a comment \"not this\"\n"
            + "b IN TXT v=spf1 a mx ~all\n"
            + "c IN TXT \"grüezi\" \"\"\n"
            + "d IN TXT \"open\n"
            + "e IN A 192.0.2.5 ; after a broken line\n");
        CollectionAssert.AreEqual(new[]
        {
            "a.example.com 60 TXT say \"hi\"; \\ A ",
            "b.example.com 60 TXT v=spf1 a mx ~all ",
            "c.example.com 60 TXT grüezi ",
            "e.example.com 60 A 192.0.2.5 ",
        }, file.Records.Select(Row).ToList(), "words without quotes stay one text, as before; an open quote loses its line only");
        Assert.IsTrue(file.Lines.Single(l => l.LineNumber == 6).Broken);
    }

    [TestMethod]
    public void WithoutAnOriginRelativeNamesStayAsWritten()
    {
        var file = new DnsZoneFile("www 300 IN A 192.0.2.1\n@ 300 IN A 192.0.2.2\nftp 300 IN CNAME www\n");
        CollectionAssert.AreEqual(new[] { "www 300 A 192.0.2.1 ", "ftp 300 CNAME www " }, file.Records.Select(Row).ToList(), "as before 1.31; @ means nothing");
        Assert.IsNull(file.Name);
    }

    [TestMethod]
    public void OriginsChangeAndClassesAndTtlsComeInEitherOrder()
    {
        var file = new DnsZoneFile("$ORIGIN example.com.\n$TTL 300\n@ IN SOA ns1 hostmaster 1 2 3 4 5\n$ORIGIN sub\nwww IN 60 A 192.0.2.1\n@ in a 192.0.2.2\n");
        CollectionAssert.AreEqual(new[] { "www.sub.example.com 60 A 192.0.2.1 ", "sub.example.com 300 A 192.0.2.2 " },
            file.Records.Skip(1).Select(Row).ToList());
        Assert.AreEqual("sub.example.com.", file.End.Origin);
    }

    /// <summary>The new-zone form's text (DnsZoneFormView, dnsState.ts defaultZoneFile): a zone file the server takes (§10.6).</summary>
    [TestMethod]
    public void TheNewZoneFormsTemplateIsAZoneFile()
    {
        var template = string.Join('\n',
            "$ORIGIN example.org.",
            "$TTL 3600",
            "@        IN SOA   ns1.example.org. hostmaster.example.org. (",
            "                  2026112800 ; serial",
            "                  3600       ; refresh",
            "                  900        ; retry",
            "                  1209600    ; expire",
            "                  300 )      ; minimum",
            "@        IN NS    ns1.example.org.",
            "@        IN A     203.0.113.10",
            "www      IN A     203.0.113.11",
            "");
        var file = new DnsZoneFile(template);
        Assert.AreEqual("example.org", file.Name);
        Assert.AreEqual(4, file.Records.Count);
    }

    [TestMethod]
    public void TheDevSeedsZonesAreZoneFiles()
    {
        var org = new DnsZoneFile(PNMTD.Cli.DevSeedCommand.SeedZoneFile("example.org"));
        var net = new DnsZoneFile(PNMTD.Cli.DevSeedCommand.SeedZoneFile("example.net"));
        Assert.AreEqual(("example.org", 9), (org.Name, org.Records.Count));
        Assert.AreEqual(("example.net", 4), (net.Name, net.Records.Count));
        Assert.AreEqual("mail.example.org. 10", org.Records.Where(r => r.RecordType == DnsZoneResourceType.MX).Select(r => $"{r.Value} {r.Priority}").Single());
    }

    [TestMethod]
    public void TtlsInBindsUnits()
    {
        foreach (var (text, seconds) in new[] { ("3600", 3600), ("1h", 3600), ("1H30M", 5400), ("2w", 1_209_600), ("1d1", 86_401) })
        {
            Assert.IsTrue(DnsZoneFile.TryParseTtl(text, out var parsed), text);
            Assert.AreEqual(seconds, parsed, text);
        }
        foreach (var text in new[] { "", "h", "1x", "IN", "99999999999" })
        {
            Assert.IsFalse(DnsZoneFile.TryParseTtl(text, out _), text);
        }
    }
}
