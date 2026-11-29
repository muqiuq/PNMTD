using Microsoft.EntityFrameworkCore;
using PNMTD.Data;
using PNMTD.Models.Db;

namespace PNMTD.Logics;

/// <summary>
/// The objects a definition names (docs/logic-plan.md §8.5, §12): sensors, hosts, boards, users, groups, responsibilities and checklists, each
/// with the field that names it. Only an action's own kind's fields count (a definition's records are flat). The empty id is a template's
/// blank, not a reference. <c>logic_references</c> is rewritten from these on every save, for <i>Used by</i> and deletion warnings.
/// </summary>
public static class LogicReferences
{
    /// <summary>An object a definition names, and the field (its JSON path) that names it.</summary>
    public sealed record Named(LogicReferenceKind Kind, Guid Id, string Field);

    /// <summary>Every object named, with its field, in the definition's order; an object named twice is here twice.</summary>
    public static IReadOnlyList<Named> Fields(LogicDefinition definition)
    {
        var named = new List<Named>();
        void Add(LogicReferenceKind kind, Guid? id, string field)
        {
            if (id is { } value && value != Guid.Empty)
            {
                named.Add(new Named(kind, value, field));
            }
        }
        var scope = definition.Trigger?.Scope;
        foreach (var id in scope?.SensorIds ?? [])
        {
            Add(LogicReferenceKind.Sensor, id, "definition.trigger.scope.sensorIds");
        }
        foreach (var id in scope?.HostIds ?? [])
        {
            Add(LogicReferenceKind.Host, id, "definition.trigger.scope.hostIds");
        }
        foreach (var id in scope?.ExcludeSensorIds ?? [])
        {
            Add(LogicReferenceKind.Sensor, id, "definition.trigger.scope.excludeSensorIds");
        }
        var conditions = definition.Conditions ?? [];
        for (var i = 0; i < conditions.Count; i++)
        {
            if (conditions[i] is { Kind: LogicConditionKind.Sensor } c)
            {
                Add(LogicReferenceKind.Sensor, c.SensorId, $"definition.conditions[{i}].sensorId");
            }
        }
        foreach (var (list, path) in new[] { (definition.Actions, "actions"), (definition.EndActions, "endActions") })
        {
            var actions = list ?? [];
            for (var i = 0; i < actions.Count; i++)
            {
                if (actions[i] is not { } a)
                {
                    continue;
                }
                var at = $"definition.{path}[{i}]";
                switch (a.Kind)
                {
                    case LogicActionKind.BoardMessage:
                        foreach (var id in a.BoardIds ?? [])
                        {
                            Add(LogicReferenceKind.Board, id, $"{at}.boardIds");
                        }
                        break;
                    case LogicActionKind.SensorEvent:
                        Add(LogicReferenceKind.Sensor, a.SensorId, $"{at}.sensorId");
                        break;
                    case LogicActionKind.ChecklistRun:
                        Add(LogicReferenceKind.Checklist, a.ChecklistId, $"{at}.checklistId");
                        break;
                }
                if (HasWho(a.Kind) && a.Who is { } who)
                {
                    switch (who.Kind)
                    {
                        case LogicWhoKind.Responsibility:
                            Add(LogicReferenceKind.Responsibility, who.Id, $"{at}.who.id");
                            break;
                        case LogicWhoKind.Person:
                            Add(LogicReferenceKind.User, who.Id, $"{at}.who.id");
                            break;
                        case LogicWhoKind.Group:
                            Add(LogicReferenceKind.Group, who.Id, $"{at}.who.id");
                            break;
                    }
                    if (who.Kind != LogicWhoKind.Same)
                    {
                        Add(LogicReferenceKind.User, who.StandInUserId, $"{at}.who.standInUserId");
                        Add(LogicReferenceKind.Group, who.StandInGroupId, $"{at}.who.standInGroupId");
                    }
                }
            }
        }
        return named;
    }

    /// <summary>Every object named, once each.</summary>
    public static IReadOnlyList<(LogicReferenceKind Kind, Guid Id)> Of(LogicDefinition definition) =>
        Fields(definition).Select(n => (n.Kind, n.Id)).Distinct().ToList();

    /// <summary>The kinds of action that reach people (§5): their <see cref="LogicAction.Who"/> counts.</summary>
    public static bool HasWho(LogicActionKind kind) => kind is LogicActionKind.Pushover or LogicActionKind.Email or LogicActionKind.ChecklistRun;

    /// <summary>The rows of <c>logic_references</c> for a logic.</summary>
    public static IEnumerable<LogicReferenceEntity> Rows(Guid logicId, LogicDefinition definition) =>
        Of(definition).Select(r => new LogicReferenceEntity { LogicId = logicId, Kind = r.Kind, TargetId = r.Id });

    /// <summary>
    /// The logic's references replaced by the definition's, in the caller's save: the rows that stay are kept, the others removed and the new
    /// ones added.
    /// </summary>
    public static async Task RewriteAsync(PnmtdDbContext db, Guid logicId, LogicDefinition definition, CancellationToken ct)
    {
        var wanted = Of(definition).ToHashSet();
        var existing = await db.LogicReferences.Where(r => r.LogicId == logicId).ToListAsync(ct);
        db.LogicReferences.RemoveRange(existing.Where(r => !wanted.Contains((r.Kind, r.TargetId))));
        var kept = existing.Select(r => (r.Kind, r.TargetId)).ToHashSet();
        db.LogicReferences.AddRange(wanted.Where(w => !kept.Contains(w))
            .Select(w => new LogicReferenceEntity { LogicId = logicId, Kind = w.Kind, TargetId = w.Id }));
    }
}
