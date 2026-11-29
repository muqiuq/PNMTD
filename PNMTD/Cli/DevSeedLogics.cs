using PNMTD.Data;
using PNMTD.Logics;
using PNMTD.Models.Db;

namespace PNMTD.Cli;

/// <summary>
/// The seed's logic (docs/logic-plan.md §14, L6): U1, the request, off: when ups-01's battery monitor sends 471, an alert on the NOC board and
/// Pushover to the day's responsible with the fallbacks; when it's over, the box withdrawn and <i>resolved</i> to the same people. Off, so the
/// seed's events never set it going; switching it on in <i>Alerts → Logic</i> shows it at work. After the boards; on an empty table only.
/// </summary>
internal static class DevSeedLogics
{
    public const string Name = "UPS alarm on the wall";

    public static string Seed(PnmtdDbContext db, DateTime now)
    {
        if (db.Logics.Any())
        {
            return "Logics exist already: left as they are.";
        }
        var sensor = (from s in db.Sensors
                      join h in db.Hosts on s.ParentId equals h.Id
                      where h.Name == "ups-01"
                      orderby s.Name == "battery monitor" ? 0 : 1, s.Name
                      select new { s.Id, s.Name, Host = h.Name }).FirstOrDefault();
        var board = db.Boards.OrderBy(b => b.Name == "NOC" ? 0 : 1).ThenBy(b => b.Name).Select(b => new { b.Id, b.Name }).FirstOrDefault();
        if (sensor is null || board is null)
        {
            return "No UPS sensor or no board: no logic seeded.";
        }
        var template = LogicTemplates.All.Single(t => t.Key == "u1");
        var definition = LogicValidator.Normalize(template.Definition with
        {
            Trigger = template.Definition.Trigger with { Scope = new LogicScope { SensorIds = [sensor.Id] } },
            Actions = [.. template.Definition.Actions.Select(a => a.Kind == LogicActionKind.BoardMessage ? a with { BoardIds = [board.Id] } : a)],
        });
        var id = Guid.CreateVersion7(now);
        db.Logics.Add(new LogicEntity
        {
            Id = id, Name = Name, NormalizedName = LogicValidator.Normalized(Name), Description = template.Description, Enabled = false, Position = 0,
            Mode = template.Mode, Definition = LogicDefinitions.Write(definition), CreatedAt = now.AddDays(-2), CreatedByName = "PNMT", UpdatedAt = now.AddDays(-2),
            UpdatedByName = "PNMT",
        });
        db.LogicReferences.AddRange(LogicReferences.Rows(id, definition));
        db.SaveChanges();
        return $"Seeded 1 logic, off: {Name} (U1) on {sensor.Host}/{sensor.Name} and the board {board.Name}.";
    }
}
