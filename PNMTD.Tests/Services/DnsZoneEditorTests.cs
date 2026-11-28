using PNMTD.Lib.Models.Enum;
using PNMTD.Services.DnsZones;

namespace PNMTD.Tests.Services;

/// <summary>
/// The zone file's writer (docs/fix-run1-plan.md §10.2, step 2): one record changed, added or deleted, everything else as
/// it was, comments and layout too; the SOA's serial up; nothing it can't read back as exactly the change.
/// </summary>
[TestClass]
public sealed class DnsZoneEditorTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    private static DnsZoneFile Bind() => new(DnsZoneFileTests.Fixture("bind-example-org.txt"));

    private static DnsZoneResourceRecord Record(DnsZoneFile file, string name, DnsZoneResourceType type, string value) =>
        file.Records.Single(r => r.Name == name && r.RecordType == type && r.Value == value);

    /// <summary>The lines that differ, old and new, in order.</summary>
    private static List<string> Diff(string before, string after)
    {
        var a = before.Split('\n');
        var b = after.Split('\n');
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }
        var diff = new List<string>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                x++;
                y++;
            }
            else if (x < a.Length && (y == b.Length || lcs[x + 1, y] >= lcs[x, y + 1]))
            {
                diff.Add("-" + a[x++]);
            }
            else
            {
                diff.Add("+" + b[y++]);
            }
        }
        return diff;
    }

    private const string SerialBefore = "-                2026112701 ; serial";
    private const string SerialAfter = "+                2026112800 ; serial";

    [TestMethod]
    public void AChangedValueKeepsItsLineCommentAndLayout()
    {
        var file = Bind();
        var text = DnsZoneEditor.Replace(file, Record(file, "www.example.org", DnsZoneResourceType.A, "203.0.113.12"), 3600,
            new DnsRecordData("203.0.113.13"), Today);

        CollectionAssert.AreEqual(new[]
        {
            SerialBefore, SerialAfter,
            "-www             IN A      203.0.113.12    ; round robin",
            "+www             IN A      203.0.113.13    ; round robin",
        }, Diff(file.Raw, text));
    }

    [TestMethod]
    public void ATtlIsWrittenWhereTheLineHadNone()
    {
        var file = Bind();
        var text = DnsZoneEditor.Replace(file, Record(file, "www.example.org", DnsZoneResourceType.A, "203.0.113.11"), 300,
            new DnsRecordData("203.0.113.11"), Today);
        CollectionAssert.AreEqual(new[]
        {
            SerialBefore, SerialAfter, "-www             IN A      203.0.113.11", "+www         300 IN A      203.0.113.11",
        }, Diff(file.Raw, text));

        var again = new DnsZoneFile(text);
        var back = DnsZoneEditor.Replace(again, Record(again, "mail.example.org", DnsZoneResourceType.A, "203.0.113.25"), 7200,
            new DnsRecordData("203.0.113.25"), Today);
        CollectionAssert.Contains(Diff(text, back), "+mail       7200   IN A      203.0.113.25");
    }

    [TestMethod]
    public void MxGetsItsPriorityAndHostAndTxtItsQuotes()
    {
        var file = Bind();
        var mx = DnsZoneEditor.Replace(file, Record(file, "example.org", DnsZoneResourceType.MX, "mail.example.org."), 3600,
            new DnsRecordData("mx.example.net.", 5), Today);
        CollectionAssert.AreEqual(new[] { SerialBefore, SerialAfter, "-@               IN MX     10 mail", "+@               IN MX     5 mx.example.net." },
            Diff(file.Raw, mx));

        var txt = DnsZoneEditor.Replace(file, Record(file, "_dmarc.example.org", DnsZoneResourceType.TXT, "v=DMARC1; p=quarantine; rua=mailto:dmarc@example.org"),
            3600, new DnsRecordData("v=DMARC1; p=reject; \"quoted\" \\ too"), Today);
        CollectionAssert.AreEqual(new[]
        {
            SerialBefore, SerialAfter,
            "-_dmarc          IN TXT    ( \"v=DMARC1; p=quarantine; \"",
            "-                            \"rua=mailto:dmarc@example.org\" )",
            "+_dmarc          IN TXT    ( \"v=DMARC1; p=reject; \\\"quoted\\\" \\\\ too\" )",
        }, Diff(file.Raw, txt));
        Assert.AreEqual("v=DMARC1; p=reject; \"quoted\" \\ too", new DnsZoneFile(txt).Records.Single(r => r.Name == "_dmarc.example.org").Value);
    }

    [TestMethod]
    public void LongTextIsSplitIntoStringsOf255Bytes()
    {
        var file = Bind();
        var key = "v=DKIM1; k=rsa; p=" + string.Concat(Enumerable.Repeat("MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAü", 9));
        var text = DnsZoneEditor.Replace(file, Record(file, "sel._domainkey.example.org", DnsZoneResourceType.TXT,
            "v=DKIM1; k=rsa; p=MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQC"), 3600, new DnsRecordData(key), Today);
        var line = new DnsZoneFile(text).Records.Single(r => r.Name == "sel._domainkey.example.org");
        Assert.AreEqual(key, line.Value);
        var strings = line.Line!.Data.ToList();
        Assert.AreEqual(2, strings.Count);
        Assert.IsTrue(strings.All(s => s.Quoted && System.Text.Encoding.UTF8.GetByteCount(s.Value) <= 255));
    }

    [TestMethod]
    public void ADeletedOwnerPassesToTheLineAfterIt()
    {
        var file = Bind();
        var text = DnsZoneEditor.Delete(file, Record(file, "example.org", DnsZoneResourceType.A, "203.0.113.10"), Today);
        CollectionAssert.AreEqual(new[] { SerialBefore, SerialAfter, "-@          300  IN A      203.0.113.10" }, Diff(file.Raw, text),
            "the AAAA line's owner, @, is the MX's before it as well");
        var after = new DnsZoneFile(text);
        Assert.AreEqual(file.Records.Count - 1, after.Records.Count);
        Assert.AreEqual("example.org", after.Records.Single(r => r.RecordType == DnsZoneResourceType.AAAA).Name);

        var small = new DnsZoneFile("$ORIGIN example.com.\n$TTL 300\n@ IN SOA ns1 hostmaster 7 2 3 4 5\n@ IN A 192.0.2.1\nwww IN A 192.0.2.2\n    IN AAAA 2001:db8::2 ; www's\n");
        Assert.AreEqual("$ORIGIN example.com.\n$TTL 300\n@ IN SOA ns1 hostmaster 8 2 3 4 5\n@ IN A 192.0.2.1\nwww    IN AAAA 2001:db8::2 ; www's\n",
            DnsZoneEditor.Delete(small, small.Records[2], Today));
    }

    [TestMethod]
    public void ANewRecordGoesAfterItsNameLaidOutAsIt()
    {
        var file = Bind();
        var text = DnsZoneEditor.Add(file, "www.example.org", DnsZoneResourceType.A, 3600, new DnsRecordData("203.0.113.14"), Today);
        CollectionAssert.AreEqual(new[] { SerialBefore, SerialAfter, "+www             IN A      203.0.113.14" }, Diff(file.Raw, text));
        var lines = text.Split('\n').ToList();
        Assert.AreEqual(lines.IndexOf("www             IN A      203.0.113.12    ; round robin") + 1, lines.IndexOf("www             IN A      203.0.113.14"));

        var ftp = DnsZoneEditor.Add(file, "ftp.example.org.", DnsZoneResourceType.CNAME, 300, new DnsRecordData("www.example.org."), Today);
        CollectionAssert.AreEqual(new[] { SerialBefore, SerialAfter, "+ftp         300 IN CNAME  www.example.org." }, Diff(file.Raw, ftp),
            "at the end, laid out as the last record, its TTL just before the class");
        Assert.IsTrue(ftp.EndsWith("\nftp         300 IN CNAME  www.example.org.\n"));

        var apex = DnsZoneEditor.Add(file, "example.org", DnsZoneResourceType.TXT, 3600, new DnsRecordData("google-site-verification=abc"), Today);
        CollectionAssert.Contains(Diff(file.Raw, apex), "+@               IN TXT    \"google-site-verification=abc\"");
        StringAssert.Contains(apex, "\"v=spf1 mx -all\"\n@               IN TXT    \"google-site-verification=abc\"\n", "after its name's records of its type");
        var caa = DnsZoneEditor.Add(file, "example.org", DnsZoneResourceType.SRV, 3600, new DnsRecordData("0 0 443 www.example.org."), Today);
        StringAssert.Contains(caa, "\"letsencrypt.org\"\n@               IN SRV    0 0 443 www.example.org.\n", "else after its name's last");
        var outside = DnsZoneEditor.Add(new DnsZoneFile(DbTestHelper.DnsExampleZoneFile), "new.example.com", DnsZoneResourceType.A, 300,
            new DnsRecordData("203.0.113.50"), Today);
        Assert.IsTrue(outside.Contains("\nnew.example.com. 300 IN A 203.0.113.50\n"), "absolute where the file has no $ORIGIN");
        Assert.IsTrue(outside.Contains("\n1681728880\n"), "a serial that isn't a date goes up by one");
    }

    [TestMethod]
    public void WithoutTtlDirectiveTheNextLineKeepsTheTtlItInherited()
    {
        var file = new DnsZoneFile("$ORIGIN example.com.\n@ 600 IN SOA ns1 hostmaster 1 2 3 4 5\nwww 300 IN A 192.0.2.1\nmail IN A 192.0.2.3\n");
        var changed = DnsZoneEditor.Replace(file, file.Records[1], 60, new DnsRecordData("192.0.2.1"), Today);
        Assert.AreEqual("$ORIGIN example.com.\n@ 600 IN SOA ns1 hostmaster 2 2 3 4 5\nwww 60 IN A 192.0.2.1\nmail 300 IN A 192.0.2.3\n", changed);
        var deleted = DnsZoneEditor.Delete(file, file.Records[1], Today);
        Assert.AreEqual("$ORIGIN example.com.\n@ 600 IN SOA ns1 hostmaster 2 2 3 4 5\nmail 300 IN A 192.0.2.3\n", deleted);
        var added = DnsZoneEditor.Add(file, "www.example.com", DnsZoneResourceType.A, 60, new DnsRecordData("192.0.2.9"), Today);
        Assert.AreEqual("$ORIGIN example.com.\n@ 600 IN SOA ns1 hostmaster 2 2 3 4 5\nwww 300 IN A 192.0.2.1\nwww 60  IN A 192.0.2.9\nmail 300 IN A 192.0.2.3\n", added);
    }

    [TestMethod]
    public void TheSerialGoesUpAsADateOrByOne()
    {
        Assert.AreEqual(2026112800u, DnsZoneEditor.NextSerial(2026112701, Today));
        Assert.AreEqual(2026112800u, DnsZoneEditor.NextSerial(2019010100, Today));
        Assert.AreEqual(2026112806u, DnsZoneEditor.NextSerial(2026112805, Today));
        Assert.AreEqual(2026112900u, DnsZoneEditor.NextSerial(2026112899, Today), "the 100th change of a day runs into the next");
        Assert.AreEqual(2026120101u, DnsZoneEditor.NextSerial(2026120100, Today), "one ahead of today goes up by one");
        Assert.AreEqual(43u, DnsZoneEditor.NextSerial(42, Today));
        Assert.AreEqual(1681728880u, DnsZoneEditor.NextSerial(1681728879, Today));
        Assert.AreEqual(1u, DnsZoneEditor.NextSerial(uint.MaxValue, Today));
    }

    [TestMethod]
    public void TheResolversRoundRobinReplacesTheSetInPlace()
    {
        var file = Bind();
        var text = DnsZoneEditor.ReplaceSet(file, "www.example.org", DnsZoneResourceType.A,
            [new DnsRecordData("203.0.113.12"), new DnsRecordData("203.0.113.13"), new DnsRecordData("203.0.113.14")], Today);
        CollectionAssert.AreEqual(new[]
        {
            SerialBefore, SerialAfter,
            "-www             IN A      203.0.113.11",
            "+www             IN A      203.0.113.13",
            "+www             IN A      203.0.113.14",
        }, Diff(file.Raw, text));

        var fewer = DnsZoneEditor.ReplaceSet(file, "www.example.org", DnsZoneResourceType.A, [new DnsRecordData("203.0.113.12")], Today);
        CollectionAssert.AreEqual(new[] { SerialBefore, SerialAfter, "-www             IN A      203.0.113.11" }, Diff(file.Raw, fewer));

        var mx = DnsZoneEditor.ReplaceSet(file, "example.org.", DnsZoneResourceType.MX,
            [new DnsRecordData("mail.example.org.", 10), new DnsRecordData("backup-mx.example.net.", 30)], Today);
        CollectionAssert.AreEqual(new[]
        {
            SerialBefore, SerialAfter, "-@               IN MX     20 backup-mx.example.net.", "+@               IN MX     30 backup-mx.example.net.",
        }, Diff(file.Raw, mx), "a changed priority is a change");
    }

    [TestMethod]
    public void WhatItCantWriteSafelyIsRefused()
    {
        var file = Bind();
        var soa = file.Records.Single(r => r.RecordType == DnsZoneResourceType.SOA);
        Assert.ThrowsExactly<DnsZoneEditException>(() => DnsZoneEditor.Replace(file, soa, 3600, new DnsRecordData(soa.Value), Today));
        Assert.ThrowsExactly<DnsZoneEditException>(() => DnsZoneEditor.Delete(file, soa, Today));
        // A relative name would read as another one: the editor writes what it was given, absolute.
        var cname = Record(file, "shop.example.org", DnsZoneResourceType.CNAME, "shops.example.net.");
        var error = Assert.ThrowsExactly<DnsZoneEditException>(() => DnsZoneEditor.Replace(file, cname, 3600, new DnsRecordData("shops"), Today));
        StringAssert.Contains(error.Message, "shops.example.org.");
        // A record of another reading of the text: its line may have moved.
        var other = Bind().Records[3];
        Assert.ThrowsExactly<DnsZoneEditException>(() => DnsZoneEditor.Delete(file, other, Today));
        Assert.ThrowsExactly<DnsZoneEditException>(() => DnsZoneEditor.ReplaceSet(file, "nothing.example.org", DnsZoneResourceType.A, [new DnsRecordData("192.0.2.1")], Today));
    }

    [TestMethod]
    public void LineEndingsAndTabsStayTheFilesOwn()
    {
        var file = new DnsZoneFile("$ORIGIN example.com.\r\n$TTL 300\r\n@\tIN\tSOA\tns1 hostmaster 7 2 3 4 5\r\nwww\tIN\tA\t192.0.2.1\r\n");
        var text = DnsZoneEditor.Add(file, "www.example.com", DnsZoneResourceType.A, 300, new DnsRecordData("192.0.2.2"), Today);
        Assert.AreEqual("$ORIGIN example.com.\r\n$TTL 300\r\n@\tIN\tSOA\tns1 hostmaster 8 2 3 4 5\r\nwww\tIN\tA\t192.0.2.1\r\nwww\tIN\tA\t192.0.2.2\r\n", text);
        var noBreak = new DnsZoneFile("$ORIGIN example.com.\n@ 300 IN SOA ns1 hostmaster 7 2 3 4 5");
        Assert.AreEqual("$ORIGIN example.com.\n@ 300 IN SOA ns1 hostmaster 8 2 3 4 5\nwww 300 IN A 192.0.2.2\n",
            DnsZoneEditor.Add(noBreak, "www.example.com", DnsZoneResourceType.A, 300, new DnsRecordData("192.0.2.2"), Today));
    }
}
