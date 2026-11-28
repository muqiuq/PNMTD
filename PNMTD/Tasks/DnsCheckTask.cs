using PNMTD.Lib.Helper;
using MailKit.Net.Imap;
using MailKit;
using PNMTD.Data;
using PNMTD.Mails;
using PNMTD.Models.Db;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using DnsClient;
using System.Net;
using PNMTD.Tasks.Helpers;
using PNMTD.Lib.Models.Enum;
using DnsClient.Protocol;
using PNMTD.Services.DnsZones;
using System.Linq;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Tls;
using PNMTD.Lib.Models;
using PNMTD.Models.Poco.Extensions;

namespace PNMTD.Tasks
{
    public class DnsCheckTask : IHostedService, IDisposable
    {
        private const string DefaultDnsServer = "9.9.9.9";
        private const int NumOfFailuresRequiredBeforeAlarm = 3;

        private readonly ILogger<DnsCheckTask> logger;
        private readonly IServiceProvider services;
        private readonly IConfiguration configuration;
        private Timer _timer;
        private int executionCount;

        public List<string> DnsServers = new List<string>();
        public List<NameServer> DnsNameServers = new List<NameServer>();

        public DnsCheckTask(ILogger<DnsCheckTask> _logger, IServiceProvider services, IConfiguration configuration)
        {
            logger = _logger;
            this.services = services;
            this.configuration = configuration;
        }

        public void Dispose()
        {
            _timer?.Dispose();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("Starting DnsCheckTask");

            if (configuration["dns:server1"] != null)
            {
                DnsServers.Add(configuration["dns:server1"]);
            }

            if (configuration["dns:server2"] != null)
            {
                DnsServers.Add(configuration["dns:server2"]);
            }
            if(DnsServers.Count == 0)
            {
                DnsServers.Add(DefaultDnsServer);
            }

            _timer = new Timer(tryDoWork, null, TimeSpan.Zero,
            TimeSpan.FromSeconds(15));

            return Task.CompletedTask;
        }


        private readonly RunGuard runGuard = new();

        private void tryDoWork(object? state)
        {
            if (!runGuard.TryEnter()) return;
            try
            {
                doWork(state);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "DnsCheckTask");
            }
            finally
            {
                runGuard.Exit();
            }
        }

        private void doWork(object? state)
        {
            using (var dbContext = services.CreateDbContext())
            {
                var count = Interlocked.Increment(ref executionCount);

                UpdateDnsServerConfig(dbContext);

                UpdateZonesThatRequireProcessing(dbContext);

                UpdateMostOutdatedZone(dbContext);

                dbContext.UpdateKeyValueTimestampToNow(Models.Enums.KeyValueKeyEnums.LAST_DNS_CHECK);
            }
        }

        public void UpdateDnsServerConfig(PnmtdDbContext dbContext)
        {
            if (dbContext.TryGetKeyValueByEnumSetIfFailed<string>(Models.Enums.KeyValueKeyEnums.DNS_SERVERS, string.Join(",", DnsServers), out var outDnsServers, readOnly: false))
            {
                DnsNameServers.Clear();
                outDnsServers.Split(",").ToList().ForEach(d => {
                    var dnsServerProvidedByUser = d.Trim();
                    if (IPAddress.TryParse(dnsServerProvidedByUser, out var ip))
                    {
                        DnsNameServers.Add(new NameServer(ip));
                    }
                    else
                    {
                        logger.LogError($"Could not parse IP address out of {dnsServerProvidedByUser}");
                    }
                });
                if (DnsNameServers.Count == 0)
                {
                    DnsNameServers.Add(new NameServer(IPAddress.Parse(DefaultDnsServer)));
                    logger.LogWarning($"No set DNS servers are valid. using default DNS server {DefaultDnsServer}");
                }
            }
        }

        private void UpdateMostOutdatedZone(PnmtdDbContext dbContext)
        {
            var dnsZone = dbContext
                    .DnsZones
                    .Where(d => d.Enabled && (d.NextCheck < Clock.UtcNow || d.ForceUpdate))
                    .OrderBy(d => d.LastChecked)
                    .FirstOrDefault();

            if (dnsZone == null) return;

            var lookup = new LookupClient(DnsNameServers.ToArray());
            CheckZone(dbContext, dnsZone, (name, type) =>
            {
                var result = DnsResolver.Query(lookup, name, type);
                if (result.Failed)
                {
                    logger.LogWarning("{Name} {Type}: {Error}", name, type, result.Error);
                }
                return result;
            });
        }

        /// <summary>
        /// One check of a zone: every name and type it has records of that aren't all ignored, asked once, paired with the
        /// records (<see cref="DnsPairing"/>), and the answers kept for accepting and for the answers the zone file lacks
        /// (docs/fix-run1-plan.md §10.4, §10.5). A differing value fails at once; a missing answer after
        /// <see cref="NumOfFailuresRequiredBeforeAlarm"/> checks in a row. Ignored records are neither asked for nor
        /// written (§10.6). Then the zone's DNS sensor, on a change.
        /// </summary>
        internal static void CheckZone(PnmtdDbContext dbContext, DnsZoneEntity dnsZone, Func<string, DnsZoneResourceType, DnsLookup> resolve)
        {
            var logEntries = new List<DnsZoneLogEntryEntity>();

            var dnsZoneEntries = dbContext.DnsZoneEntries
                .Where(d => d.DnsZoneId == dnsZone.Id)
                .ToList()
                .GroupBy(d => (Name: d.Name.ToLowerInvariant(), d.RecordType))
                .ToList();
            var previous = DnsZoneAnswers.Read(dnsZone.LastAnswers);
            // One time for both: the answers stored at the end carry the check's LastChecked, so the page's "Check now" knows that
            // the answers it shows are this check's, not the previous one's (ForceUpdate is cleared before the lookups).
            var checkedAt = Clock.UtcNow;
            var answers = new DnsZoneAnswers { Checked = checkedAt };
            var extra = 0;

            dnsZone.ForceUpdate = false;
            dnsZone.LastChecked = checkedAt;
            dnsZone.NextCheck = checkedAt.AddSeconds(dnsZone.Interval);

            dbContext.SaveChanges();

            foreach (var set in dnsZoneEntries)
            {
                var entries = set.ToList();
                if (entries.All(e => e.Ignore))
                {
                    continue;
                }
                var (name, type) = (entries[0].Name, set.Key.RecordType);
                var result = resolve(name, type);
                answers.Sets.Add(new DnsAnswerSet { Name = name, Type = type, Failed = result.Failed, Answers = result.Answers.ToList() });
                var pairing = result.Failed ? new DnsPairing([], [], entries, []) : DnsPairing.Of(entries, result.Answers);
                var now = Clock.UtcNow;

                foreach (var (entry, answer) in pairing.Matched.Where(p => !p.Entry.Ignore))
                {
                    entry.ActualValue = answer.Value;
                    entry.ActualPriority = answer.Priority;
                    entry.Updated = now;
                    entry.IsMatch = true;
                    entry.NumOfFailuresInARow = 0;
                }
                foreach (var (entry, answer) in pairing.Differing.Where(p => !p.Entry.Ignore))
                {
                    var actualValueAlreadyWrong = !entry.IsMatch && entry.ActualValue == answer.Value && entry.ActualPriority == answer.Priority;
                    entry.ActualValue = answer.Value;
                    entry.ActualPriority = answer.Priority;
                    entry.Updated = now;
                    entry.IsMatch = false;
                    entry.NumOfFailuresInARow = 0;
                    if (!actualValueAlreadyWrong) logEntries.Add(NewDnsLogEntry(DnsZoneLogEntryType.ENTRY_DISCREPANCY, dnsZone,
                        $"Value mismatch {entry.Name} ({entry.RecordType}) (ref) {DnsRecordValues.Display(type, entry.ReferenceValue, entry.Priority)} != (act) {DnsRecordValues.Display(type, answer.Value, answer.Priority)}"));
                }
                foreach (var entry in pairing.Unanswered.Where(e => !e.Ignore))
                {
                    entry.Updated = now;
                    if (entry.NumOfFailuresInARow < NumOfFailuresRequiredBeforeAlarm)
                    {
                        entry.NumOfFailuresInARow += 1;
                        continue;
                    }
                    if (entry.IsMatch || entry.ActualValue != null) logEntries.Add(NewDnsLogEntry(DnsZoneLogEntryType.ENTRY_DISCREPANCY, dnsZone,
                        result.Failed ? $"Exception while looking up {name} {type}: {result.Error}" : $"Could not resolve {name} {type}"));
                    entry.IsMatch = false;
                    entry.ActualValue = null;
                    entry.ActualPriority = null;
                }
                foreach (var answer in pairing.Extra)
                {
                    extra++;
                    // Logged once, when it appears: the row "Not in the zone file" shows it meanwhile (§10.5).
                    if (previous?.Of(name, type)?.Answers.Contains(answer) != true) logEntries.Add(NewDnsLogEntry(DnsZoneLogEntryType.ENTRY_DISCREPANCY, dnsZone,
                        $"Actual value contains more {name} ({type}) (act) {DnsRecordValues.Display(type, answer.Value, answer.Priority)}"));
                }

                dbContext.SaveChanges();
            }

            dnsZone.LastAnswers = answers.Write();
            dnsZone.RecordsMatch = extra == 0 && dnsZoneEntries.SelectMany(g => g).Where(e => !e.Ignore).All(e => e.IsMatch);

            dbContext.DnsZoneLogEntries.AddRange(logEntries);

            dbContext.SaveChanges();

            CreateOrUpdateSensorEntity(dbContext, dnsZone);

            // The newest 500 stay. v0.12 skipped in insertion order (SQLite's rowid), which deleted the
            // newest entries instead, and PostgreSQL has no order at all without ORDER BY.
            dbContext.DnsZoneLogEntries.RemoveRange(dbContext.DnsZoneLogEntries.Where(d => d.DnsZoneId == dnsZone.Id)
                .OrderByDescending(d => d.Created).Skip(500).ToList());

            dbContext.SaveChanges();
        }

        private static void CreateOrUpdateSensorEntity(PnmtdDbContext dbContext, DnsZoneEntity dnsZone)
        {
            if (dnsZone.HostId == null) return;

            var existingSensor = dbContext.Sensors
                .FirstOrDefault(s => s.ParentId == dnsZone.HostId && s.Type == SensorType.DNS && s.Name == dnsZone.ZoneName);
            if (existingSensor == null)
            {
                existingSensor = new SensorEntity()
                {
                    Created = Clock.UtcNow,
                    Enabled = true,
                    GracePeriod = 0,
                    Id = Guid.NewGuid(),
                    Ignore = false,
                    Interval = 0,
                    Name = dnsZone.ZoneName,
                    ParentId = dnsZone.HostId.Value,
                    Type = SensorType.DNS,
                    TextId = dnsZone.Id.ToString()
                };
                existingSensor.SetNewSecretToken();
                dbContext.Sensors.Add(existingSensor);
                // PNMT's own change to the configuration (docs/audit-redmine-zabbix-plan.md §3.6).
                PNMTD.Audit.AuditLog.Record(dbContext, PNMTD.Audit.AuditEvents.SensorCreated, $"{dnsZone.ZoneName}: the DNS zone's sensor",
                    PNMTD.Audit.AuditWho.System, PNMTD.Audit.AuditTarget.Sensor(existingSensor.Id, dnsZone.ZoneName, dnsZone.HostId));
                dbContext.SaveChanges();
            }

            var currentCode = (dnsZone.RecordsMatch ? PNMTStatusCodes.DNS_OK : PNMTStatusCodes.DNS_FAILED);
            var lastEvent = dbContext.Events
                .Where(e => e.SensorId == existingSensor.Id)
                .OrderByDescending(e => e.Created)
                .FirstOrDefault();

            if (lastEvent == null || lastEvent.Code != currentCode)
            {
                var newEvent = new EventEntity()
                {
                    Code = currentCode,
                    Created = Clock.UtcNow,
                    Id = Guid.NewGuid(),
                    Sensor = existingSensor,
                    SensorId = existingSensor.Id,
                    Source = "DnsCheckTask"
                };
                dbContext.Events.Add(newEvent);
                dbContext.SaveChanges();
            }

        }

        internal static DnsZoneLogEntryEntity NewDnsLogEntry(DnsZoneLogEntryType entryType, DnsZoneEntity dnsZoneEntity, string message)
        {
            return new DnsZoneLogEntryEntity()
            {
                Created = Clock.UtcNow,
                // Its type: v0.12 wrote every entry as ENTRY_DISCREPANCY (docs/fix-run1-plan.md §10.6).
                EntryType = entryType,
                DnsZoneId = dnsZoneEntity.Id,
                Id = Guid.NewGuid(),
                Message = message
            };
        }

        private void UpdateZonesThatRequireProcessing(PnmtdDbContext dbContext)
        {
            var dnsZones = dbContext.DnsZones
                .Include(d => d.DnsZoneEntries)
                .Where(d => d.RequiresProcessing).ToList();

            foreach (var dnsZone in dnsZones)
            {
                try
                {
                    Reprocess(dbContext, dnsZone);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, $"Parse error {dnsZone.Id}");
                }
            }

            dbContext.SaveChanges();
        }

        /// <summary>
        /// The entries made from a zone file that changed (docs/fix-run1-plan.md §10.2, step 3): another zone name starts
        /// over; otherwise <see cref="DnsZoneEntries.Reconcile"/> keeps what it can, and a change is checked at once.
        /// </summary>
        internal static void Reprocess(PnmtdDbContext dbContext, DnsZoneEntity dnsZone)
        {
            var zoneFile = new DnsZoneFile(dnsZone.ZoneFileContent);

            if (zoneFile.Name == null)
            {
                dnsZone.ZoneName = "invalid zone file";
            }
            // if Zone name changed delete all entities
            else if (zoneFile.Name != dnsZone.ZoneName)
            {
                dbContext.DnsZoneEntries.RemoveRange(dnsZone.DnsZoneEntries);
                dnsZone.DnsZoneEntries.Clear();
                dbContext.DnsZoneEntries.AddRange(zoneFile.Records.Select(r => r.ToEntry(dnsZone)).ToList());
                dnsZone.ZoneName = zoneFile.Name;
                dnsZone.LastChecked = Clock.Never;
                dnsZone.LastAnswers = null;
                dnsZone.ForceUpdate = true;
            }
            else if (DnsZoneEntries.Reconcile(dbContext, dnsZone, zoneFile.Records).Any)
            {
                dnsZone.ForceUpdate = true;
            }

            dnsZone.RequiresProcessing = false;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("DnsCheckTask is stopping.");

            _timer?.Change(Timeout.Infinite, 0);

            return Task.CompletedTask;
        }

    }

}
