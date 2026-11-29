using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PNMTD.Lib.Models
{
    public static class PNMTStatusCodes
    {
        public const int OK = 200;

        /// <summary>A person acknowledged the sensor (docs/fix-run1-plan.md §4.2): the default of its acknowledgement code.</summary>
        public const int ACKNOWLEDGED = 201;
        public const int ERROR = 500;

        public const int HEARTBEAT_MISSING = 460;
        public const int PING_FAILED = 470;
        public const int PING_SUCCESSFULL = 270;

        public const int DNS_OK = 211;
        public const int DNS_FAILED = 411;

        public const int VALUECHECK_OK = 275;
        public const int VALUECHECK_FAILED = 475;

        public const int ONE_WITHIN_TIMESPAN_OK = 280;
        public const int ONE_WITHIN_TIMESPAN_FAILED = 480;

        public const int ALL_WITHIN_TIMESPAN_OK = 281;
        public const int ALL_WITHIN_TIMESPAN_FAILED = 481;

        /// <summary>UDP nodes (docs/udp-iot-plan.md §4.2): alive, restarted, data.</summary>
        public const int UDP_ALIVE = 230;
        public const int UDP_BOOT = 231;
        public const int UDP_DATA = 232;

        /// <summary>MikroTik routers (docs/mikrotik-plan.md §5.3): the current condition, and changes as single events.</summary>
        public const int MIKROTIK_OK = 240;
        public const int MIKROTIK_RESTARTED = 241;
        public const int MIKROTIK_UPDATED = 242;
        public const int MIKROTIK_CONFIG_CHANGED = 243;
        public const int MIKROTIK_UPDATE_AVAILABLE = 244;
        public const int MIKROTIK_UNREACHABLE = 440;
        public const int MIKROTIK_ACCESS_DENIED = 441;
        public const int MIKROTIK_BACKUP_FAILED = 442;
        public const int MIKROTIK_UPDATE_FAILED = 443;

        /// <summary>A login to the router, raised by its login setting (docs/fix-run1-plan.md §6.2): as a failure, or as a warning.</summary>
        public const int MIKROTIK_LOGIN = 444;
        public const int MIKROTIK_LOGIN_WARNING = 944;

        /// <summary>PNMT's own conditions, on its system sensors (docs/ai-operations-plan.md §4).</summary>
        public const int SYSTEM_OK = 220;
        public const int UPLINK_DOWN = 420;
        public const int AI_FAILING = 421;
        public const int ROUTEROS_SECURITY_UPDATE = 422;
        public const int AI_BUDGET_80 = 425;
        public const int AI_BUDGET_90 = 426;
        public const int AI_BUDGET_REACHED = 427;

        /// <summary>The files folder (docs/locations-knowledge-plan.md §5.5): missing or not writable, its disk nearly full, or files missing or changed.</summary>
        public const int FILE_STORAGE_PROBLEM = 428;

        /// <summary>Redmine (docs/audit-redmine-zabbix-plan.md §8.5): it didn't answer, refused the key, or a project is missing, twice in a row.</summary>
        public const int REDMINE_FAILING = 429;

        /// <summary>Zabbix (docs/audit-redmine-zabbix-plan.md §8.5): it didn't answer, or refused the token, twice in a row.</summary>
        public const int ZABBIX_FAILING = 430;

        /// <summary>
        /// Git repositories (docs/git-repositories-plan.md §5.9), on their system sensor: a repository that has fetched before failed its
        /// last Repositories__FailuresBeforeAlarm fetches in a row; the git service didn't answer for 3 minutes, or its volume is nearly full.
        /// Neither is <see cref="SYSTEM_OK"/>.
        /// </summary>
        public const int REPOSITORY_FETCH_FAILING = 431;
        public const int REPOSITORY_SERVICE_PROBLEM = 432;

        /// <summary>
        /// 3rd Party Connectors (docs/connectors-plan.md §12.3): no refusal of the kinds below for Connectors__QuietMinutes after a 433;
        /// a valid key from outside its caller's networks, a refusal by the review, or an address blocked for failed keys.
        /// </summary>
        public const int CONNECTORS_OK = 233;
        public const int CONNECTORS_REFUSED = 433;

        /// <summary>
        /// OS updates' high-risk check (docs/linux-os-updates-plan.md §5.4), on its system sensor: every enabled source fresh (220), or a
        /// source not fetched for OsUpdates__Advisories__StaleHours, or a role without a working source.
        /// </summary>
        public const int OS_ADVISORIES_FAILING = 434;

        /// <summary>
        /// Rollouts (docs/fix-run1-plan.md §8.4.2), on their system sensor: a rollout stopped after failures, or paused after a failure
        /// and waiting for a person (a warning). No rollout needing a person is <see cref="SYSTEM_OK"/>.
        /// </summary>
        public const int ROLLOUT_STOPPED = 435;
        public const int ROLLOUT_PAUSED = 935;

        /// <summary>
        /// Logic (docs/logic-plan.md §7.5), on its system sensor: a logic's run reached nobody, an action failed, a logic was throttled,
        /// a chain looped or went too deep, or hand-overs were too old. A failure for a logic whose <i>if nobody is available</i> is
        /// <i>fail</i>, else a warning. Every logic's last run fine is <see cref="SYSTEM_OK"/>.
        /// </summary>
        public const int LOGIC_FAILED = 439;
        public const int LOGIC_WARNING = 939;

        /// <summary>
        /// A Zabbix host attached as a sensor (docs/audit-redmine-zabbix-plan.md §7.7): no problem from its severity up, a problem,
        /// the host gone from Zabbix (deleted, disabled, out of the token's groups), an interface unavailable (when that fails it).
        /// </summary>
        public const int ZABBIX_OK = 290;
        public const int ZABBIX_PROBLEM = 490;
        public const int ZABBIX_HOST_MISSING = 491;
        public const int ZABBIX_HOST_UNAVAILABLE = 492;

        /// <summary>Windows servers (docs/windows-sensor-plan.md §8.2): the heartbeat, a restart, a notable change, admin logins; the agent's problems, critical entries, login failures.</summary>
        public const int WINDOWS_OK = 250;
        public const int WINDOWS_RESTARTED = 251;
        public const int WINDOWS_CHANGED = 253;
        public const int WINDOWS_ADMIN_LOGIN = 254;
        public const int WINDOWS_AGENT_PROBLEM = 451;
        public const int WINDOWS_CRITICAL_EVENT = 453;
        public const int WINDOWS_LOGIN_FAILURES = 454;

        /// <summary>
        /// Windows servers' alarms (docs/fix-run1-plan.md §5.3, §5.4): a login raised by the server's login setting, and the warning
        /// twins (the failure code plus 500) of the conditions that can be raised as a warning.
        /// </summary>
        public const int WINDOWS_LOGIN = 455;
        public const int WINDOWS_CRITICAL_EVENT_WARNING = 953;
        public const int WINDOWS_LOGIN_FAILURES_WARNING = 954;
        public const int WINDOWS_LOGIN_WARNING = 955;

        /// <summary>
        /// Linux servers (docs/linux-sensor-plan.md §9.2): the heartbeat, a restart, a notable change, admin logins; the agent's
        /// problems, pending security updates, critical journal entries, login failures, and keys that aren't registered as active.
        /// </summary>
        public const int LINUX_OK = 260;
        public const int LINUX_RESTARTED = 261;
        public const int LINUX_CHANGED = 263;
        public const int LINUX_ADMIN_LOGIN = 264;
        public const int LINUX_AGENT_PROBLEM = 461;
        public const int LINUX_SECURITY_UPDATES = 462;
        public const int LINUX_CRITICAL_ENTRY = 463;
        public const int LINUX_LOGIN_FAILURES = 464;
        public const int LINUX_KEY_ADDED = 465;

        /// <summary>
        /// OS updates on Linux servers (docs/linux-os-updates-plan.md §5.4): an upgrade PNMT ran succeeded (once); a pending update fixes
        /// a high-risk vulnerability and isn't acknowledged; a failed upgrade, interrupted dpkg, or lists not refreshed for days.
        /// </summary>
        public const int LINUX_UPDATES_INSTALLED = 265;
        public const int LINUX_HIGH_RISK_UPDATE = 466;
        public const int LINUX_UPDATE_FAILED = 467;

        /// <summary>
        /// Linux servers' alarms (docs/fix-run1-plan.md §5.3, §5.4): a login raised by the server's login setting, and the warning
        /// twins (the failure code plus 500) of the conditions that can be raised as a warning.
        /// </summary>
        public const int LINUX_LOGIN = 468;
        public const int LINUX_SECURITY_UPDATES_WARNING = 962;
        public const int LINUX_CRITICAL_ENTRY_WARNING = 963;
        public const int LINUX_LOGIN_FAILURES_WARNING = 964;
        public const int LINUX_KEY_ADDED_WARNING = 965;
        public const int LINUX_LOGIN_WARNING = 968;

        /// <summary>Diagnostics (docs/windows-sensor-plan.md §5.4): every check passed, or at least one failed.</summary>
        public const int DIAGNOSTICS_OK = 252;
        public const int DIAGNOSTICS_FAILED = 452;

        /// <summary>
        /// SSL certificates (docs/ssl-certificate-plan.md §3): valid, a new certificate the rules accept; about to expire,
        /// expired, changed unexpectedly (until accepted), invalid under the sensor's trust and checks, unreachable twice in a row.
        /// </summary>
        public const int SSL_OK = 285;
        public const int SSL_CHANGED = 286;
        public const int SSL_ABOUT_TO_EXPIRE = 485;
        public const int SSL_EXPIRED = 486;
        public const int SSL_CHANGED_UNEXPECTEDLY = 487;
        public const int SSL_INVALID = 488;
        public const int SSL_UNREACHABLE = 489;

        /// <summary>
        /// Advanced sensors (docs/advanced-sensor-plan.md §3): every rule holds, only warning rules don't (a success), a rule fails,
        /// the report can't be read. A missing report is HEARTBEAT_MISSING (460).
        /// </summary>
        public const int ADVANCED_OK = 295;
        public const int ADVANCED_WARNING = 296;
        public const int ADVANCED_FAILED = 495;
        public const int ADVANCED_INVALID = 496;

        /// <summary>
        /// Licences &amp; services (docs/licences-plan.md §4): valid, renewed (once); about to expire or its cancellation deadline near,
        /// expired, its end of life near, its end of life passed, more seats used than bought.
        /// </summary>
        public const int LICENSE_OK = 245;
        public const int LICENSE_RENEWED = 246;
        public const int LICENSE_ABOUT_TO_EXPIRE = 445;
        public const int LICENSE_EXPIRED = 446;
        public const int LICENSE_EOL_SOON = 447;
        public const int LICENSE_EOL = 448;
        public const int LICENSE_OVER_ASSIGNED = 449;

        /// <summary>
        /// Checklists (docs/checklists-plan.md §7.2), on an assignment's sensor: the last occurrence's run is done (or nothing is due);
        /// the open run is past its deadline; the last run was done with problems; the last run was missed. Each failure has its
        /// warning twin (+500), by the assignment's level.
        /// </summary>
        public const int CHECKLIST_DONE = 236;
        public const int CHECKLIST_OVERDUE = 436;
        public const int CHECKLIST_PROBLEM = 437;
        public const int CHECKLIST_MISSED = 438;
        public const int CHECKLIST_OVERDUE_WARNING = 936;
        public const int CHECKLIST_PROBLEM_WARNING = 937;
        public const int CHECKLIST_MISSED_WARNING = 938;

        public static readonly int[] ONE_OR_ALL_WITHIN_CODES = new int[]{ ONE_WITHIN_TIMESPAN_FAILED, ONE_WITHIN_TIMESPAN_OK, ALL_WITHIN_TIMESPAN_OK, ALL_WITHIN_TIMESPAN_FAILED };
    }
}
