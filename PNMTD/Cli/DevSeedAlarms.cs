using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PNMTD.Agents;
using PNMTD.Alarms;
using PNMTD.Data;
using PNMTD.Lib.Agent;
using PNMTD.Lib.Models;
using PNMTD.Mikrotik;
using PNMTD.Models.Db;
using PNMTD.OsUpdates;

namespace PNMTD.Cli;

/// <summary>
/// The seed's open alarms (docs/fix-run1-plan.md §5.2, §6.2), raised through the alarm service as the agents' batches and the poll
/// raise them, and each sensor's condition written right after by its type's writer, so its newest event is what its alarms say:
/// <list type="bullet">
/// <item>web-01: the burst of failed logins at root from 203.0.113.9 and www's sudo, not in sudoers (964), and deploy's logins from the
///   CI runner (968, three of them), its login warnings on except the admins' network 10.0.4.0/24;</item>
/// <item>backup-srv: the burst at administrator from 203.0.113.9 (954);</item>
/// <item>office-lugano-gw: admin's WinBox login (944), its login warnings on.</item>
/// </list>
/// All warnings, so the six sensors failing now stay six (the browser tests acknowledge these).
/// </summary>
internal static class DevSeedAlarms
{
    public static int Seed(Func<PnmtdDbContext> database, IConfiguration configuration, DateTime now)
    {
        var agentOptions = configuration.GetSection(AgentOptions.Section).Get<AgentOptions>() ?? new AgentOptions();
        var osUpdateOptions = configuration.GetSection(OsUpdatesOptions.Section).Get<OsUpdatesOptions>() ?? new OsUpdatesOptions();
        var alarms = new SensorAlarmService([new ServerConditions(new Fixed<AgentOptions>(agentOptions), new Fixed<OsUpdatesOptions>(osUpdateOptions)),
            new RouterConditions()]);
        using var db = database();
        var count = 0;

        var web = Server(db, "web-01", AgentPlatform.Linux);
        if (web is not null)
        {
            web.AlarmSettings = (ServerAlarmSettings.Defaults with
            {
                Logins = new LoginAlarmSettings { Level = AlarmLevel.Warning, ExceptNetworks = ["10.0.4.0/24"] },
            }).Serialize();
            count += Raise(db, alarms, web.SensorId, now, [
                (new AlarmRaise(SensorAlarmKinds.FailedLogins, "source:203.0.113.9", AlarmLevel.Warning, PNMTStatusCodes.LINUX_LOGIN_FAILURES_WARNING,
                    "Failed logins from 203.0.113.9: at least 10 in 10 min (users: root)"), now.AddDays(-2), now.AddDays(-2)),
                (new AlarmRaise(SensorAlarmKinds.FailedLogins, "sudoers:www", AlarmLevel.Warning, PNMTStatusCodes.LINUX_LOGIN_FAILURES_WARNING,
                    "www: not in sudoers (sudo on pts/2)"), now.AddDays(-1).AddHours(-1), now.AddDays(-1).AddHours(-1)),
                (new AlarmRaise(SensorAlarmKinds.Login, "ok|deploy|10.0.5.12", AlarmLevel.Warning, PNMTStatusCodes.LINUX_LOGIN_WARNING,
                    "deploy logged in from 10.0.5.12 via SSH (admin)", 3), now.AddDays(-2).AddHours(-6), now.AddHours(-6)),
            ]);
        }
        if (Server(db, "backup-srv", AgentPlatform.Windows) is { } backup)
        {
            count += Raise(db, alarms, backup.SensorId, now, [
                (new AlarmRaise(SensorAlarmKinds.FailedLogins, "source:203.0.113.9", AlarmLevel.Warning, PNMTStatusCodes.WINDOWS_LOGIN_FAILURES_WARNING,
                    "Failed logins from 203.0.113.9: at least 10 in 10 min (users: administrator)"), now.AddHours(-1), now.AddHours(-1)),
            ]);
        }
        var lugano = db.MikrotikRouters.Include(r => r.Sensor).SingleOrDefault(r => r.Sensor.Parent.Name == "office-lugano-gw");
        if (lugano is not null)
        {
            lugano.LoginAlarms = new RouterLoginAlarmSettings { Level = AlarmLevel.Warning }.Serialize();
            count += Raise(db, alarms, lugano.SensorId, now, [
                (new AlarmRaise(SensorAlarmKinds.Login, "ok|admin|10.0.4.17", AlarmLevel.Warning, PNMTStatusCodes.MIKROTIK_LOGIN_WARNING,
                    "admin logged in from 10.0.4.17 via winbox"), now.AddHours(-3), now.AddHours(-3)),
            ]);
        }
        return count;
    }

    private static AgentEntity? Server(PnmtdDbContext db, string host, AgentPlatform platform) =>
        db.Agents.SingleOrDefault(a => a.Platform == platform && a.Sensor.Parent.Name == host);

    /// <summary>Raises the alarms in one transaction, dated as they happened, then writes the sensor's condition as the raising code does.</summary>
    private static int Raise(PnmtdDbContext db, SensorAlarmService alarms, Guid sensorId, DateTime now,
        IReadOnlyList<(AlarmRaise Raise, DateTime RaisedAt, DateTime LastSeenAt)> raises)
    {
        using var transaction = db.Database.BeginTransaction();
        foreach (var (raise, raisedAt, lastSeenAt) in raises)
        {
            var (alarm, _) = SensorAlarmService.RaiseAsync(db, sensorId, raise, CancellationToken.None).GetAwaiter().GetResult();
            alarm.RaisedAt = raisedAt;
            alarm.LastSeenAt = lastSeenAt < now ? lastSeenAt : now;
        }
        db.SaveChanges();
        alarms.WriteConditionAsync(db, sensorId, null, CancellationToken.None).GetAwaiter().GetResult();
        db.SaveChanges();
        transaction.Commit();
        return raises.Count;
    }

    /// <summary>Options as the app reads them, without the host's container.</summary>
    private sealed class Fixed<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
