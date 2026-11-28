using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PNMTD.Agents;
using PNMTD.Api.V1.Contracts;
using PNMTD.Auth;
using PNMTD.Auth.Rights;
using PNMTD.Models.Db;

namespace PNMTD.Api.V1;

/// <summary>
/// Reboots and agent updates PNMT asks a server for (docs/fix-run1-plan.md §7.3, §8.3, §11), where the machine allows them: asking for a
/// reboot at the server's next allowed time and cancelling it (Servers: Run), and updating its agent to the version PNMT offers (Servers:
/// Manage). Each refuses with 409 and the reason: an older agent, a machine that doesn't allow it (with the line that would), offline,
/// or the agent's own refusal. Audited.
/// </summary>
[Route("api/v1/agents/servers")]
[Authorize]
public sealed class AgentRemoteController(ServerReboots reboots, AgentRemoteUpdates updates) : V1ControllerBase
{
    /// <summary><i>Reboot…</i>: the server reboots at its next allowed time (or within a minute, where it allows any time); answers when.</summary>
    [HttpPost("{id:guid}/reboot")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.ServerRebootRequested)]
    public async Task<ActionResult<ServerRebootResult>> Reboot(Guid id, ServerRebootRequest request, CancellationToken ct) =>
        await reboots.RequestAsync(id, request.Reason, Requester(), ct);

    /// <summary>Cancels the reboot that waits, a countdown included.</summary>
    [HttpPost("{id:guid}/reboot/cancel")]
    [RequireRight(Area.Servers, Level.Run)]
    [Audit(AuditEvents.ServerRebootCancelled)]
    public async Task<IActionResult> CancelReboot(Guid id, CancellationToken ct)
    {
        await reboots.CancelAsync(id, Requester(), ct);
        return NoContent();
    }

    /// <summary>
    /// <i>Update to x.y.z</i>: the agent updates itself to the version PNMT offers its platform (the one named, or 409
    /// <c>version_not_offered</c>). Answers the request, whose steps and outcome the server's detail shows; a refusal by the agent is 409.
    /// </summary>
    [HttpPost("{id:guid}/agent-update")]
    [RequireRight(Area.Servers, Level.Manage)]
    [Audit(AuditEvents.AgentUpdateRequested)]
    public async Task<ActionResult<AgentRemoteUpdateItem>> Update(Guid id, AgentRemoteUpdateRequest request, CancellationToken ct)
    {
        new ApiValidator().Check(!string.IsNullOrWhiteSpace(request.Version) && request.Version.Length <= 50, "version", "The version the agent should get.").ThrowIfInvalid();
        var row = await updates.RequestAsync(id, request.Version.Trim(), Requester(), ct);
        if (row.State is AgentRemoteUpdateState.Refused or AgentRemoteUpdateState.Lost)
        {
            throw ApiException.Conflict(row.State == AgentRemoteUpdateState.Refused ? "agent_refused" : "agent_timeout", $"The server didn't start it: {row.Message}");
        }
        return AgentRemoteRules.Item(row);
    }

    /// <summary>"Anna Muster (amuster)": the agent's log and shutdown's message name the person.</summary>
    private AgentRequester Requester()
    {
        var name = User.Identity?.Name ?? "?";
        var display = User.FindFirst(SessionClaims.DisplayName)?.Value;
        return new AgentRequester(User.UserId(), string.IsNullOrWhiteSpace(display) || display == name ? name : $"{display} ({name})", AuditWho.From(HttpContext));
    }
}
