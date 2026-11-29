using PNMTD.Tasks.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PNMTD.Data;
using PNMTD.Lib.Helper;
using PNMTD.Lib.Logic;
using PNMTD.Lib.Models;
using PNMTD.Lib.Models.Enum;
using PNMTD.Lib.Models.Poco;
using PNMTD.Logics;
using PNMTD.Models.Db;
using PNMTD.Models.Helper;
using PNMTD.Models.Poco;
using PNMTD.Models.Poco.Extensions;
using PNMTD.Notifications;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PNMTD.Tasks
{
    /// <summary>
    /// The alerts of the notification rules, every 10 seconds (<see cref="RunOnce"/>); and on a second timer of its own, with a guard of
    /// its own, the notifications to people about their own work (docs/knowledge-base-extensions-plan.md §10.5): the two never wait for
    /// each other, so a slow mail server for a person's e-mail never delays an alert. Once it has decided every rule for an event, it hands
    /// the event over to logic (docs/logic-plan.md §6) and nudges the logic task.
    /// </summary>
    public class NotificationTask : IHostedService, IDisposable
    {
        private readonly ILogger<NotificationTask> logger;
        private readonly IServiceProvider services;
        private readonly IConfiguration configuration;
        private Timer _timer;
        private Timer? userTimer;
        private int executionCount;
        private readonly NotificationService notificationService;
        private readonly NotificationRecipients recipients;
        private readonly UserNotifications userNotifications;
        private readonly LogicCatalog logicCatalog;
        private LogicTask? logicTask;

        public NotificationTask(ILogger<NotificationTask> _logger,
            IServiceProvider services,
            IConfiguration configuration,
            NotificationService service,
            NotificationRecipients recipients,
            UserNotifications userNotifications,
            LogicCatalog logicCatalog)
        {
            logger = _logger;
            this.services = services;
            this.configuration = configuration;
            this.notificationService = service;
            this.recipients = recipients;
            this.userNotifications = userNotifications;
            this.logicCatalog = logicCatalog;
        }

        // Logic (docs/logic-plan.md §6) only ever adds: a failure of its part is logged and never stops an alert.

        private bool LogicsOn()
        {
            try
            {
                return logicCatalog.AnyAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Logic: the catalog could not be read; nothing is handed over in this run");
                return false;
            }
        }

        private HashSet<Guid> ToHandOver(PnmtdDbContext db, IReadOnlyCollection<EventEntity> events)
        {
            try
            {
                return LogicHandover.Eligible(db, logicCatalog, events);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Logic: which events to hand over could not be decided; none in this run");
                return [];
            }
        }

        /// <summary>The logic task runs now rather than at its next tick; resolved on first use, so the alerts never depend on it.</summary>
        private void NudgeLogic()
        {
            try
            {
                (logicTask ??= services.GetRequiredService<LogicTask>()).Nudge();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Logic: the logic task could not be nudged; it takes the hand-over at its next tick");
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
            userTimer?.Dispose();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("Starting NotificationTask");

            _timer = new Timer(tryDoWork, null, TimeSpan.Zero,
            TimeSpan.FromSeconds(10));

            var userInterval = Math.Max(5, configuration.GetValue($"{UserNotificationOptions.Section}:IntervalSeconds", 30));
            userTimer = new Timer(tryUserWork, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(userInterval));

            return Task.CompletedTask;
        }

        private readonly RunGuard userGuard = new();

        private void tryUserWork(object? state)
        {
            if (!userGuard.TryEnter()) return;
            try
            {
                RunUserNotificationsOnceAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "NotificationTask: the notifications to people");
            }
            finally
            {
                userGuard.Exit();
            }
        }

        /// <summary>One run of the second timer: the notifications to people that are due. The tests call it directly.</summary>
        internal Task<int> RunUserNotificationsOnceAsync(CancellationToken ct = default) => userNotifications.RunOnceAsync(ct);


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
                logger.LogError(ex, "NotificiationService DoWork Exception");
            }
            finally
            {
                runGuard.Exit();
            }
        }

        private void doWork(object? state) => RunOnce();

        /// <summary>
        /// One run: the pending notifications of the last 30 minutes, evaluated, sent and recorded, and the events handed over to logic
        /// (docs/logic-plan.md §6). The tests call it directly.
        /// </summary>
        internal void RunOnce()
        {
            using (var dbContext = services.CreateDbContext())
            {
                var count = Interlocked.Increment(ref executionCount);

                IList<PendingNotification> allPendingNotifications;

                // docs/logic-plan.md §6: with a logic on, the events no rule covers come too, to be handed over once; with none, nothing.
                var logicsOn = LogicsOn();
                var uncovered = logicsOn ? new List<EventEntity>() : null;

                allPendingNotifications = dbContext.GetAllPendingNotificationsForLastMinutes(uncovered: uncovered);

                // Whom each rule reaches (docs/notification-recipients-plan.md §5): once per rule per run; the responsible doesn't
                // change inside 30 minutes of events.
                var resolvedByRule = new Dictionary<Guid, Resolved>();

                // Every run, so that /api/v1/system/tasks can tell a stalled task from a quiet one.
                dbContext.UpdateKeyValueTimestampToNow(Models.Enums.KeyValueKeyEnums.LAST_NOTIFICATION_TASK_RUN);

                // An event no rule covers has nothing to wait for: handed over in the run that first sees it (§6). A failed save is left
                // to the next run, and the alerts go on.
                if (uncovered is { Count: > 0 })
                {
                    var eligible = ToHandOver(dbContext, uncovered);
                    if (eligible.Count > 0)
                    {
                        var rows = uncovered.Where(e => eligible.Contains(e.Id)).Select(e => LogicHandover.Row(e, 0, 0)).ToList();
                        dbContext.LogicHandoffs.AddRange(rows);
                        try
                        {
                            dbContext.SaveChanges();
                            NudgeLogic();
                        }
                        catch (DbUpdateException ex)
                        {
                            logger.LogError(ex, "Logic: {Count} hand-overs could not be saved; the next run tries again", rows.Count);
                            foreach (var row in rows)
                            {
                                dbContext.Entry(row).State = EntityState.Detached;
                            }
                        }
                    }
                }

                if (allPendingNotifications.Count == 0) return;

                // docs/fix-run1-plan.md §8.4.1: a server's own sensor is quiet while a rollout updates it.
                var quiet = PNMTD.Rollouts.RolloutQuiet.Load(dbContext, Clock.UtcNow);

                logger.LogInformation(
                    $"Found {allPendingNotifications.Count} pending notifications");

                if (count % 5 == 0)
                {
                    var result = dbContext.CleanNotificationRuleEventEntities();
                    logger.LogDebug($"Cleanup. Removed: {result}");
                    var updateResult = dbContext.UpdateLastCleanupEvents();
                    logger.LogDebug($"Updated NotificationEntities {updateResult}");
                }

                // The events with rules (§6): each handed over with its last rule's record, in the same SaveChanges, so both are saved or
                // neither; with what the rules did: how many fired, and how many deliveries went out.
                var handOver = logicsOn
                    ? ToHandOver(dbContext, allPendingNotifications.Select(p => p.EventEntity).DistinctBy(e => e.Id).ToList())
                    : [];
                var lastOfEvent = new Dictionary<Guid, int>();
                for (var i = 0; i < allPendingNotifications.Count; i++)
                {
                    lastOfEvent[allPendingNotifications[i].EventEntity.Id] = i;
                }
                var rulesDid = new Dictionary<Guid, (int Fired, int Reached)>();

                for (var index = 0; index < allPendingNotifications.Count; index++)
                {
                    var pnm = allPendingNotifications[index];
                    var eventEntityPoco = pnm.EventEntity.ToPoco();

                    pnm.NoAction = false;

                    if (PreviousEvent.IsTimespanIntermediate(pnm.EventEntity.Sensor.Type, pnm.EventEntity.Code))
                    {
                        pnm.NoAction = true;
                        logger.LogDebug($"Ignoring event {pnm.EventEntity.Id} with code {pnm.EventEntity.Code} because of invalid within timespan code");
                    }

                    // The event before (docs/logic-plan.md §4.1): the same one the logic task compares with.
                    var lastEventForSensor = PreviousEvent.Of(dbContext, pnm.EventEntity, pnm.EventEntity.Sensor.Type);

                    int oldStatusCode = -1;

                    if (lastEventForSensor != null)
                    {
                        oldStatusCode = lastEventForSensor.Code;
                    }

                    if (pnm.NoAction == false
                        && NotificationRuleTriggerLogic.Eval(pnm.NotitificationRule.Type, oldStatusCode, pnm.EventEntity.Code, pnm.NotitificationRule.Warnings)
                        && pnm.NotitificationRule.Enabled &&
                        pnm.EventEntity.Sensor.Enabled &&
                        !pnm.EventEntity.Sensor.Ignore &&
                        pnm.EventEntity.Sensor.Parent.Enabled &&
                        !PNMTD.Rollouts.RolloutQuiet.Covers(quiet, pnm.EventEntity.SensorId, pnm.EventEntity.Created))
                    {
                        var rule = pnm.NotitificationRule;
                        var did = rulesDid.GetValueOrDefault(pnm.EventEntity.Id);
                        rulesDid[pnm.EventEntity.Id] = (did.Fired + 1, did.Reached);
                        if (!resolvedByRule.TryGetValue(rule.Id, out var resolved))
                        {
                            resolved = recipients.ResolveAsync(dbContext, rule, Clock.UtcNow, CancellationToken.None).GetAwaiter().GetResult();
                            resolvedByRule[rule.Id] = resolved;
                            if (resolved.Deliveries.Count == 0)
                            {
                                logger.LogWarning("Rule {Rule} reached nobody: {Why}", rule.Name, resolved.Why);
                            }
                        }
                        if (resolved.Deliveries.Count == 0)
                        {
                            // Fired, but nobody to tell: recorded as no action; the page and the coverage say why (§5).
                            pnm.NoAction = true;
                        }
                        else
                        {
                            // docs/fix-run1-plan.md §3.3.1: a warning is Warning for a rule that includes them, else back to OK.
                            var emailSubject = NotificationRuleTriggerLogic.Subject(pnm.EventEntity.Code, rule.Warnings);
                            pnm.NoAction = false;
                            var messageShort = $"Host {pnm.EventEntity.Sensor.Parent.Name}, Sensor {pnm.EventEntity.Sensor.Name} is now State {pnm.EventEntity.Code}";
                            var messageLong = $"{messageShort}\n\n--- DATA ---\n{JsonSerializer.Serialize(eventEntityPoco)}";
                            if (resolved.Because is { } because)
                            {
                                // Why this person got it (R4): "— Rule Storage on duty: to you as the responsible today".
                                messageLong += $"\n\n— Rule {rule.Name}: {because}";
                            }
                            var simulate = configuration.GetValue("Development:DoNotSendNotifications", false);
                            var sent = false;
                            foreach (var delivery in resolved.Deliveries)
                            {
                                var message = new NotificationMessage(delivery.Recipient, $"{emailSubject} ({pnm.EventEntity.Sensor.Name})", messageShort,
                                    messageLong, pnm.Importance);
                                var result = notificationService.SendAsync(message,
                                    $"rule {rule.Name} → {(delivery.Person.Length > 0 ? delivery.Person : delivery.Channel)}", simulate, CancellationToken.None)
                                    .GetAwaiter().GetResult();
                                sent |= result is { Ok: true };
                                if (result is { Ok: true })
                                {
                                    var reached = rulesDid[pnm.EventEntity.Id];
                                    rulesDid[pnm.EventEntity.Id] = (reached.Fired, reached.Reached + 1);
                                }
                            }
                            if (sent)
                            {
                                rule.LastSentAt = Clock.UtcNow;
                                rule.LastSentTo = resolved.Who.Length <= 500 ? resolved.Who : resolved.Who[..499] + "…";
                            }
                        }
                    }
                    else
                    {
                        pnm.NoAction = true;
                    }

                    dbContext.CreateNotificationRuleEventEntitiesOfPendingNotifications(pnm);
                    var handing = lastOfEvent[pnm.EventEntity.Id] == index && handOver.Contains(pnm.EventEntity.Id);
                    if (handing)
                    {
                        var did = rulesDid.GetValueOrDefault(pnm.EventEntity.Id);
                        dbContext.LogicHandoffs.Add(LogicHandover.Row(pnm.EventEntity, did.Fired, did.Reached));
                    }
                    dbContext.SaveChanges();
                    if (handing)
                    {
                        NudgeLogic();
                    }
                }
            }
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            logger.LogInformation("NotificiationTask is stopping.");

            _timer?.Change(Timeout.Infinite, 0);
            userTimer?.Change(Timeout.Infinite, 0);

            return Task.CompletedTask;
        }
    }
}
