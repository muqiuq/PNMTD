using System.Net;
using DnsClient;
using DnsClient.Protocol;
using PNMTD.Data;
using PNMTD.Lib.Models.Enum;
using PNMTD.Tasks.Helpers;

namespace PNMTD.Services.DnsZones;

/// <summary>
/// Asks the resolvers of the key value DNS_SERVERS (9.9.9.9 by default) for a name's records of one type: DnsCheckTask's
/// checks and the record form's *Look up* (docs/fix-run1-plan.md §10.5). Only answers of the asked type count: an A
/// query's CNAME chain is not an A record.
/// </summary>
public static class DnsResolver
{
    public const string DefaultServer = "9.9.9.9";

    /// <summary>The resolvers DNS_SERVERS lists, comma-separated IP addresses; the default where none is valid.</summary>
    public static List<NameServer> Servers(string? configured, Action<string>? invalid = null)
    {
        var servers = new List<NameServer>();
        foreach (var part in (configured ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(part, out var ip))
            {
                servers.Add(new NameServer(ip));
            }
            else
            {
                invalid?.Invoke(part);
            }
        }
        if (servers.Count == 0)
        {
            servers.Add(new NameServer(IPAddress.Parse(DefaultServer)));
        }
        return servers;
    }

    /// <summary>The resolvers set in the key value, for a lookup outside DnsCheckTask.</summary>
    public static List<NameServer> Servers(PnmtdDbContext db) =>
        Servers(db.TryGetKeyValueByEnum<string>(Models.Enums.KeyValueKeyEnums.DNS_SERVERS, out var configured) ? configured : null);

    public static DnsLookup Query(ILookupClient lookup, string name, DnsZoneResourceType type)
    {
        IDnsQueryResponse response;
        try
        {
            response = lookup.Query(new DnsQuestion(name, type.ToQueryType()), new DnsQueryAndServerOptions
            {
                Retries = 2,
                Timeout = TimeSpan.FromSeconds(5),
                // Look up and Check now want what the resolvers answer now, not what this process kept.
                UseCache = false,
            });
        }
        catch (DnsResponseException ex)
        {
            return DnsLookup.Fail(ex.Message);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException or OperationCanceledException)
        {
            return DnsLookup.Fail(ex.Message);
        }
        if (response.HasError && response.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain)
        {
            return DnsLookup.Fail(response.ErrorMessage);
        }
        return new DnsLookup(false, response.Answers.Select(a => ToAnswer(a, type)).OfType<DnsAnswer>().ToList());
    }

    /// <summary>A resource record as <see cref="DnsZoneFile"/> stores the type's values; null for another type.</summary>
    public static DnsAnswer? ToAnswer(DnsResourceRecord record, DnsZoneResourceType type) => (record, type) switch
    {
        (ARecord a, DnsZoneResourceType.A) => new DnsAnswer(a.Address.ToString()),
        (AaaaRecord a, DnsZoneResourceType.AAAA) => new DnsAnswer(a.Address.ToString()),
        (CNameRecord c, DnsZoneResourceType.CNAME) => new DnsAnswer(c.CanonicalName.Value),
        (NsRecord n, DnsZoneResourceType.NS) => new DnsAnswer(n.NSDName.Value),
        (MxRecord m, DnsZoneResourceType.MX) => new DnsAnswer(m.Exchange.Value, m.Preference),
        (TxtRecord t, DnsZoneResourceType.TXT) => new DnsAnswer(string.Join("", t.Text)),
        (SoaRecord s, DnsZoneResourceType.SOA) => new DnsAnswer($"{s.MName.Value} {s.RName.Value} {s.Serial} {s.Refresh} {s.Retry} {s.Expire} {s.Minimum}"),
        (SrvRecord s, DnsZoneResourceType.SRV) => new DnsAnswer($"{s.Priority} {s.Weight} {s.Port} {s.Target.Value}"),
        (PtrRecord p, DnsZoneResourceType.PTR) => new DnsAnswer(p.PtrDomainName.Value),
        (CaaRecord c, DnsZoneResourceType.CAA) => new DnsAnswer($"{c.Flags} {c.Tag.ToLowerInvariant()} {DnsRecordValues.Quote(c.Value)}"),
        _ => null,
    };
}

/// <summary>The record form's lookups (docs/fix-run1-plan.md §10.5), replaced in the tests: they never ask a real resolver.</summary>
public interface IDnsLookups
{
    DnsLookup Query(IReadOnlyList<NameServer> servers, string name, DnsZoneResourceType type);
}

public sealed class DnsLookups : IDnsLookups
{
    public DnsLookup Query(IReadOnlyList<NameServer> servers, string name, DnsZoneResourceType type) =>
        DnsResolver.Query(new LookupClient(servers.ToArray()), name, type);
}
