using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Api.V1.Contracts;
using PNMTD.Boards;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Services.Domain;

namespace PNMTD.Logics;

/// <summary>
/// The page's own reads (docs/logic-plan.md §8.1, §8.2): what the editor picks from, with <i>Logic: View</i> only, so an editor without the
/// other areas' rights can still choose people, boards and checklists; and the header's state, without <i>System: Manage</i>.
/// </summary>
public sealed class LogicPageQueries(PnmtdDbContext db, IOptionsMonitor<BoardOptions> boardOptions, SystemService system)
{
    /// <summary>What the editor picks from (§8.2), with <i>Logic: View</i> only.</summary>
    public async Task<LogicPickers> PickersAsync(CancellationToken ct)
    {
        var people = new NotificationPeople(
            await db.Users.AsNoTracking().OrderByDescending(u => u.IsActive).ThenBy(u => u.DisplayName)
                .Select(u => new NotificationPerson(u.Id, u.Username, u.DisplayName, u.IsActive, u.Email != null && u.Email != "",
                    u.PushoverKey != null && u.PushoverKey != ""))
                .ToListAsync(ct),
            await db.Groups.AsNoTracking().OrderBy(g => g.Name).Select(g => new NotificationGroupRef(g.Id, g.Name, g.Members.Count)).ToListAsync(ct));
        var names = await db.Users.AsNoTracking().Select(u => new { u.Id, u.DisplayName }).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var responsibilities = (await db.Responsibilities.AsNoTracking().OrderBy(r => r.Name).Select(r => new { r.Id, r.Name, r.ResponsibleId }).ToListAsync(ct))
            .Select(r => new LogicPickerItem(r.Id, r.Name, r.ResponsibleId is { } id && names.TryGetValue(id, out var n) ? n : "nobody responsible"))
            .ToList();
        var boards = (await db.Boards.AsNoTracking().OrderBy(b => b.Name).Select(b => new { b.Id, b.Name, b.Enabled, b.Layout }).ToListAsync(ct))
            .Select(b => new LogicPickerBoard(b.Id, b.Name, b.Enabled, BoardLayouts.Read(b.Layout).Look.Messages)).ToList();
        var checklists = await db.Checklists.AsNoTracking().Where(c => c.ArchivedAt == null).OrderBy(c => c.Name)
            .Select(c => new LogicPickerItem(c.Id, c.Name, null)).ToListAsync(ct);
        var hosts = await db.Hosts.AsNoTracking().OrderBy(h => h.Name)
            .Select(h => new LogicPickerItem(h.Id, h.Name, h.Enabled ? null : "off")).ToListAsync(ct);
        return new LogicPickers(people, responsibilities, boards, checklists, hosts,
            Math.Clamp(boardOptions.CurrentValue.MessageMaxMinutes, 1, 1440) * 60, Clock.TimeZone.Id);
    }

    /// <summary>The header's state (§8.1): the two tasks, and the <i>Logic</i> sensor's last event.</summary>
    public async Task<LogicStatus> StatusAsync(CancellationToken ct)
    {
        var tasks = await system.TasksAsync(ct);
        var task = tasks.FirstOrDefault(t => t.Key == KeyValueDbExtensions.KeyOf(Models.Enums.KeyValueKeyEnums.LAST_LOGIC_TASK_RUN));
        var notifications = tasks.FirstOrDefault(t => t.Key == KeyValueDbExtensions.KeyOf(Models.Enums.KeyValueKeyEnums.LAST_NOTIFICATION_TASK_RUN));
        var sensorId = await db.Sensors.AsNoTracking()
            .Where(s => s.Type == PNMTD.Lib.Models.Enum.SensorType.SYSTEM && s.Parameters == PNMTD.Services.Events.SystemSensorKeys.Logic)
            .Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        var last = sensorId is { } id
            ? await db.Events.AsNoTracking().Where(e => e.SensorId == id).OrderByDescending(e => e.Created).Select(e => new { e.Code, e.Message }).FirstOrDefaultAsync(ct)
            : null;
        return new LogicStatus(task, notifications, sensorId, last?.Code, last?.Message);
    }
}
