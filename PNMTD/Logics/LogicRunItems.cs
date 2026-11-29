using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PNMTD.Api.V1.Contracts;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// Runs as the API shows them (docs/logic-plan.md §8.4): with their sensor's and host's names, the chain by name and the steps read back.
/// One mapper for the runs' list, a single run, and <i>End now</i>. A sensor or host deleted since shows as "(deleted)".
/// </summary>
public static class LogicRunItems
{
    public const string Deleted = "(deleted)";

    /// <summary>The steps of a run's JSON column; an unreadable one reads as none.</summary>
    public static List<LogicStepResult> Steps(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<List<LogicStepResult>>(json, LogicDefinitions.Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string Write(IReadOnlyList<LogicStepResult> steps) => JsonSerializer.Serialize(steps, LogicDefinitions.Json);

    public static async Task<LogicRunItem> ToItemAsync(PnmtdDbContext db, LogicRunEntity run, CancellationToken ct) =>
        (await ToItemsAsync(db, [run], ct))[0];

    public static async Task<IReadOnlyList<LogicRunItem>> ToItemsAsync(PnmtdDbContext db, IReadOnlyList<LogicRunEntity> runs, CancellationToken ct)
    {
        if (runs.Count == 0)
        {
            return [];
        }
        var sensorIds = runs.Select(r => r.SensorId).Distinct().ToList();
        var hostIds = runs.Select(r => r.HostId).Distinct().ToList();
        var logicIds = runs.SelectMany(r => r.Chain).Append(Guid.Empty).Concat(runs.Select(r => r.LogicId)).Distinct().ToList();
        var sensors = await db.Sensors.AsNoTracking().Where(s => sensorIds.Contains(s.Id)).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var hosts = await db.Hosts.AsNoTracking().Where(h => hostIds.Contains(h.Id)).Select(h => new { h.Id, h.Name }).ToDictionaryAsync(h => h.Id, h => h.Name, ct);
        var logics = await db.Logics.AsNoTracking().Where(l => logicIds.Contains(l.Id)).Select(l => new { l.Id, l.Name, l.Enabled })
            .ToDictionaryAsync(l => l.Id, l => new LogicBrief(l.Id, l.Name, l.Enabled), ct);
        return runs.Select(r => new LogicRunItem(
            r.Id, r.LogicId, r.LogicName, r.SensorId, sensors.GetValueOrDefault(r.SensorId) ?? Deleted, r.HostId, hosts.GetValueOrDefault(r.HostId) ?? Deleted,
            r.EventId, r.EventCode, r.EventMessage, r.EventCreated, r.State, r.Detail, r.Test, r.StartedAt, r.DueAt, r.EndedAt, r.Matches, r.EscalationStep,
            r.Chain.Select(id => logics.GetValueOrDefault(id) ?? new LogicBrief(id, Deleted, false)).ToList(),
            Steps(r.Steps), Steps(r.EndSteps))).ToList();
    }
}
