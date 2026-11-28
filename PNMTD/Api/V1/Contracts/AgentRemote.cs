using PNMTD.Lib.Agent;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1.Contracts;

// Reboots and agent updates PNMT asks for (docs/fix-run1-plan.md §7.3, §8.3): what a server allows, what waits, and the requests.

/// <summary>
/// What a server allows PNMT beyond its sections (docs/fix-run1-plan.md §7, §8), in its detail: reboots and updates from PNMT, as its
/// hello reports them, each with why it isn't possible now and the line or the window's tab that allows it on the server.
/// </summary>
public sealed record AgentRemoteView(AgentRebootView Reboot, AgentRemoteUpdateView Update);

/// <summary>
/// Reboots (§7.3): <see cref="Capable"/> the agent knows <c>reboot.v1</c>; <see cref="Rights"/> what the machine allows;
/// <see cref="Unavailable"/> why <i>Reboot…</i> is greyed out (null: it isn't); <see cref="Allow"/> what allows reboots on the server;
/// <see cref="NextAt"/> the next allowed time (from the heartbeat; null when reboots are off or allowed at any time), and the server's
/// wall-clock time of it (<see cref="NextText"/>: "today 04:00", "tomorrow 04:00", "Sat 29 Nov 04:00"); the reboot that waits.
/// </summary>
public sealed record AgentRebootView(
    bool Capable,
    RebootRightsSummary? Rights,
    string? Unavailable,
    string Allow,
    DateTime? NextAt,
    string? NextText,
    PendingRebootView? Pending);

/// <summary>The reboot a server waits for (§7.2): when (UTC, and the server's wall-clock time), who asked and why, and once shutdown counts down.</summary>
public sealed record PendingRebootView(Guid RequestId, DateTime At, string AtText, string By, DateTime RequestedAt, string? Reason, DateTime? StartedAt);

/// <summary>
/// Updates from PNMT (§8.3): <see cref="Capable"/> the agent knows <c>update.remote.v1</c>; <see cref="Allowed"/> the machine allows them;
/// <see cref="Version"/> the version PNMT offers the server's platform now; <see cref="Unavailable"/> why <i>Update to x.y.z</i> is greyed
/// out (null: it isn't); the update in progress and the last one that ended.
/// </summary>
public sealed record AgentRemoteUpdateView(
    bool Capable,
    bool Allowed,
    string? Unavailable,
    string Allow,
    string Version,
    AgentRemoteUpdateItem? Current,
    AgentRemoteUpdateItem? Last);

/// <summary>An agent update PNMT asked for (§8.2): from and to, where it is (the agent's steps, then the outcome), who asked, and why it ended so.</summary>
public sealed record AgentRemoteUpdateItem(
    Guid Id,
    Guid SensorId,
    string FromVersion,
    string ToVersion,
    AgentRemoteUpdateState State,
    string? Message,
    string RequestedByName,
    DateTime RequestedAt,
    DateTime StateAt,
    DateTime? FinishedAt);

/// <summary><i>Reboot…</i> (§7.3): why, for the shutdown's message and the logs.</summary>
public sealed record ServerRebootRequest(string? Reason);

/// <summary>When the server reboots: the time it chose (UTC, and its wall-clock time), or within a minute.</summary>
public sealed record ServerRebootResult(Guid RequestId, DateTime At, string AtText, bool Anytime);

/// <summary><i>Update to x.y.z</i> (§8.3): the version the button showed; refused when PNMT offers another one now.</summary>
public sealed record AgentRemoteUpdateRequest(string Version);
