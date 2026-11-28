using PNMTD.Lib.Models.Enum;

namespace PNMTD.Api.V1.Contracts;

/// <summary>A DNS zone: its records are compared with what the resolvers answer every Interval seconds.</summary>
public sealed record DnsZoneItem(
    Guid Id,
    string ZoneName,
    Ref? Host,
    bool Enabled,
    bool RecordsMatch,
    bool RequiresProcessing,
    bool ForceUpdate,
    int Interval,
    DateTime? LastChecked,
    DateTime? NextCheck,
    int RecordCount,
    int MismatchCount,
    int IgnoredCount);

/// <summary>
/// A zone with its records. <see cref="ZoneVersion"/> names the zone file's text: the record edits send it back and get
/// 409 when the text changed meanwhile. <see cref="DefaultTtl"/>: the <c>$TTL</c> a new record takes. <see cref="Answers"/>:
/// the last check's answers per name and type, taken <see cref="AnswersChecked"/> (docs/fix-run1-plan.md §10.3 to §10.5).
/// </summary>
public sealed record DnsZoneDetail(
    Guid Id,
    string ZoneName,
    Ref? Host,
    bool Enabled,
    bool RecordsMatch,
    bool RequiresProcessing,
    bool ForceUpdate,
    int Interval,
    DateTime? LastChecked,
    DateTime? NextCheck,
    string ZoneFileContent,
    IReadOnlyList<DnsRecord> Records,
    string ZoneVersion,
    int DefaultTtl,
    DateTime? AnswersChecked,
    IReadOnlyList<DnsAnswerSetItem> Answers);

/// <summary>A record of the zone file next to what was resolved; MX with its priority, both sides.</summary>
public sealed record DnsRecord(
    Guid Id,
    string Name,
    DnsZoneResourceType RecordType,
    int Ttl,
    string ReferenceValue,
    string? ActualValue,
    bool IsMatch,
    bool Ignore,
    int FailuresInARow,
    DateTime? Updated,
    int? Priority,
    int? ActualPriority);

/// <summary>
/// The resolvers' answer for one name and type (docs/fix-run1-plan.md §10.4): what accepting writes. <c>Failed</c>: they
/// gave none (an error, a timeout).
/// </summary>
public sealed record DnsAnswerSetItem(string Name, DnsZoneResourceType RecordType, bool Failed, IReadOnlyList<DnsAnswerItem> Answers);

/// <summary>
/// A record of an answer. <see cref="InZoneFile"/>: the zone file has it, equal. <see cref="Extra"/>: no record of the zone
/// file is paired with it, not even as differing: a row "Not in the zone file" (§10.5).
/// </summary>
public sealed record DnsAnswerItem(string Value, int? Priority, bool InZoneFile, bool Extra);

/// <summary>
/// POST and PUT <c>/dns-zones</c>. The zone name comes from the zone file (its SOA record). With a
/// host, the zone reports to a DNS sensor on it. Interval: at least 60 seconds.
/// </summary>
public sealed class DnsZoneRequest
{
    public string? ZoneFileContent { get; init; }

    public Guid? HostId { get; init; }

    public int Interval { get; init; } = 600;

    public bool Enabled { get; init; } = true;
}

/// <summary>
/// <c>PUT /dns-zones/{id}/records/{recordId}</c>: an ignored record is not compared. With <see cref="Ttl"/> or
/// <see cref="Value"/>, the record changes in the zone file (docs/fix-run1-plan.md §10.3), from the
/// <see cref="ZoneVersion"/> the page loaded. Value as in the zone file (MX "10 mail.example.org.", SRV
/// "10 5 5060 sip.example.org.", CAA "0 issue letsencrypt.org"), TXT as the text itself; a name without a dot is in the zone.
/// </summary>
public sealed class DnsRecordRequest
{
    public bool? Ignore { get; init; }

    public int? Ttl { get; init; }

    public string? Value { get; init; }

    public string? ZoneVersion { get; init; }
}

/// <summary>
/// <c>POST /dns-zones/{id}/records</c> (§10.5): <see cref="Name"/> <c>@</c>, relative to the zone or full; the TTL the
/// zone's <c>$TTL</c> by default; the value as <see cref="DnsRecordRequest.Value"/>.
/// </summary>
public sealed class DnsRecordAddRequest
{
    public string? Name { get; init; }

    public DnsZoneResourceType? Type { get; init; }

    public int? Ttl { get; init; }

    public string? Value { get; init; }

    public string? ZoneVersion { get; init; }
}

/// <summary>
/// <c>POST /dns-zones/{id}/records/accept</c> (§10.4): the last check's answer for <see cref="Name"/> and <see cref="Type"/>
/// replaces their records, only with <c>confirmed: true</c>. <see cref="Values"/>: the answer the person saw, as
/// <see cref="DnsAnswerItem.Value"/> with MX's priority first; 409 <c>answer_changed</c> when the last check's differs.
/// </summary>
public sealed class DnsRecordAcceptRequest
{
    public string? Name { get; init; }

    public DnsZoneResourceType? Type { get; init; }

    public bool Confirmed { get; init; }

    public string? ZoneVersion { get; init; }

    public IReadOnlyList<string>? Values { get; init; }
}

/// <summary><c>POST /dns-zones/{id}/lookup</c>: what the resolvers answer now, for the record form (§10.5).</summary>
public sealed class DnsLookupRequest
{
    public string? Name { get; init; }

    public DnsZoneResourceType? Type { get; init; }
}

/// <summary>A lookup's answer; <see cref="Name"/> as asked, absolute without its dot.</summary>
public sealed record DnsLookupResult(string Name, DnsZoneResourceType Type, bool Failed, string? Error, IReadOnlyList<DnsAnswerItem> Answers);

public sealed record DnsLogEntry(Guid Id, DateTime Created, Guid? DnsZoneId, string? ZoneName, DnsZoneLogEntryType EntryType, string Message);
