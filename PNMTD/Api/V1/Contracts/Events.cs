using PNMTD.Lib.Models;

namespace PNMTD.Api.V1.Contracts;

/// <summary>
/// An event as the sensor API stored it. <see cref="Kind"/>: Success (0 to 399), Warning (900 to 999) or Failure
/// (docs/fix-run1-plan.md §3.1); <see cref="Success"/> stays, true for a success only.
/// </summary>
public sealed record EventItem(
    Guid Id,
    DateTime Created,
    int Code,
    bool Success,
    string? Message,
    string? Source,
    Guid SensorId,
    string SensorName,
    Guid HostId,
    string HostName,
    CodeKind Kind = CodeKind.Success);

/// <summary><c>GET /events</c> and <c>/sensors/{id}/events</c>. Sort: created (default -created), code.</summary>
public sealed class EventQuery : PageQuery
{
    public Guid? HostId { get; set; }

    public Guid? SensorId { get; set; }

    /// <summary><c>ok</c>, <c>warning</c> or <c>failed</c> (docs/fix-run1-plan.md §3.1).</summary>
    public string? Status { get; set; }

    public DateTime? From { get; set; }

    public DateTime? To { get; set; }
}

/// <summary><c>GET /events/state-changes</c>: default the last 24 hours, newest first.</summary>
public sealed class StateChangeQuery
{
    public DateTime? From { get; set; }

    public DateTime? To { get; set; }

    public Guid? HostId { get; set; }

    public Guid? SensorId { get; set; }

    /// <summary>At most this many (default 50, at most 500).</summary>
    public int Limit { get; set; } = 50;
}

/// <summary>
/// A sensor turning from one kind of code to another (docs/fix-run1-plan.md §3.3): OK, warning, failed. <see cref="Kind"/> is the
/// new code's. For a recovery to OK, <see cref="FailingSince"/> is when the sensor stopped being OK, and <see cref="DownSeconds"/>
/// how long that lasted.
/// </summary>
public sealed record StateChange(
    DateTime At,
    Guid SensorId,
    string SensorName,
    Guid HostId,
    string HostName,
    int PreviousCode,
    int Code,
    bool Success,
    string? Message,
    DateTime? FailingSince,
    double? DownSeconds,
    CodeKind Kind = CodeKind.Success);
