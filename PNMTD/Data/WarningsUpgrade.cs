using Microsoft.EntityFrameworkCore;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Models;
using PNMTD.Services.Domain;

namespace PNMTD.Data;

/// <summary>
/// The upgrade to the Warning state (docs/fix-run1-plan.md §3.5): once, when the migration adds the notification rules' <i>Warnings</i>
/// switch to an existing database, the log says how many sensors had a code from 900 to 999 in the last 90 days. They turn from
/// Failing to Warning, and their notifications stop until a rule that covers them has <i>Warnings</i> on.
/// </summary>
public static class WarningsUpgrade
{
    /// <summary>Before migrating: the rules exist and have no <c>Warnings</c> column yet. A new database has nothing to tell.</summary>
    public static bool Pending(PnmtdDbContext db) => db.Database.SqlQuery<bool>($"""
        SELECT to_regclass('notificationrules') IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = 'notificationrules' AND column_name = 'Warnings') AS "Value"
        """).AsEnumerable().Single();

    public static int Count(PnmtdDbContext db)
    {
        var since = Clock.UtcNow.AddDays(-NotificationManagerService.WarningDays);
        return db.Events.AsNoTracking()
            .Where(e => e.Code >= StatusCodeRules.WarningMin && e.Code <= StatusCodeRules.WarningMax && e.Created >= since)
            .Select(e => e.SensorId).Distinct().Count();
    }

    public static void Log(PnmtdDbContext db, ILogger logger)
    {
        var count = Count(db);
        if (count == 0)
        {
            logger.LogInformation("Codes from 900 to 999 are warnings now, not failures; no sensor had one in the last {Days} days.",
                NotificationManagerService.WarningDays);
            return;
        }
        logger.LogWarning("Codes from 900 to 999 are warnings now, not failures: {Count} sensor(s) had one in the last {Days} days. They show " +
            "Warning instead of Failing, and their warnings are sent only by notification rules with Warnings switched on; Notifications → " +
            "Manager lists them.", count, NotificationManagerService.WarningDays);
    }
}
