using System.Text.Json.Serialization;
using PNMTD.Lib.Models.Enum;
using PNMTD.Zabbix;

namespace PNMTD.Api.V1.Contracts;

// The roadboard (docs/roadboard-plan.md §6, §7, §9, §14): its configuration as the admin saves it, the devices and links, and what a
// connected phone gets under /pnmt-road/api. Every element's data is shaped for the phone on the server: numbers, never details.

// --- the configuration (§6) --------------------------------------------------------------------------------------------------------

/// <summary>
/// An element of page 1 (§7.1); each type appears once in the configuration, but <see cref="Text"/>, of which there may be several.
/// <see cref="Problems"/>: the hosts and sensors with errors, as on the dashboard; <see cref="Cookie"/>: Cookie's and Seraph's summary
/// line; <see cref="Text"/>: Markdown written on the admin page.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadElementType>))]
public enum RoadElementType { StatusLine, Errors, Warnings, Zabbix, Redmine, OnDuty, Uplink, Problems, Cookie, Text }

/// <summary>Whether the app lock is up to each device, or required (§5.7, decision 13).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadLockMode>))]
public enum RoadLockMode { Optional, Required }

/// <summary>How a device is locked (§5.7).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadLockKind>))]
public enum RoadLockKind { Off = 0, Pin = 1, PinAndBiometrics = 2 }

/// <summary>Errors and warnings count sensors or the hosts they are on (§7.1).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadCountBy>))]
public enum RoadCountBy { Sensors, Hosts }

/// <summary>Who set the status line (§8).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RoadStatusSource>))]
public enum RoadStatusSource { Person, Cookie }

/// <summary>
/// The roadboard's configuration (§6): the admin's switch, how often a phone polls, the links' and devices' times, whether a device may
/// connect another, the lock, how people are named, page 1's elements in order, and page 2. The devices per person are in .env.
/// </summary>
public sealed record RoadConfig(
    int SchemaVersion,
    bool Enabled,
    int RefreshSeconds,
    int LinkMinutes,
    int UnusedDays,
    int OfflineDays,
    bool DevicesConnectDevices,
    RoadLockMode Lock,
    BoardPeople People,
    IReadOnlyList<RoadElement> Elements,
    RoadPlanSettings Plan,
    RoadBoardMessages? BoardMessages = null);

/// <summary>
/// Board messages from the roadboard (§8.4): on or off, the boards a person may send to, the kinds they may use, and the longest a message
/// shows. Sending also needs <i>Boards: Message</i>.
/// </summary>
public sealed record RoadBoardMessages(bool Enabled, IReadOnlyList<Guid> BoardIds, IReadOnlyList<BoardMessageKind> Kinds, int MaxMinutes)
{
    public static readonly RoadBoardMessages Off = new(false, [],
        [BoardMessageKind.Information, BoardMessageKind.Warning, BoardMessageKind.Maintenance, BoardMessageKind.Success], 15);
}

/// <summary>An element of page 1: its type, on or off, a title (null: the type's), and the type's settings. Its place is its order.</summary>
public sealed record RoadElement(string Id, RoadElementType Type, bool Enabled, string? Title, RoadElementSettings Settings);

/// <summary>An element's settings; each type reads the parts it has (§7.1).</summary>
public sealed record RoadElementSettings(
    Importance? Importance = null,
    RoadCountBy CountBy = RoadCountBy.Sensors,
    ZabbixSeverity? Severity = null,
    IReadOnlyList<string>? Groups = null,
    bool Suppressed = false,
    int? ProjectId = null,
    IReadOnlyList<BoardRedmineTile>? RedmineTiles = null,
    bool Warnings = true,
    bool Messages = false,
    int? Rows = null,
    string? Text = null);

/// <summary>
/// Page 2 (§9.1): on or off, editing one's own column and notes on or off, the days shown around today, how many days back one's own
/// column may be changed (the near past, §9.3), and whether <i>Team</i> shows everyone's column or one's own only (§9.2).
/// </summary>
public sealed record RoadPlanSettings(bool Enabled, bool Edit, int DaysBack, int DaysAhead, int PastDays = 14, bool Team = true);

// --- the admin's API (§14.1) -------------------------------------------------------------------------------------------------------

/// <summary>An element type in the editor's catalog: what it shows, and why it isn't available here.</summary>
public sealed record RoadCatalogEntry(RoadElementType Type, string Label, string Description, bool Available, string? Reason);

/// <summary>
/// <c>GET /roadboard/config</c>: the configuration and its revision, what .env decides (the operator's switch, the devices per person), the
/// address phones use, whether Proxy is set, and the element catalog.
/// </summary>
public sealed record RoadConfigDetail(RoadConfig Config, int Revision, DateTime? UpdatedAt, string? UpdatedByName, bool OperatorEnabled,
    int MaxDevices, string Url, IReadOnlyList<RoadCatalogEntry> Catalog, IReadOnlyList<RoadBoardTarget> Boards, int MessageMaxMinutes);

/// <summary>A board messages can go to, for the settings' picker: whether it is on and shows messages now.</summary>
public sealed record RoadBoardTarget(Guid Id, string Name, bool Usable);

public sealed class RoadConfigRequest
{
    public required RoadConfig Config { get; init; }

    public int Revision { get; init; }
}

public sealed class RoadPreviewRequest
{
    public required RoadConfig Config { get; init; }
}

/// <summary>A device on the admin's list (§12.1).</summary>
public sealed record RoadDeviceAdminItem(Guid Id, Guid UserId, string Person, string Name, DateTime ConnectedAt, string? ConnectedBy,
    DateTime? LastSeenAt, string? LastSeenAddress, string? LastSeenAgent, RoadLockKind Lock);

/// <summary>One's own device, on <i>Your account → Security</i> and on <i>My devices</i>.</summary>
public sealed record RoadDeviceItem(Guid Id, string Name, DateTime ConnectedAt, DateTime? LastSeenAt, string? LastSeenAddress, string? LastSeenAgent,
    RoadLockKind Lock, bool ThisDevice);

/// <summary>The open link: when made and until when (never its code: it is shown once).</summary>
public sealed record RoadLinkInfo(DateTime CreatedAt, DateTime ExpiresAt);

/// <summary>
/// <c>GET /account/roadboard</c>: whether the person can use the roadboard (and why not), the limit, their devices, the open link.
/// </summary>
public sealed record RoadAccount(bool Available, string? Reason, int MaxDevices, IReadOnlyList<RoadDeviceItem> Devices, RoadLinkInfo? OpenLink);

/// <summary>A link just made: shown once.</summary>
public sealed record RoadLinkCreated(string Url, DateTime ValidUntil);

public sealed record RoadRenameRequest(string Name);

/// <summary>The status line as phones show it (§8): empty when <see cref="Text"/> is null.</summary>
public sealed record RoadStatusItem(string? Text, BoardMessageKind Kind, DateTime? Until, RoadStatusSource Source, DateTime? SetAt, string? SetByName);

/// <summary>One of the last changes of the status line, from the audit log.</summary>
public sealed record RoadStatusChange(DateTime At, string By, string Summary);

/// <summary><c>GET /roadboard/status</c>: the line, and its last 20 changes.</summary>
public sealed record RoadStatusDetail(RoadStatusItem Current, IReadOnlyList<RoadStatusChange> History);

/// <summary><c>PUT /roadboard/status</c>: 1–300 characters, a kind, an end (none: until cleared).</summary>
public sealed record RoadStatusRequest(string Text, BoardMessageKind Kind, DateTime? Until);

// --- the device's API (§14.2) ------------------------------------------------------------------------------------------------------

/// <summary><c>GET /pnmt-road/api/link/{code}</c>: whose link it is and until when. Reading it changes nothing (§5.3).</summary>
public sealed record RoadLinkPreview(string Person, DateTime ValidUntil);

public sealed record RoadConnectRequest(string Code, string? Name);

public sealed record RoadConnected(Guid DeviceId, string Name, string Person);

public sealed record RoadDeviceInfo(Guid Id, string Name);

/// <summary>Errors or warnings (§7.1): sensors, and the hosts they are on; <see cref="By"/> says which the phone shows large.</summary>
public sealed record RoadCount(int Sensors, int Hosts, RoadCountBy By = RoadCountBy.Sensors);

/// <summary>A Redmine tile (§7.1), with yesterday's number for the two <i>today</i> tiles.</summary>
public sealed record RoadTile(BoardRedmineTile Tile, string Label, int Value, string? Tone, int? Yesterday);

/// <summary>An element's data on the phone: numbers, never details (§7.1).</summary>
public sealed record RoadElementData(
    string Id,
    RoadElementType Type,
    string Title,
    BoardDataState State,
    string? Message = null,
    DateTime? AsOf = null,
    RoadCount? Count = null,
    BoardZabbix? Zabbix = null,
    IReadOnlyList<RoadTile>? Tiles = null,
    BoardOnDuty? OnDuty = null,
    BoardUplink? Uplink = null,
    RoadStatusItem? Status = null,
    IReadOnlyList<RoadProblemHost>? Hosts = null,
    RoadCoffee? Coffee = null,
    string? Markdown = null);

/// <summary>A host with errors, as on the dashboard (§7.1): its failing and warning sensors, failing first.</summary>
public sealed record RoadProblemHost(string Name, IReadOnlyList<RoadProblemSensor> Sensors);

/// <summary>A sensor with an error: its name, Failing or Warning, since when, and its message when the element shows them.</summary>
public sealed record RoadProblemSensor(string Name, string State, DateTime? Since, string? Message);

/// <summary>How things are, in Cookie's and Seraph's words (the dashboard's summary line), and the overall state behind them.</summary>
public sealed record RoadCoffee(string? Cookie, string? Seraph, string State, string? Reason);

/// <summary>
/// The lock as the device has it (§5.7): its kind, whether the admin requires one, the minutes after which it locks, the challenge for
/// biometrics (one use, valid 24 h, so the app can unlock without a connection), the credential's id, and whether biometrics work here.
/// </summary>
public sealed record RoadLockInfo(RoadLockKind Kind, bool Required, int LockAfterMinutes, string? Challenge, DateTime? ChallengeUntil,
    string? CredentialId, string? RpId, bool BiometricsAvailable);

/// <summary>
/// <c>GET /pnmt-road/api/view</c>: PNMT's name, the person (and their plan code, else their username) and the device, page 1's elements in order with their data (only those the
/// person may see), whether page 2 is there and editable, the times, the versions, and the lock.
/// </summary>
public sealed record RoadView(
    string Title,
    string Person,
    string PersonCode,
    RoadDeviceInfo Device,
    IReadOnlyList<RoadElementData> Elements,
    bool PlanTab,
    bool PlanEdit,
    int RefreshSeconds,
    int OfflineDays,
    bool DevicesConnectDevices,
    DateTime GeneratedAt,
    string TimeZone,
    string AppVersion,
    RoadLockInfo Lock,
    RoadMessaging? Messaging = null);

/// <summary>What this person may send to boards from the phone (§8.4); null when they may not.</summary>
public sealed record RoadMessaging(IReadOnlyList<RoadBoardOption> Boards, IReadOnlyList<BoardMessageKind> Kinds, int MaxMinutes);

public sealed record RoadBoardOption(Guid Id, string Name);

/// <summary><c>POST /pnmt-road/api/messages</c>: to some of the allowed boards, an allowed kind, a title, a text, for minutes.</summary>
public sealed record RoadMessageRequest(IReadOnlyList<Guid> BoardIds, BoardMessageKind Kind, string Title, string? Text, int Minutes);

public sealed record RoadUnlockRequest(string? Pin, PasskeyCredential? Assertion);

/// <summary><c>PUT /pnmt-road/api/lock</c>: the kind, the new PIN, the current one when changing, the minutes, the new credential for biometrics.</summary>
public sealed record RoadLockRequest(RoadLockKind Kind, string? Pin, string? CurrentPin, int LockAfterMinutes, PasskeyCredential? Credential);

public sealed record RoadLockOffRequest(string? CurrentPin);

/// <summary>A person of the plan: their code and colour, and whether it is the device's person.</summary>
public sealed record RoadPerson(Guid Id, string Name, string Code, string? Color, bool Me);

/// <summary>An availability type that can be set.</summary>
public sealed record RoadType(Guid Id, string Name, string Code, string Color, bool DayOff);

public sealed record RoadCell(Guid UserId, Guid TypeId);

public sealed record RoadNote(Guid Id, Guid UserId, string Author, string Text, DateTime ChangedAt, bool Mine);

/// <summary>A count column of the plan (§9.2): its name and minimum, as the admin's plan shows it.</summary>
public sealed record RoadPlanColumn(Guid Id, string Name, int? Minimum);

/// <summary>
/// A day (§9.4): hours or closed, the holiday, the responsible and the fallback (and whether each works that day), the comment, the cells
/// (one's own only when <see cref="RoadPlan.Team"/> is off), the notes, the counts in the order of <see cref="RoadPlan.Columns"/>.
/// </summary>
public sealed record RoadDay(DateOnly Date, string Weekday, bool Closed, string? Holiday, string Hours, Guid? ResponsibleId, Guid? FallbackId,
    string? Comment, IReadOnlyList<RoadCell> Cells, bool Missing, IReadOnlyList<RoadNote> Notes, bool? ResponsibleWorks, bool? FallbackWorks,
    IReadOnlyList<int> Counts);

/// <summary>
/// <c>GET /pnmt-road/api/plan</c>: the plan for a phone, shaped from the availability plan (§9.4). <see cref="Team"/>: everyone's cells, or
/// one's own only.
/// </summary>
public sealed record RoadPlan(DateOnly From, DateOnly To, DateOnly Today, IReadOnlyList<RoadPerson> People, IReadOnlyList<RoadType> Types,
    IReadOnlyList<RoadDay> Days, bool InPlan, bool CanEdit, string ResponsibleLabel, string TimeZone, DateOnly EditFrom, bool Team,
    IReadOnlyList<RoadPlanColumn> Columns);

public sealed record RoadCellChange(DateOnly Date, Guid? TypeId);

/// <summary><c>PUT /pnmt-road/api/plan/cells</c>: one's own column, from today on, at most 62 days.</summary>
public sealed record RoadCellsRequest(IReadOnlyList<RoadCellChange> Cells);
