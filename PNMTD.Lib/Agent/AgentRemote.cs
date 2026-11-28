using System.Text.Json.Serialization;

namespace PNMTD.Lib.Agent;

// Reboots and agent updates PNMT asks for (docs/fix-run1-plan.md §7, §8). PNMT asks; the machine decides: config.yaml on Linux,
// the window's Remote tab (state\remote-policy.json) on Windows. The hello's rights say what it allows, and the agent refuses the
// rest with the line or the tab that would allow it.

/// <summary>
/// <c>reboot</c> (docs/fix-run1-plan.md §7.2), in the hello's rights: whether PNMT may reboot the server, at any time (with a
/// minute's notice) or only at these local times (<c>HH:mm</c>), only on these days (<c>mon</c> … <c>sun</c>; empty: every day).
/// </summary>
public sealed record RebootRightsSummary(bool Allowed, bool Anytime, IReadOnlyList<string> At, IReadOnlyList<string> Days);

/// <summary><c>agent_update.remote</c> (docs/fix-run1-plan.md §8.1), in the hello's rights: whether PNMT may update the agent. Off by default.</summary>
public sealed record RemoteUpdateRightsSummary(bool Allowed);

/// <summary>
/// PNMTD → agent (signed, <c>reboot-request</c>, §7.2): reboot at the next time the machine allows. <see cref="By"/> names the person
/// for the shutdown's message and the logs. The agent acks with the time it chose (<see cref="Ack.At"/>), or refuses.
/// </summary>
public sealed record RebootRequest(Guid RequestId, string By, string? Reason = null);

/// <summary>PNMTD → agent (signed, <c>reboot-cancel</c>, §7.2): the pending reboot goes; <see cref="RequestId"/> null: whichever is pending.</summary>
public sealed record RebootCancelRequest(Guid? RequestId, string By);

/// <summary>
/// The reboot an agent waits for (§7.2): kept in <c>state/reboot.json</c> across restarts, and in each heartbeat until the boot.
/// <see cref="At"/> is the server's local time, with its offset; <see cref="StartedAt"/> is set once the agent ran shutdown.
/// </summary>
public sealed record PendingReboot(Guid RequestId, DateTimeOffset At, string By, DateTimeOffset RequestedAt, string? Reason = null, DateTimeOffset? StartedAt = null);

/// <summary>
/// PNMTD → agent (signed, <c>agent-update</c>, §8.2): install <see cref="Version"/>, the version PNMT offers this platform now. The
/// agent refuses when the machine doesn't allow it or when PNMT's offer changed in between; else it acks and starts its updater
/// outside its own service.
/// </summary>
public sealed record AgentUpdateRequest(Guid RequestId, string Version, string By);

/// <summary>The steps of an update up to the restart (§8.2), in <c>agent-update-progress</c>.</summary>
public static class AgentUpdateSteps
{
    public const string Downloading = "downloading";
    public const string Verified = "verified";
    public const string Installing = "installing";

    public static readonly IReadOnlyList<string> All = [Downloading, Verified, Installing];
}

/// <summary>Agent → PNMTD (<c>agent-update-progress</c>, §8.2): the update PNMT asked for reached a step (<see cref="AgentUpdateSteps"/>).</summary>
public sealed record AgentUpdateProgress(Guid RequestId, string Step);

[JsonConverter(typeof(JsonStringEnumConverter<AgentUpdateOutcome>))]
public enum AgentUpdateOutcome { Updated, RolledBack, Failed }

/// <summary>
/// How the last update PNMT asked for ended (§8.2): kept in <c>state/last-update.json</c> and sent in every hello from then on, so
/// PNMT learns it after the restart: updated, rolled back (the new version didn't run within 30 seconds), or failed (and why).
/// </summary>
public sealed record AgentLastUpdate(Guid RequestId, string From, string To, AgentUpdateOutcome Outcome, string? Reason, DateTimeOffset At);
