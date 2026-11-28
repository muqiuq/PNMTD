using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace PNMTD.Models.Db;

/// <summary>Where an agent update PNMT asked for is (docs/fix-run1-plan.md §8.2): the agent's steps, then its outcome.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentRemoteUpdateState>))]
public enum AgentRemoteUpdateState
{
    /// <summary>Sent; the agent accepted it and started its updater.</summary>
    Requested,

    /// <summary>The agent refused it (<see cref="AgentRemoteUpdateEntity.Message"/> says why): nothing changed on the server.</summary>
    Refused,

    Downloading,

    Verified,

    /// <summary>The updater stopped the service to replace it: the next hello says how it ended.</summary>
    Installing,

    Updated,

    /// <summary>The new version didn't run within 30 seconds: the previous one runs again.</summary>
    RolledBack,

    Failed,

    /// <summary>No outcome within an hour: the agent never reported one (PNMTD gave up waiting).</summary>
    Lost,
}

/// <summary>
/// An agent update PNMT asked for (docs/fix-run1-plan.md §8.2, §8.3), one row per request: what was asked for, by whom, and where it is,
/// as the agent reports it (<c>agent-update-progress</c>, then the next hello's <c>LastUpdate</c>). <see cref="Id"/> is the request id the
/// agent knows, so a rollout (§8.4) follows its servers by it. Goes with its server; kept a year.
/// </summary>
[Table("agent_remote_updates")]
[NotAudited("an update's steps and outcome; asking for it is an entry of its own")]
public class AgentRemoteUpdateEntity
{
    [Key]
    public Guid Id { get; set; }

    public Guid SensorId { get; set; }

    [MaxLength(50)]
    public string FromVersion { get; set; } = "";

    [MaxLength(50)]
    public string ToVersion { get; set; } = "";

    public Guid? RequestedById { get; set; }

    [MaxLength(200)]
    public string RequestedByName { get; set; } = "";

    public DateTime RequestedAt { get; set; }

    public AgentRemoteUpdateState State { get; set; }

    /// <summary>When the state last changed: the ack, a step, the outcome.</summary>
    public DateTime StateAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    /// <summary>The refusal, the failure, or why it was rolled back.</summary>
    [MaxLength(2000)]
    public string? Message { get; set; }

    /// <summary>Ended: refused, updated, rolled back, failed or lost.</summary>
    [NotMapped]
    public bool Finished => State is AgentRemoteUpdateState.Refused or AgentRemoteUpdateState.Updated or AgentRemoteUpdateState.RolledBack
        or AgentRemoteUpdateState.Failed or AgentRemoteUpdateState.Lost;
}
