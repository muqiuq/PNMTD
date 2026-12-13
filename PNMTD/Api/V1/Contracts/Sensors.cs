using PNMTD.Lib.Models.Enum;

namespace PNMTD.Api.V1.Contracts;

/// <summary>A sensor with its current state, as lists and the host page show it.</summary>
public sealed record SensorSummary(
    Guid Id,
    string Name,
    SensorType Type,
    bool Enabled,
    bool Ignore,
    SensorState State,
    int? LastCode,
    string? LastMessage,
    DateTime? LastEventAt,
    DateTime? FailingSince,
    int ChildCount);

/// <summary>A row of <c>GET /sensors</c>.</summary>
public sealed record SensorListItem(
    Guid Id,
    Ref Host,
    Guid? ParentSensorId,
    string Name,
    SensorType Type,
    bool Enabled,
    bool Ignore,
    SensorState State,
    int? LastCode,
    string? LastMessage,
    DateTime? LastEventAt,
    DateTime? FailingSince,
    Importance? Importance = null,
    Importance EffectiveImportance = Importance.Normal);

/// <summary>
/// <c>GET /sensors/{id}</c>. <see cref="Integration"/> (tokens and URLs) is null for a Viewer.
/// <see cref="ParentSensorId"/> is the ENCAPSULADED sensor that created this one; <see cref="Children"/>
/// the sensors an ENCAPSULADED sensor created. <see cref="Acknowledgeable"/>, <see cref="AcknowledgeCode"/> and
/// <see cref="AcknowledgeMessage"/>: what acknowledging writes (docs/fix-run1-plan.md §4.2), for the types that can be acknowledged.
/// </summary>
public sealed record SensorDetail(
    Guid Id,
    Ref Host,
    Guid? ParentSensorId,
    string Name,
    SensorType Type,
    bool Enabled,
    bool Ignore,
    int Interval,
    int GracePeriod,
    string? Parameters,
    string? TextId,
    string? Status,
    DateTime Created,
    SensorState State,
    int? LastCode,
    string? LastMessage,
    DateTime? LastEventAt,
    DateTime? FailingSince,
    double? Uptime24Hours,
    double? Uptime30Days,
    UptimeSeries Days,
    IReadOnlyList<SensorSummary> Children,
    SensorIntegration? Integration,
    string? Notes = null,
    UdpNodeDetail? Udp = null,
    MikrotikRouterDetail? Mikrotik = null,
    Importance? Importance = null,
    Importance EffectiveImportance = Importance.Normal,
    ZabbixSensorDetail? Zabbix = null,
    CertificateSensorSummary? Certificate = null,
    AdvancedSensorDetail? Advanced = null,
    LicenseSensorSummary? License = null,
    IReadOnlyList<LinkedItemSummary>? LinkedItems = null,
    bool Acknowledgeable = false,
    int AcknowledgeCode = PNMTD.Lib.Models.PNMTStatusCodes.ACKNOWLEDGED,
    string AcknowledgeMessage = PNMTD.Models.Db.SensorEntity.DefaultAcknowledgeMessage);

/// <summary>
/// How an application reports: <c>{WriteUrl}/{code}/{message}</c> (GET) or a POST of the message to
/// <c>{WriteUrl}/{code}</c>; <c>{ReadUrl}</c> returns the last state. The base is PublicBaseUrl,
/// or the address of the request. An ADVANCED sensor's app POSTs its JSON to <c>{ReportUrl}</c> with the write token in
/// <c>Authorization: Bearer</c> (docs/advanced-sensor-plan.md §4.1).
/// </summary>
public sealed record SensorIntegration(string WriteToken, string? ReadToken, string WriteUrl, string? ReadUrl, UdpSecrets? Udp = null,
    string? ReportUrl = null);

/// <summary>
/// <c>POST /sensors/{id}/host</c> (docs/more-features-2-plan.md §1): the host the sensor moves to. Its ENCAPSULADED children, and a
/// server's diagnostics sensors, move with it.
/// </summary>
public sealed class SensorHostRequest
{
    public Guid HostId { get; init; }
}

/// <summary>
/// POST and PUT <c>/sensors</c>. The type cannot be DNS (DnsCheckTask creates those), and a DNS
/// sensor takes only Enabled and Ignore. Parameters by type: PING the target, VALUECHECK and
/// HEARTBEAT_VALUECHECK a regular expression, ONE/ALL_WITHIN_TIMESPAN a descriptor ("daily 8").
/// </summary>
public sealed class SensorRequest
{
    public Guid HostId { get; init; }

    public SensorType Type { get; init; } = SensorType.SIMPLE;

    public string? Name { get; init; }

    public bool Enabled { get; init; } = true;

    public bool Ignore { get; init; }

    /// <summary>Seconds: the expected report interval (heartbeats) or the check interval (ping).</summary>
    public int Interval { get; init; }

    /// <summary>Seconds a heartbeat may be late before it counts as missing.</summary>
    public int GracePeriod { get; init; }

    public string? Parameters { get; init; }

    public string? TextId { get; init; }

    /// <summary>Free text for every type, at most 4000 characters (docs/udp-iot-plan.md §4.1).</summary>
    public string? Notes { get; init; }

    /// <summary>A UDP_NODE's protocol settings (docs/udp-iot-plan.md §5); ignored for other types.</summary>
    public UdpNodeRequest? Udp { get; init; }

    /// <summary>A MIKROTIK router's settings (docs/mikrotik-plan.md §10); ignored for other types.</summary>
    public MikrotikRouterRequest? Mikrotik { get; init; }

    /// <summary>Null: the host's (docs/ai-operations-plan.md §11.1).</summary>
    public Importance? Importance { get; init; }

    /// <summary>A ZABBIX sensor's Zabbix host and rules (docs/audit-redmine-zabbix-plan.md §7.7); ignored for other types.</summary>
    public ZabbixSensorRequest? Zabbix { get; init; }

    /// <summary>An SSL_CERTIFICATE sensor's trust and rules (docs/ssl-certificate-plan.md §6.2); its host:port is Parameters. Ignored for other types.</summary>
    public CertificateSensorRequest? Certificate { get; init; }

    /// <summary>An ADVANCED sensor's setting (docs/advanced-sensor-plan.md §8.2); ignored for other types.</summary>
    public AdvancedSensorRequest? Advanced { get; init; }

    /// <summary>
    /// Whether a person may acknowledge the sensor (docs/fix-run1-plan.md §4.2): SIMPLE, VALUECHECK, HEARTBEAT and HEARTBEAT_VALUECHECK only;
    /// false for the other types. Left out: unchanged (false for a new sensor).
    /// </summary>
    public bool? Acknowledgeable { get; init; }

    /// <summary>The code an acknowledgement writes, 0 to 399. Left out: unchanged (201 for a new sensor).</summary>
    public int? AcknowledgeCode { get; init; }

    /// <summary>The start of its message, 1 to 200 characters: "Acknowledged". Left out: unchanged.</summary>
    public string? AcknowledgeMessage { get; init; }
}

/// <summary>
/// <c>POST /sensors/{id}/acknowledge</c> (docs/fix-run1-plan.md §4.2): <c>confirmed: true</c> after the person saw the dialog, and an
/// optional note for the message, at most 500 characters.
/// </summary>
public sealed class SensorAcknowledgeRequest
{
    public string? Note { get; init; }

    public bool Confirmed { get; init; }
}

/// <summary><c>POST /sensors/{id}/tokens/rotate</c>: which tokens get new values. The old URLs stop working at once.</summary>
public sealed class RotateTokensRequest
{
    public bool Write { get; init; } = true;

    public bool Read { get; init; } = true;
}

/// <summary><c>POST /sensors/lookup</c>: a write or read token, in the body so it stays out of access logs.</summary>
public sealed class TokenLookupRequest
{
    public string? Token { get; init; }
}

/// <summary>Which sensor a token belongs to, and whether it is its write or its read token.</summary>
public sealed record TokenLookupResult(Guid SensorId, string SensorName, Ref Host, string Matched);

/// <summary><c>GET /sensors</c>. Sort: name (default), host, state (failing first), type, lastEvent.</summary>
public sealed class SensorQuery : PageQuery
{
    public Guid? HostId { get; set; }

    public SensorType? Type { get; set; }

    public SensorState? State { get; set; }

    /// <summary>The effective importance: the sensor's own, or its host's.</summary>
    public Importance? Importance { get; set; }
}
