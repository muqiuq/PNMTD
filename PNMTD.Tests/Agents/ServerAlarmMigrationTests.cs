using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PNMTD.Alarms;
using PNMTD.Models.Db;

namespace PNMTD.Tests.Agents;

/// <summary>
/// The migration FixRun1ServerAlarms (docs/fix-run1-plan.md §5.3, §5.7): each server's seven event switches become its conditions,
/// <i>on</i> as Failure, the login warnings off; the columns go; both platforms get the defaults of §5.3.
/// </summary>
[TestClass]
public sealed class ServerAlarmMigrationTests
{
    [TestMethod]
    public async Task TheSwitchesBecomeConditionsAndTheDefaultsAreThere()
    {
        await using var db = TestDatabases.Empty("pnmtd_test_alarm_upgrade");
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261127002746_Licenses");
        var on = Guid.NewGuid();
        var off = Guid.NewGuid();
        // The agents' required columns get neutral values; the foreign keys aren't checked for these two rows.
        var columns = await db.Database.SqlQueryRaw<Column>("""
            SELECT column_name AS "Name", data_type AS "Type", udt_name AS "Udt" FROM information_schema.columns
            WHERE table_name = 'agents' AND is_nullable = 'NO' AND column_default IS NULL
            """).ToListAsync();
        string Value(Column c) => c.Type switch
        {
            "uuid" => "gen_random_uuid()",
            "boolean" => "false",
            "integer" or "bigint" or "double precision" or "numeric" => "0",
            "timestamp with time zone" => "now()",
            "ARRAY" => $"ARRAY[]::{c.Udt.TrimStart('_')}[]",
            "jsonb" => "jsonb_build_object()",
            "bytea" => "''::bytea",
            _ => "''",
        };
        string Row(Guid id, bool admin, bool failed, int threshold, bool critical, bool key, bool security, int days)
        {
            var values = columns.ToDictionary(c => c.Name, Value);
            values["SensorId"] = $"'{id}'";
            values["AdminLoginEvents"] = admin ? "true" : "false";
            values["FailedLoginEvents"] = failed ? "true" : "false";
            values["FailedLoginThreshold"] = $"{threshold}";
            values["CriticalEvents"] = critical ? "true" : "false";
            values["KeyAddedEvents"] = key ? "true" : "false";
            values["SecurityUpdateEvents"] = security ? "true" : "false";
            values["SecurityUpdateDays"] = $"{days}";
            return $"INSERT INTO agents ({string.Join(", ", values.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", values.Values)});";
        }
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica;"
            + Row(on, admin: false, failed: true, threshold: 7, critical: true, key: true, security: true, days: 14)
            + Row(off, admin: true, failed: false, threshold: 10, critical: false, key: false, security: false, days: 7)
            + "SET session_replication_role = DEFAULT;");
        await migrator.MigrateAsync();

        var rows = await db.Agents.AsNoTracking().Where(a => a.SensorId == on || a.SensorId == off).ToDictionaryAsync(a => a.SensorId, a => a.AlarmSettings);
        var was = ServerAlarmSettings.Read(rows[on]);
        Assert.AreEqual((AlarmLevel.Failure, 7, AlarmLevel.Failure, AlarmLevel.Failure, AlarmLevel.Failure, 14, false),
            (was.FailedLogins, was.FailedLoginThreshold, was.CriticalEntries, was.KeyAdded, was.SecurityUpdates, was.SecurityUpdateDays, was.AdminLogins));
        Assert.AreEqual(AlarmLevel.Off, was.Logins.Level, "the login warnings start off");
        Assert.IsTrue(was.Same(ServerAlarmSettings.FromSwitches(false, true, 7, true, true, true, 14)));
        var none = ServerAlarmSettings.Read(rows[off]);
        Assert.AreEqual((AlarmLevel.Off, AlarmLevel.Off, AlarmLevel.Off, AlarmLevel.Off, true),
            (none.FailedLogins, none.CriticalEntries, none.KeyAdded, none.SecurityUpdates, none.AdminLogins));

        var defaults = await db.AgentSettingDefaults.AsNoTracking().OrderBy(d => d.Platform).ToListAsync();
        Assert.AreEqual(2, defaults.Count);
        Assert.IsTrue(defaults.All(d => ServerAlarmSettings.Read(d.AlarmSettings).Same(ServerAlarmSettings.Defaults) && d.OsUpdatesEnabled && d.HighRiskEvents
            && d.UpdateFailedEvents), "§5.3's last column");
        Assert.AreEqual(AlarmLevel.Warning, ServerAlarmSettings.Defaults.FailedLogins, "new servers: bursts as a warning");
        Assert.AreEqual(AlarmLevel.Failure, ServerAlarmSettings.Defaults.KeyAdded);

        // And back: a condition raised at all is "on".
        await migrator.MigrateAsync("20261127002746_Licenses");
        var back = await db.Database.SqlQueryRaw<Switches>($"""
            SELECT "FailedLoginEvents" AS "Failed", "CriticalEvents" AS "Critical", "AdminLoginEvents" AS "Admin", "FailedLoginThreshold" AS "Threshold"
            FROM agents WHERE "SensorId" = '{on}'
            """).SingleAsync();
        Assert.AreEqual(new Switches(true, true, false, 7), back);
    }

    private sealed record Column(string Name, string Type, string Udt);

    private sealed record Switches(bool Failed, bool Critical, bool Admin, int Threshold);
}
