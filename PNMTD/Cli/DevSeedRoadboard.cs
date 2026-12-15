using PNMTD.Api.V1.Contracts;
using PNMTD.Auth.Rights;
using PNMTD.Data;
using PNMTD.Models.Db;
using PNMTD.Roadboard;

namespace PNMTD.Cli;

/// <summary>
/// The seed's roadboard (docs/roadboard-plan.md §17): switched on with every element (the two proposed ones too), the Operators with
/// Roadboard: Use, and a status line, so that a phone connected from the account page shows something at once. On an empty table only.
/// </summary>
internal static class DevSeedRoadboard
{
    public static string Seed(PnmtdDbContext db, DateTime now)
    {
        if (db.RoadboardConfig.Any())
        {
            return "The roadboard is configured already: left as it is.";
        }
        var config = RoadboardConfig.Default() with { Enabled = true };
        config = config with { Elements = [.. config.Elements.Select(e => e with { Enabled = true })] };
        db.RoadboardConfig.Add(new RoadboardConfigEntity { Document = RoadboardConfig.Write(config), Revision = 1, UpdatedAt = now, UpdatedByName = "seed" });
        if (!db.GroupRights.Any(r => r.GroupId == GroupEntity.Operators && r.Area == Area.Roadboard))
        {
            db.GroupRights.Add(new GroupRightEntity { GroupId = GroupEntity.Operators, Area = Area.Roadboard, Level = Level.Use });
        }
        db.RoadboardStatus.Add(new RoadboardStatusEntity
        {
            Text = "Planned maintenance of the core switch tonight from 22:00; the VPN may drop for a few minutes.",
            Kind = BoardMessageKind.Maintenance, Until = now.AddDays(1), Source = RoadStatusSource.Person, SetAt = now, SetByName = "Seed",
        });
        db.SaveChanges();
        return "Roadboard: on, every element, Operators with Roadboard: Use, a status line. Connect a phone under Your account → Security.";
    }
}
