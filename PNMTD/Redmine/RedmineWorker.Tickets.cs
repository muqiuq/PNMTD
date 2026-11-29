using System.Text.Json;
using System.Text.Json.Nodes;
using PNMTD.Models.Db;

namespace PNMTD.Redmine;

public sealed partial class RedmineWorker
{
    /// <summary>
    /// A new ticket through the one write queue (docs/redmine-queue-outbound-plan.md §3.8), for writers outside Cookie (a logic's action,
    /// docs/logic-plan.md §4.3): the project, the tracker if given, the subject and the description, as Cookie's outbox creates one. Its
    /// number, or null when Redmine didn't say. Throws <see cref="RedmineException"/> when Redmine refuses or fails.
    /// </summary>
    public async Task<int?> CreateTicketAsync(int projectId, int? trackerId, string subject, string description, RedmineLane lane, string purpose,
        string askedBy)
    {
        var fields = new JsonObject { ["project_id"] = projectId, ["subject"] = subject, ["description"] = description };
        if (trackerId is { } tracker)
        {
            fields["tracker_id"] = tracker;
        }
        var id = await RunAsync(new RedmineJobSpec(null, lane, purpose, askedBy, IsWrite: true), async calls =>
        {
            using var created = await calls.WriteAsync(HttpMethod.Post, "/issues.json", new JsonObject { ["issue"] = fields }, "the ticket");
            return created is not null && created.RootElement.TryGetProperty("issue", out var issue) && issue.TryGetProperty("id", out var number)
                && number.ValueKind == JsonValueKind.Number ? number.GetInt32() : (int?)null;
        });
        AfterWrite(null, lane);
        return id;
    }
}
