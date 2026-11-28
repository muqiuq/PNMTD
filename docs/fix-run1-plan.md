# Plan: fix run 1: warnings, acknowledgements, server and router alarms, reboots and updates from PNMT, editing DNS zones

| | |
|---|---|
| Status | **Built (§16). Released in 1.31.0;** [release-notes-1.31.md](release-notes-1.31.md). |
| Date | 2026-11-28 |
| Revision | 3: **rollouts of either kind, never both** (§8.4; §14.1, question 16): agent updates, or OS updates on Linux servers.<br>2: **the review's answers** (§14.1):<ul><li>**warnings notify only through rules that include them** (§3.3);</li><li>**a new right, *Monitoring: Acknowledge*** (§4.2);</li><li>**the acknowledge box on the servers' *Overview* too** (§4.3);</li><li>**alarms never clear by themselves; only an acknowledgement ends them** (§5.2, §5.3);</li><li>**every part of the login warnings can be set** (§5.4);</li><li>**defaults for new servers in this run** (§5.7);</li><li>**rollouts: many agents updated in waves, with options and a monitoring view** (§8.4)</li></ul>1: the first draft |
| Source | `docs/fix-run1.md`, items 1 to 12 |
| Scope | The status codes and states (a Warning state), acknowledging sensors, the Windows and Linux servers' conditions and a *Settings* tab, login warnings on servers and routers, the routers' poll interval, rebooting and updating the agents from PNMT, the agents' command lines and the Windows window, and editing DNS zones in the web UI |
| Goals | <ol><li>**A server's or router's sensor stays bad as long as its problem lasts.** A one-off problem, such as a burst of failed logins, keeps it bad until someone acknowledges it. It no longer goes bad and then OK again a minute later (§5).</li><li>**A third state, Warning,** for codes from 900 to 999, with one rule for codes that everything uses (§3).</li><li>**Acknowledging brings a sensor back to OK,** with the person's name in the event and a confirmation first (§4).</li><li>**The machine decides what PNMT may do on it.** Reboots and agent updates from PNMT follow the agent's own configuration, as scripts and OS updates already do (§7, §8).</li><li>**Many servers can be updated at once,** their agents or their Linux packages but never both in one go, in waves, with checks after each server, and followed live (§8.4).</li><li>**DNS differences can be fixed where they show up.** Edit a record, accept the resolvers' answer, or add a record, and PNMT changes its zone file (§10).</li></ol> |
| Not in scope | Changing zones at a DNS provider: PNMT's zone file stays a reference copy (§14.1, question 12). Acknowledging, rebooting or updating through Cookie or MCP. Windows Update. OS upgrades that repeat on a schedule: a rollout runs once, though it can start at a set time and keep to a window (§8.4). *Security updates only* (`docs/linux-os-updates-plan.md` §13). An SSH connection to routers held open between polls (§6.1). The agent feature level (`docs/agent-feature-level-plan.md`, still a draft): new agent features go by capability (§12) |
| Target | 1.31.0 to 1.35.0 in seven steps (§12). Step 6 changes both agents and needs a `sensor-1.34.0` release |

---

## 1. The requirements

| # | Requirement (`docs/fix-run1.md`) | Today | Where |
|---|---|---|---|
| 1 | DNS: show only the records that don't match, with a way to expand and see all | A *Mismatches only* switch, turned on at first load only when there are mismatches; with none it's hidden and every record shows | §10.1 |
| 2 | DNS: click a record to edit it, and PNMT changes the zone file. Or accept the current value as the reference, after a warning that has to be confirmed | Only *Ignore* can be changed per record. There is no code that writes a zone file | §10.2 to §10.4 |
| 3 | DNS: add records simply, and PNMT changes the zone file | Only by editing the whole text | §10.5 |
| 4 | Servers: choose which conditions fail the sensor; some clear by themselves, others need an acknowledgement; an acknowledge button; the OS updates options move to the new tab | Each condition is a single event, and the next heartbeat (60 s at most) writes OK over it | §5 |
| 5 | Linux servers can be rebooted from PNMT by default, Windows servers can't. Reboots wait for a time set on the agent (04:00 by default), or the agent allows them at any time | There is no reboot code. `docs/linux-os-updates-plan.md` says "PNMT never reboots" (D4, §13) | §7 |
| 6 | The agent can be allowed to update from PNMT (off by default) | Only the machine starts an update (`docs/agent-update-plan.md` §7, R4) | §8 |
| 7 | The new options in both command lines and in the Windows window, which stays as nice as it is | Linux has only `config check`. The Windows command line has no settings command | §9 |
| 8 | Simple sensors can be set to be acknowledgeable: a button writes a configured OK state, with the user's name in the event text | No button writes an event | §4 |
| 9 | A third state, Warning: every code above 900 | Up to 399 is success, everything else a failure. About 35 places repeat this rule in C#, SQL and Vue | §3 |
| 10 | Routers: the poll interval configurable per router; if the SSH connection is held open, an option to connect only when checking | **Both are already so.** The interval is the sensor's own (300 s by default, 60 s at least), and each poll opens one SSH session and closes it | §6.1 |
| 11 | Routers, Linux and Windows servers: an option to raise a warning whenever someone tries to log in, which has to be acknowledged | Logins are stored. Only Cookie's access watch looks at them (successful ones only), and they write no sensor event | §5.4, §6.2 |
| 12 | The acknowledge button sits on the sensor's main page, in the box with its configuration, and asks for confirmation | No such button | §4.3 |

---

## 2. What shapes the plan

- **A sensor's state is the code of its newest event.** Nothing else is stored (`MonitoringState.OwnState`, `PNMTD/Services/Domain/MonitoringState.cs`). So a state that should last has to be written again by whatever writes the next event:
  - for servers, that is the heartbeat (`AgentReportService.Condition`, every 60 s);
  - for routers, the poll (`RouterPollService.Success`).

  That is why the failed logins (454/464), critical entries (453/463) and unregistered keys (465) go bad and then OK again: other code writes them once, and the next heartbeat covers them with 250/260. Only 461, 462, 466 and 467 last, because the heartbeat checks them every time. **The fix, for item 4 and for the login warnings of item 11, is open alarms that the heartbeat and the poll keep writing until they end** (§5.2).
- **No one place classifies codes.** `EventEntityPoco.END_OF_SUCCESS_CODES` (399) exists, but SQL (`MonitoringQueries.cs`), notifications, the licences, the advanced sensors and the Vue components each compare by themselves. The Warning state therefore starts with one rule (§3.1).
- **The machine decides what PNMT may do on it.** The agents already work this way:
  - On Linux, `config.yaml` belongs to root, the hello reports what it allows, and the agent refuses everything else.
  - On Windows, the scripts policy is set in the window.

  Reboots and remote updates follow the same pattern (§7, §8), and so do the new settings in the command lines and the window (§9).
- **Item 10 is already built.** The plan only makes it visible (§6.1).

---

## 3. The Warning state (item 9)

### 3.1 One rule for codes

- **New: `PNMTD.Lib/Models/StatusCodeRules.cs`**, used by PNMTD and, through the generated schema, by the web UI:

```csharp
public enum CodeKind { Success, Warning, Failure }

public static class StatusCodeRules
{
    public const int SuccessMax = 399;                 // EventEntityPoco.END_OF_SUCCESS_CODES points here
    public const int WarningMin = 900, WarningMax = 999;

    public static CodeKind KindOf(int code) =>
        code <= SuccessMax ? CodeKind.Success
        : code is >= WarningMin and <= WarningMax ? CodeKind.Warning
        : CodeKind.Failure;

    /// <summary>The same rule in SQL, for MonitoringQueries: 0 success, 1 warning, 2 failure.</summary>
    public static string Sql(string column) =>
        $"CASE WHEN {column} <= {SuccessMax} THEN 0 WHEN {column} BETWEEN {WarningMin} AND {WarningMax} THEN 1 ELSE 2 END";
}
```

- **The ranges:**
  - **Warning is 900 to 999.**
  - **1000 and above stay failures,** as today. The sensor API accepts any integer, and mail input rules accept 0 to 999 (`MailService.cs:126`).
- **Every site switches to it.** These are the places found:

| Where | Sites |
|---|---|
| Sensor state | `MonitoringState.OwnState`. `ConnectorService.cs:173` has its own copy |
| SQL | `MonitoringQueries.cs`: `LatestAsync` (*failing since*), `UptimeAsync`, `StateChangesAsync`, each with a literal 399 |
| Events API | `EventService.cs`: the OK/failed filter, `EventItem.Success`, state changes, downtime |
| Notifications | `NotificationRuleTriggerLogic.Eval` (`PNMTD.Lib/Logic`), `NotificiationTask.cs:217` ("Resolved" or "Alert") |
| Timespans | `TimespanConditionsCheckTask.cs:146` |
| Verdicts | `AdvancedVerdict`, `LicenseVerdict`, `LicenseQueries`, `LicenseNotices`, `LicenseReadTools` |
| Catalog and texts | `SystemService` (`StatusCodeInfo.Success`), contracts' doc comments, the MCP tools' texts ("above 399 is failure") |
| Web UI | `useLookups.ts`, `CodeTag.vue`, `dataTab.ts`, `api/licenses.ts`, `licenceList.ts`, `SensorUrlPanel.vue`, the Documentation pages |

- **A guard test** scans PNMTD and the web UI for comparisons of a code with 399 or 400 outside `StatusCodeRules`, so new code can't bring the old rule back. Comparisons on HTTP status codes are excluded by name.
- **A parity test** checks that `KindOf` and `Sql` agree for every code from 0 to 1100, against the test database.

### 3.2 The states

- **`SensorState`** gains `Warning`. Precedence stays Disabled, then Ignored, then NoData, then the code's kind.
- **`HostState`** gains `Warning`:
  - Failing when any active sensor fails;
  - otherwise Warning when any active sensor warns;
  - otherwise as today.
- **An ENCAPSULADED parent** takes the worst of its children: Failing, then Warning, then Ok.
- **Counts and boards:**
  - `SensorCounts` gains `Warning`, and `Total` includes it.
  - `BoardTileState` (`Contracts/Boards.cs`) gains `Warning`.
  - The 18 web UI files that compare a state with `'Failing'` are reviewed. Where they mean "not OK", they use a new `isProblem(state)`.
- **`failingSince`** keeps its name and now means *not OK since*. Its doc comment says so.
- **`EventItem`** gains `Kind` (`Success`, `Warning`, `Failure`). `Success` stays.
- **The frozen sensor API:**
  - `/read`'s `lastEventSuccess` stays a bool and is `false` for a warning.
  - A 9xx code gives exactly that today, so the recorded contract (`PNMTD.Contract.Tests`) doesn't change.

### 3.3 What a warning does

| Where | A warning … |
|---|---|
| **Uptime** | counts as up: the sensor works, something needs a look |
| **State changes** (history, *since*) | is a state of its own: OK → Warning, Warning → Failing and back are changes |
| **Notifications** | **is sent only by rules that include warnings** (§3.3.1) |
| **Dashboard, hosts, boards, network map, KB map** | shows amber (`--pnmt-warn`, as *Degraded* does), sorted after the failing ones. The hosts' and sensors' state filters gain *Warning* |
| **Timespan sensors (60, 61)** | change nothing: only 280, 281, 480 and 481 count there |
| **Cookie and MCP** | are described in the texts as: 0–399 success, 400–899 failure, 900–999 warning |

#### 3.3.1 Notification rules and warnings

- **Each notification rule gets a switch, *Warnings*,** off by default (a new column on the rules, in the rule's form).
- **A rule without it treats a warning as OK,** for every rule type, *Always* included:
  - it doesn't send the warning event;
  - Failure → Warning counts as *back to OK* for it, so the person who got the alert also gets its end;
  - OK → Warning → Failure alerts at the failure, as a change.
- **A rule with it treats a warning like a failure:**
  - OK → Warning alerts, with the subject *Warning* instead of *Alert*;
  - Warning → OK is *back to OK* (*Resolved*).
- **`Eval(type, oldCode, newCode, warnings)`** maps each code to OK or not OK by the switch. Then it decides as today. "A change" still means that the code changed.
- **The Notification manager** lists the sensors whose warnings no rule sends, as it already lists what nothing covers.

### 3.4 PNMT's own warning codes

- **A condition's warning code is its failure code plus 500:** 454 becomes 954.
  - A condition that can be raised as a warning or a failure (§5.3) thus gets two codes a person can tell apart, and the catalog shows them in pairs: "454 / 954".
  - The 9xx codes are added only for the conditions that offer a warning.
- **New constants in `PNMTStatusCodes`:**

| Code | Name | For |
|---|---|---|
| 201 | `ACKNOWLEDGED` | The default OK state when a person acknowledges a sensor (§4) |
| 953, 954 | `WINDOWS_CRITICAL_EVENT_WARNING`, `WINDOWS_LOGIN_FAILURES_WARNING` | §5.3 |
| 455, 955 | `WINDOWS_LOGIN`, `WINDOWS_LOGIN_WARNING` | A login, when raised (§5.4) |
| 962, 963, 964, 965 | `LINUX_SECURITY_UPDATES_WARNING`, `LINUX_CRITICAL_ENTRY_WARNING`, `LINUX_LOGIN_FAILURES_WARNING`, `LINUX_KEY_ADDED_WARNING` | §5.3 |
| 468, 968 | `LINUX_LOGIN`, `LINUX_LOGIN_WARNING` | A login, when raised (§5.4) |
| 444, 944 | `MIKROTIK_LOGIN`, `MIKROTIK_LOGIN_WARNING` | A login to a router, when raised (§6.2) |
| 435, 935 | `ROLLOUT_STOPPED`, `ROLLOUT_PAUSED` | The system sensor *Rollouts*: a rollout stopped after failures, or paused and waiting for a person (§8.4.2) |

- **`ADVANCED_WARNING` (296) stays a success,** as built: "only warning rules don't hold" (§14.1, question 13).

### 3.5 Upgrading

- **A sensor that already sends a 9xx code** turns from Failing to Warning.
- **Its notifications stop** until a rule that covers it has *Warnings* switched on (§3.3.1).
- **The migration logs** how many sensors had an event from 900 to 999 in the last 90 days. The Notification manager lists them under the warnings no rule sends.
- **The release notes say so,** with the sensor API's new third range. README line 118 and `docs/features.md` (*Sensors*) say it too.

---

## 4. Acknowledging a sensor (items 8 and 12)

### 4.1 Which sensors

- **Can be set to be acknowledgeable:** SIMPLE, VALUECHECK, HEARTBEAT and HEARTBEAT_VALUECHECK (`SensorTypeRules.CanAcknowledge`).
- **The rest can't, and why:**
  - **PING:** the next ping writes over it anyway.
  - **Timespans:** only their own codes count.
  - **ENCAPSULADED:** its children carry the state.
  - **The typed sensors:** servers and routers acknowledge alarms (§5, §6). SSL certificates have *Accept*, and OS updates have their own acknowledgement.
- **A heartbeat that is acknowledged** gets an event, and that restarts its timer (`HeartbeatCheckTask` reads the last event's time). It fails again after interval plus grace period if nothing arrives. The dialog says so.

### 4.2 The setting and the event

- **`SensorEntity` gains three columns,** also in `SensorRequest` and `SensorDetail`:
  - `Acknowledgeable` (false);
  - `AcknowledgeCode` (201, which must be between 0 and 399);
  - `AcknowledgeMessage` ("Acknowledged", at most 200 characters).
- **A new right: Monitoring: Acknowledge.** People on call can then acknowledge without being able to change sensors.
  - **Monitoring's levels** become View, Details, **Acknowledge**, Edit.
  - **Edit includes it,** since a level includes the ones before it, so every group with Edit keeps what it had.
  - **`Level.Acknowledge` is added at the end of the enum,** because levels are stored by value. The order within an area comes from `RightsCatalog`.
  - **Its text:** "Details, plus acknowledging sensors and alarms (their open problems; nothing about the sensor changes)."
  - **The settings for acknowledgement stay with Edit.**
- **`POST /api/v1/sensors/{id}/acknowledge`** takes `{ note?, confirmed: true }`. It needs Monitoring: Acknowledge and is audited as `SensorAcknowledged`.
  - **It answers 409** when the sensor isn't acknowledgeable, or is OK already ("nothing to acknowledge").
  - **It writes through `SensorEventWriter.WriteAsync`,** not through the sensor API, so VALUECHECK's regular expression doesn't recompute the code.
  - **The event:**
    - the code is `AcknowledgeCode`;
    - the source is `acknowledge:<username>`;
    - the message is `AcknowledgeMessage by <display name> (<username>)`, plus `: <note>` when there is one. For example: `Acknowledged by Anna Muster (amuster): disk replaced`.
  - **Who** comes from `User.Identity.Name` and the display name claim. One shared `Actor.Of(http)` replaces the copies in `UdpViews.User`, `LocationActor.Of` and `AuditWho.From`.
- **The sensor is OK until its next event.** Notifications treat the acknowledgement like any OK event (*Resolved*), and the name is in the message.

### 4.3 The button (item 12)

- **The main page** is the two-column page whose left column starts with the **Configuration** box (`SensorView.vue`, `<div class="two-columns">`):
  - the *Overview* of plain sensors;
  - the *Events* tab of routers, which is their first tab;
  - the *Events* tab of servers, which open on *Overview*.
- **New: `AcknowledgeBox.vue`,** at the top of the Configuration box, shown only when there is something to acknowledge:
  - **an acknowledgeable sensor that isn't OK:** its state, since when, and *Acknowledge…*;
  - **a server or router with open alarms** (§5.2): one line per alarm (its code, message, since and count), each with *Acknowledge…*, and *Acknowledge all…*.
- **The settings** (*Acknowledgeable*, its code and message) are rows in the same box, as `InlineField`s, for the sensor types of §4.1.
- **The confirmation:** `AcknowledgeDialog.vue`, a small dialog like `AcceptChangeDialog.vue`. `ask()` can't take a note.
  - It says: "Acknowledge *{sensor}*? PNMT writes *201 Acknowledged by you*. The sensor is OK until its next event; this doesn't fix the cause."
  - It has an optional note and the buttons *Acknowledge* and *Cancel*.
- **Servers open on *Overview*,** so the same box is there too, at the top of `LinuxOverviewTab.vue` and the Windows overview.
- **On every server tab,** the status strip shows a tag, *2 alarms to acknowledge*, that links to the *Overview*.

---

## 5. Servers: conditions, alarms and the *Settings* tab (items 4 and 11)

### 5.1 Today

- **The heartbeat** (every 60 s) writes one event. The order of `Condition` is:
  1. the clock is off, or 3 problem heartbeats in a row: 451/461;
  2. restarted: 251/261;
  3. Linux only: 466, a refused `config.yaml` (461), 467, 462;
  4. otherwise OK: 250/260.
- **The single events** are written once, by other code:
  - bursts of failed logins (454/464, `AgentAccessService`, every access batch);
  - critical entries (453/463, `AgentChanges`);
  - unregistered keys (465, `SshKeyAuthorizations`).
- **The switches** are plain columns on `agents`:
  - `AdminLoginEvents`, `FailedLoginEvents`, `FailedLoginThreshold`, `CriticalEvents`;
  - Linux only: `KeyAddedEvents`, `SecurityUpdateEvents`, `SecurityUpdateDays`.

  They are set in the *Events* panel of `AgentTab.vue`, with Monitoring: Edit.
- **The OS update switches** (`OsUpdatesEnabled`, `HighRiskEvents`, `UpdateFailedEvents`) are in `OsUpdateSettings.vue` on the *OS updates* tab, with Servers: Manage.

### 5.2 Alarms

- **New: the table `sensor_alarms` (`SensorAlarmEntity`),** shared with the routers (§6.2):

| Column | |
|---|---|
| `SensorId`, `Kind` | `failed-logins`, `critical-entry`, `key-added`, `login` |
| `Key` | What makes two occurrences one alarm: the source address and account, the entry's provider and id, the key's fingerprint |
| `Level`, `Code`, `Message` | Warning or Failure, and the code from §3.4 |
| `RaisedAt`, `LastSeenAt`, `Count` | |
| `EndedAt`, `EndedBy` | `acknowledged` or `setting-off` |
| `AcknowledgedById`, `AcknowledgedByName`, `Note` | |

- **Raising:**
  - **The code that writes 453/463, 454/464 and 465 today** raises an alarm instead, or refreshes an open one. So does the new login check (§5.4).
  - **The server's condition is written at once,** so notifications don't wait for the next heartbeat.
  - **A repeat of an open alarm** (same kind and key) adds to `Count` and moves `LastSeenAt`.
  - **After an acknowledgement,** the next occurrence raises a new alarm.
- **The condition** (`ServerCondition`, taken out of `AgentReportService.Condition`) is the worst of what lasts:
  1. **the agent's own problems** (451/461): the clock, 3 problem heartbeats, a refused `config.yaml`. These are always failures;
  2. **failures:** open failure alarms, newest first, then 466, 467 and 462 when they are raised as failures;
  3. **warnings:** open warning alarms, then 962;
  4. **a restart** (251/261), only when nothing above is open. With an alarm open, the restart is written as an event of its own just before the condition, so it isn't lost and the state stays bad;
  5. **OK** (250/260).
- **The message** is the alarm's, plus "(and 2 more open)" when there are more.
  - It stays the same from heartbeat to heartbeat, so `SensorEventWriter`'s dedupe keeps one row instead of one per minute.
- **Ending:**
  - **An alarm never clears by itself** (review). Only an acknowledgement ends it (§5.6).
  - **What lasts ends with its cause:** 451/461, 462, 466 and 467 are no alarms. The heartbeat checks them each time, as today.
  - **The agent offline:** the heartbeat check's 460 takes over, as today, and the alarms stay as they are.
  - **A condition switched off** ends its open alarms (`setting-off`).
- **Kept 180 days after they end,** like the logins. The *Events* tab lists the alarms that ended, with who acknowledged them.

### 5.3 What can be chosen

| Condition | Codes (failure / warning) | Raises | Ends | Default |
|---|---|---|---|---|
| **Bursts of failed logins** (from N in 10 min; lockouts; on Linux, *not in sudoers*) | 454 / 954, 464 / 964 | Off, Warning, Failure | When acknowledged | Migrated: as the server had it (*on* is Failure). New servers: Warning |
| **Critical entries** (System and Application logs; journal emerg, alert, crit) | 453 / 953, 463 / 963 | Off, Warning, Failure | When acknowledged | Off, as today |
| **SSH key added that isn't registered** (Linux) | 465 / 965 | Off, Warning, Failure | When acknowledged | Failure |
| **Logins** (§5.4) | 455 / 955, 468 / 968 | Off, Warning, Failure | When acknowledged | Off |
| **Security updates pending for more than N days** (Linux) | 462 / 962 | Off, Warning, Failure | While they are pending | Off, as today. When switched on: Failure |
| **High-risk update** (Linux, OS updates) | 466 | Off, Failure | When installed, or acknowledged for 1, 7 or 30 days on the *OS updates* tab, as today | On |
| **Failed upgrade** (Linux) | 467 | Off, Failure | *Mark handled* on the *OS updates* tab, as today | On |
| **Admin logins** (a note in the OK range) | 254, 264 | Off, On | An event, never a state | On |
| **The agent's own problems** | 451, 461 | Always | While they last | – |

- **Migrating keeps each server's switches.** *On* becomes Failure, as today. What changes for existing servers is that the sensor no longer flaps: it stays bad until someone acknowledges it.
- **New servers get the defaults of *Admin → Servers → Defaults*** (§5.7). They start with the table's last column.
- **Storage:**
  - one jsonb column `agents.alarm_settings` (the record `ServerAlarmSettings`) replaces the seven event columns of §5.1;
  - the migration fills it from them and then drops them;
  - the OS update columns stay where they are, because their API has its own right.
- **API:**
  - `GET` and `PUT /api/v1/agents/servers/{id}/settings` take the new shape, with Monitoring: Edit, audited (`AgentServerSettings`).
  - The `PUT /api/v1/linux/servers/{id}/os-updates/settings` route stays as it is.

### 5.4 Login warnings on servers (item 11)

- **Everything can be set per server** (review), in the *Logins* panel of the *Settings* tab (§5.5):

| Setting | Choices | Default |
|---|---|---|
| Raises | Off, Warning, Failure | Off. Switched on: Warning |
| Successful logins | on, off | on |
| Failed logins | on, off | on |
| Kinds (the access watch's groups) | each on or off: remote (RDP, SSH, WinRM), console, network (Windows records it for admins only), elevation (sudo, su), file transfer | remote and console |
| Accounts | every account, or admins only | every account |
| Except these accounts | a list, e.g. a backup account that logs in by SSH every hour | none |
| Except these source networks | CIDRs, e.g. the admins' VPN | none |
- **The check** runs in `AgentAccessService.AccessAsync`, once per batch, on the new `LoginRecord`s. The agents already send them:
  - Windows every 15 s;
  - Linux from the journal, within seconds.

  So no agent changes are needed.
- **One alarm per account and source,** so a second login by the same person adds to it instead of opening another. Failures arrive grouped per 10 minutes, with a count.
- **The message:** `jdoe logged in from 10.1.2.3 via RDP (admin)`, or `3 failed logins for root from 203.0.113.5 via SSH`.
- **PNMT's own logins don't count:** scripts PNMT started under a run-as account (batch logons on Windows; su or runuser for `run_as` on Linux) are skipped while the run lasts. This is the same rule the access watch uses for the routers' admin jobs.
- **It ends only when acknowledged.**
- **It doesn't depend on Cookie's access watch:** no AI, and it works with Cookie off. The watch goes on judging logins as before. Its *Expected* answers don't silence these warnings (§14.1, question 15).

### 5.5 The *Settings* tab

- **A *Settings* tab** (`pi pi-sliders-h`) on Linux and Windows servers, before *Agent*. It holds four panels:
  1. **Conditions** (Monitoring: Edit). The table of §5.3, one row per condition:
     - a select (Off, Warning, Failure);
     - the row's numbers (threshold, days);
     - how it ends, as a fixed text (*when acknowledged*, or *while it lasts*);
     - the codes as `CodeTag`s.

     It replaces the *Events* panel of `AgentTab.vue`, which keeps everything else. The hint *Nothing is sent without a notification rule* stays.
  2. **Logins** (§5.4): the kinds and *admins only* are too many for one row, so they get a panel of their own.
  3. **OS updates** (Linux, Servers: Manage). `OsUpdateSettings.vue` moves here as it is: the switches, and what `config.yaml` allows. The *OS updates* tab keeps a link to it.
  4. **What this server allows PNMT,** read only: reboots (§7) and updates from PNMT (§8), as the hello reports them, each with the line or the window tab that changes them on the server.
- **Open alarms are acknowledged on the main page** (§4.3). The tab shows their number and links there.

### 5.6 Acknowledging an alarm

- **The endpoints** serve servers and routers alike:
  - `POST /api/v1/sensors/{id}/alarms/{alarmId}/acknowledge`;
  - `POST /api/v1/sensors/{id}/alarms/acknowledge` (all).

  Both take `{ note?, confirmed: true }`, need Monitoring: Acknowledge (§4.2) and are audited as `SensorAlarmAcknowledged`.
- **`GET /api/v1/sensors/{id}/alarms`** lists the open alarms and the last 50 that ended.
- **Acknowledging ends the alarm,** and the condition is written at once.
  - Its message names who did it: `Acknowledged by Anna Muster (amuster): 3 failed logins for root from 203.0.113.5 via SSH`.
  - If another alarm is still open, its message follows.

### 5.7 Defaults for new servers (review)

- ***Admin → Servers → Defaults*,** one column per platform (Windows, Linux), holds:
  - **the conditions of §5.3 and the login settings of §5.4,** as they appear on a server's *Settings* tab;
  - **for Linux, the OS update switches** (`OsUpdatesEnabled`, `HighRiskEvents`, `UpdateFailedEvents`).
- **A server joining** gets that platform's defaults, copied. After the join, its own settings are independent of them.
- ***Apply to existing servers…*:**
  - **choose which panels** (conditions, logins, OS updates), and **which servers:** all of the platform, a location, or the selection from the servers list;
  - **a preview** lists each server whose settings would change, with what changes;
  - **then one step applies them,** audited as `ServerDefaultsApplied` with the servers' count, and each server's change in its own history.
- **Storage:** a table `agent_setting_defaults` (`Platform`, `AlarmSettings` jsonb, the OS update switches). The first migration fills it with the defaults of §5.3.
- **Right:** Servers: Manage, like the rest of *Admin → Servers*.
- **Routers** keep their login setting per router. A page of defaults for them can follow the same pattern later.

---

## 6. MikroTik routers (items 10 and 11)

### 6.1 The poll interval and the connection (item 10)

- **The interval is already set per router.** The sensor's *Interval* is the poll interval: 300 s by default and 60 s at least (`RouterPoller`, `MinimumIntervalSeconds`). The poller ticks every 10 s and polls each router whose last poll is older than its interval.
- **The SSH connection isn't held open.** Each poll opens one SSH session, runs `RouterPoll.Script` (and the export when it is due), and closes it (`RouterPollService.ReadAsync`, `await using`).
  - Only the WireGuard tunnel stays up, through the router's keepalive.
  - *WireGuard only* routers have no SSH at all.
- **So there is nothing to add for "connect only when checking".** The plan makes it visible instead:
  - **The label:** on routers, *Interval* is called *Poll every*, with the presets 1, 5, 15 and 60 min. `SensorService` sets a maximum of 24 h.
  - **What it does:** the router's *Setup* page and status strip say *Connects over SSH for each poll* (or *through the tunnel*), and show the last poll's duration and the next poll.
  - **The jitter** that `docs/mikrotik-plan.md` §5.2 promises but `RouterPoller` lacks: a stable offset per router of up to 10 % of its interval, so routers added together don't all poll in the same tick.
- **A connection held open would be a new mode.** Nothing in this plan needs one.

### 6.2 Login warnings (item 11)

- **The setting,** per router, in its settings (`MikrotikFields.vue`, `MikrotikRouterRequest`, new columns on `mikrotik_routers`):
  - *Raise on logins*: Off (the default), Warning or Failure;
  - successful, failed, or both;
  - which ways: WinBox, WebFig, API, SSH, Telnet, FTP, console;
  - except these accounts, and except these source networks (CIDRs), as on servers (§5.4).
- **After each poll,** `RouterLoginStore` hands the logins it newly stored to `RouterLoginAlarms`. That raises `sensor_alarms` (§5.2) with 444 or 944, for example `admin logged in from 10.0.0.5 via winbox`.
- **PNMT's own logins never count:**
  - the `pnmt` user's poll from PNMT's address, which `RouterLoginStore` already drops;
  - PNMT's admin jobs. `AccessWatch.OwnAsync`'s rule for them moves to a shared place, so both use it.
- **The poll's condition** becomes: 440, then 441, then 442, then open failure alarms, then open warning alarms, then 240. The change events (241 to 244) are still written before it.
- **The limits, shown next to the setting:**
  - A login shows up to one poll interval late.
  - RouterOS's memory log holds 1,000 lines and loses them at a reboot, so a busy router can drop one. The *Access* tab already shows such gaps.
  - *WireGuard only* routers have no log, so the setting is greyed out for them.
- **Acknowledged** on the router's main page (§4.3), through the endpoints of §5.6.

---

## 7. Rebooting from PNMT (item 5)

### 7.1 The rule

- **PNMT asks; the machine decides.** The agent's own configuration says whether it reboots and when. PNMT can't change that, just as with scripts and OS updates.
- **Linux: allowed by default, at 04:00 local time. Windows: off by default.** Either can be set to allow reboots at any time.
- **This reverses** `docs/linux-os-updates-plan.md` D4 and §13 ("PNMT never reboots"). That plan gets a note pointing here.

### 7.2 On the agent

- **Linux, `config.yaml`:** a new block. A file without it gets these defaults, as `os_updates` does (D1). A refused file allows nothing.

```yaml
reboot:                         # on unless set to false here (docs/fix-run1-plan.md §7)
  allowed: true                 # PNMT may reboot this server
  anytime: false                # true: right away, with a minute's notice; false: only at the times below
  at: ["04:00"]                 # local times a reboot PNMT asks for waits for
  days: []                      # only on these days, e.g. [sat, sun]; empty: every day
```

- **Windows: `C:\ProgramData\PNMT Sensor\state\remote-policy.json`:**

```json
{ "reboot": { "allowed": false, "anytime": false, "at": ["04:00"], "days": [] }, "update": { "allowed": false } }
```

  - **A new `WindowsRights : IAgentRightsSource`** reads it and watches it.
  - **A change reconnects** with a new hello, as on Linux, with no service restart.
  - The scripts policy stays where it is.
- **Shared, in `PNMTD.Sensor.Core`:**
  - **`RebootRights` and `RemoteUpdateRights`,** in `AgentRights` and its hello summary.
  - **`LocalSchedule.Next(at, days, now)`,** taken out of `OsUpdatesFeature.Slot`. It keeps the handling of daylight saving time.
- **`RebootFeature`** (`IAgentFeature`, with a platform `IRebooter`):
  - **The request:** `reboot-request { requestId, by, reason }`.
    - **Not allowed:** the agent refuses with `Ack(false, "Not allowed on this server: reboot.allowed is false in /etc/pnmt-agent/config.yaml")`, or, on Windows, "… allowed in the PNMT Sensor window's Remote tab".
    - **Allowed:** it stores the time it chose in `state/reboot.json` and acks with that time.
  - **At that time** (checked every 30 s; the file survives an agent restart):
    - Linux runs `shutdown -r +1 "PNMT: reboot requested by …"`;
    - Windows runs `shutdown /r /t 60 /d p:0:0 /c "PNMT: reboot requested by …"`.
  - **A time missed by more than 60 minutes** (the server off, the agent stopped) waits for the next one. A reboot never happens at an hour nobody chose.
  - **Cancelling:** `reboot-cancel { requestId }` from PNMT, or on the machine (§9).
  - **What PNMT learns:**
    - The heartbeat carries `PendingReboot { at, by, requestedAt }`.
    - After the boot, the restart event says `restarted at … (reboot requested in PNMT by …)`.
  - **The protocol:**
    - The new types go into `AgentMessageTypes` and `SignedRequests`; without that, the agent ignores them.
    - The capability is `reboot.v1`.
- **To check in the lab** (Debian 12 and Windows Server 2022): a reboot from the service, under the unit's `NoNewPrivileges=yes` and `ProtectSystem=full`.

### 7.3 In PNMT

- ***Reboot…*** on the server's *Overview* and in its *More* menu. It needs Servers: Run and is audited as `ServerRebootRequested` and `ServerRebootCancelled`.
  - **The dialog says what the server allows:** "This server reboots at its next allowed time: today 04:00 server time, in 5 h 12 min", or "within a minute".
  - It asks for a reason.
- **A pending reboot** shows on the status strip and the *Overview*, with *Cancel*.
- **The *OS updates* tab's *reboot required*** line gets *Reboot at the next allowed time*.
- **Greyed out, with the reason:**
  - an older agent (no `reboot.v1`);
  - not allowed (with the line that allows it);
  - offline.

---

## 8. Updating from PNMT: the agent, and rollouts (item 6)

### 8.1 The rule

- **Off by default on both platforms.** Only the machine's admin switches it on:
  - Linux, in `config.yaml`: `agent_update: { remote: false }`;
  - Windows, in `remote-policy.json`: `update.allowed`.
- **This reverses `docs/agent-update-plan.md` §7 (R4), for those agents only.** PNMT already decides *what* an update installs; where the machine allows it, PNMT now also decides *when*.
  - That plan's §7 gets the exception.
  - Its rule "the service never runs the updater" becomes "only `RemoteUpdateFeature` does, and only while the machine allows it".
  - The guard test its §11 promises, which doesn't exist, is written with this rule.

### 8.2 On the agent

- **The request:** `agent-update { requestId, version, by }`, signed. The capability is `update.remote.v1`.
- **Refused** when it isn't allowed, or when PNMT now offers another version than `version` (it changed in between).
- **Allowed:** the agent acks, then starts the existing updater outside its own service, because the updater stops the service:
  - **Linux:** `systemd-run --unit pnmt-agent-update-<id> --collect pnmt-agent update --quiet`, as `AptRunner` does for apt;
  - **Windows:** a one-time scheduled task as SYSTEM that runs `pnmt-sensor.exe update --quiet`, as the PowerShell `TaskRunner` does.
- **The updater does what it does on the command line:**
  - the signed manifest, checked against the key pinned at the join;
  - the SHA-256;
  - `.previous`;
  - the rollback when the new version isn't running after 30 seconds.
- **The steps up to the restart** go to PNMT as `agent-update-progress { requestId, step }`: downloading, verified, installing. The monitoring view (§8.4.3) follows them.
- **The outcome** is kept in `state/last-update.json` and sent in the next hello as `LastUpdate { requestId, from, to, outcome, reason }`: updated, rolled back, or failed.

### 8.3 In PNMT

- **On the *Agent* tab,** the line "PNMT can't start an update: run this on the server" becomes *Update to x.y.z* for agents that allow it.
  - It starts an agent-update rollout of one server with the preset *Default* (§8.4), so every agent update is followed in the same place.
  - It needs Servers: Manage. The agent log records the request and the outcome.

### 8.4 Rollouts: many servers, in waves (review; proposal, §14.2)

**A rollout updates a set of servers, in waves.** It checks each server after its update, and stops by itself when something goes wrong.

**It has exactly one kind, chosen when it is created** (review). It can't be changed afterwards, and no rollout does both:

| Kind | What it does | Servers | Right |
|---|---|---|---|
| **Agent update** | Updates the agent to the version PNMT offers its platform (§8.2) | Windows and Linux | Servers: Manage |
| **OS update** | Runs `apt-get upgrade --with-new-pkgs` or `apt-get full-upgrade`, as the *OS updates* tab does for one server (`docs/linux-os-updates-plan.md`) | Linux | Servers: Run, as installing OS updates on one server |

#### 8.4.1 Its options

The same for both kinds, unless the table says otherwise. §8.4.4 adds what only OS updates have.

| Group | Option | Choices | Default |
|---|---|---|---|
| **Which servers** | Servers | the selection from the servers list, or a filter: platform, location, importance; agent updates: *outdated only*; OS updates: *with pending updates*, *with security updates*, *with high-risk findings* | agent updates: outdated, both platforms; OS updates: with pending updates |
| | Excluded | servers that this rollout never takes | none |
| | Not possible | agent updates: the machine doesn't allow updates from PNMT, or an older agent without `update.remote.v1`. OS updates: `config.yaml` doesn't allow the mode, or OS updates are off for the server in PNMT | always skipped, listed with the line or window tab that allows it |
| **Version** | Version (agent updates) | what PNMT offers each platform at the start, pinned. If that changes during the rollout, it pauses | – |
| **Order and waves** | Order | least important first; by location; as listed | least important first |
| | Canary | the first N servers alone, then the checks below | 1 |
| | Wave size | N servers, or N % | 5 |
| | At the same time | at most N servers of a wave updating at once | 2 |
| | Between waves | wait N minutes | 10 |
| **When** | Start | now, or at a time | now |
| | Window | only within these hours and days, in each server's local time (as reboots, §7). Outside it, the rollout waits | any time |
| **Checks** ("wait for …") | Back | agent updates: the agent reconnects with the new version within N minutes. OS updates: the run ends within N minutes (it is never killed: past the limit the server counts as failed, and the run goes on) | agent updates: 5; OS updates: 60 |
| | Stable | then N minutes without a problem: heartbeats arrive, no 451/461, and for agent updates no rollback | 10 |
| | State | the server's sensor is not worse than before its update | on |
| | Services (OS updates) | every service that ran before the update runs after it, from the agent's *services* section | on |
| | Diagnostics | an assigned diagnostics set runs and has to pass | off |
| **After the update** | Reboot | never; at the server's next allowed time; as soon as the server allows (§7). OS updates also have *only when the server needs one* (`/run/reboot-required`). PNMT can't force a reboot | agent updates: never; OS updates: only when needed, at the next allowed time |
| | After a reboot | the checks run again before the server counts as done | on, when rebooting |
| **Problems** | A server fails when | it was refused, a check failed, and for OS updates the run ended *Failed* or *Lost* | – |
| | Warnings (OS updates) | a run that ended with *Warnings* counts as done, or as failed | done |
| | Stop after | N failed servers, or N % of those done | 1 |
| | On a failure | pause the rollout, or go on with the others | pause |
| | Offline servers | skip them; wait until the rollout ends; or wait at most N hours | wait until the rollout ends |
| | Retry | failed servers once more when the rollout is resumed | off |
| **Quiet** | While updating | no notifications for the server's own sensor from the start of its update until it is done, at most N minutes. The events are still written | on; agent updates 30 min, OS updates 120 min |
| **Reporting** | Rollout events | on the system sensor *Rollouts*, so notification rules apply (§8.4.2) | on |

- **Presets,** per kind: a rollout's options can be saved under a name ("Night, canary 1, waves of 5") and chosen when starting one.
  - The agent updates' preset *Default* is used by the button on a single server (§8.3).
  - A person with the kind's right can change its presets.
- **A single server's OS update** stays on its *OS updates* tab, with its own dialog and live log, as built. Only agent updates use a rollout of one.

#### 8.4.2 How it runs

- **Two tables:**
  - `rollouts`: kind, name, options (jsonb), state (scheduled, running, paused, stopped, done), the version per platform (agent updates) or the mode (OS updates), counts, who started it, and when it started and ended;
  - `rollout_targets`: one row per server, with its wave, position, state, the times it was requested, came back, was stable and rebooted, the outcome and the reason. Agent updates add the from and to version; OS updates add the run's id, the removals' hash and the packages' count.
- **`RolloutWorker`** (a hosted service, a round every 10 s, one at a time through `RunGuard`):
  - **starts the next servers** when the wave, the window and the limits allow:
    - agent updates by sending `agent-update` (§8.2);
    - OS updates through `OsUpdatesService`, as a person's run, with `RequestedByName` *rollout "Night", started by …*;
  - **follows each server** through its states;
  - **writes the rollout's log.**

  Its state is in the database, so a restart of PNMTD continues where it stopped.
- **A server's states:**
  - agent updates: waiting → requested → downloading → installing → back on x.y.z → stable (m:ss left) → rebooting → done;
  - OS updates: waiting → requested → running (the log live) → succeeded or warnings → stable (m:ss left) → rebooting → done;
  - the other ends: skipped (why), offline, refused (why), rolled back, failed (why).

  The agent reports the steps (`agent-update-progress`, and the OS update run's messages as built). PNMTD sees the rest itself.
- **Never together:**
  - A server is in one running rollout at a time, of either kind.
  - **An agent update waits** while an OS update runs on the server, whether a rollout or a person started it. **An OS update waits** while the agent is updating.
  - Rollouts of the two kinds may run at the same time on different servers.
- ***Pause*** lets the running servers finish and starts no new ones. ***Stop*** does the same and ends the rollout.
- **The system sensor *Rollouts*:**
  - 220 when no rollout needs a person;
  - **935**, a warning, when a rollout paused after a failure and waits for someone;
  - **435** when one stopped after failures;
  - the message names the rollout, its kind and the servers.
- **Rights:** per kind (§8.4). Audited as `RolloutStarted`, `…Paused`, `…Resumed`, `…Stopped`, `…PresetChanged`, with the kind.
- **Not for Cookie or MCP.**

#### 8.4.3 The monitoring view

- ***Admin → Servers → Rollouts*** lists every rollout: its kind, name and state, the version or mode, a progress bar (done, running, waiting, failed, skipped), who started it and when, and the estimated end. It can be filtered by kind.
- **Before a rollout starts, a preview** shows:
  - the waves as they will run;
  - the skipped servers, and why;
  - the estimated time;
  - for OS updates, each server's pending packages and what a full upgrade would remove (§8.4.4);
  - the options, which can be changed there.
- **A rollout's page:**
  - **Header:** kind, state, version or mode, who and when, the estimate; *Pause*, *Resume*, *Stop*, *Retry failed*. Once the rollout has started, the options show folded and read only.
  - **Waves:** one block per wave, with a row per server:
    - the server, linked;
    - its state and how long it has been in it (*stable, 6:12 left*);
    - agent updates: from → to, and the agent log's last line;
    - OS updates: the packages upgraded, installed and removed; the run's log, live and downloadable, as on the *OS updates* tab; *reboot needed*; the services left on old libraries;
    - the reboot;
    - for a failure, why.

    Filters: failed, running, waiting, skipped.
  - **Timeline:** the rollout's log, for example: started; wave 2 started; srv-db1 rolled back: "…"; paused after 1 failure; resumed by …
  - **Live:** refreshed every 2 s while the rollout runs.
- **Elsewhere:**
  - *Admin → Servers* shows a strip while a rollout runs: *1 rollout running: 12 of 40*.
  - The dashboard's *OS updates* card shows a running OS update rollout.
  - A server in a rollout shows *Updating (rollout "Night")* in its status strip.

#### 8.4.4 What only OS updates have

- **The mode:** *upgrade* (`--with-new-pkgs`, never removes) or *full upgrade* (may remove; Proxmox VE needs it). The rollout runs every server in the same mode. The default is upgrade.
- **Lists first:** run `apt-get update` on each server just before its upgrade (on by default), so it installs what is current then, not what was current at the preview.
- **Removals (full upgrade):**
  - the preview records each server's removals and their hash (`AptPlan.RemovalsHash`);
  - the run repeats that hash, so the agent refuses when they changed, as for one server;
  - **servers whose upgrade would remove packages:** skip them (the default), or include them with the removals shown in the preview;
  - a server refused because its removals changed counts as *refused (removals changed)*, not as failed. It can be taken again after a new preview.
- **What the rollout installs:** every pending update, as the *OS updates* tab does. *Security updates only* isn't there: the OS updates plan leaves it for later (its §13).
- **Services:** PNMT still restarts none of them (D4). The view lists the ones needrestart names, and the reboot option covers what they need.
---

## 9. The command lines and the Windows window (item 7)

### 9.1 Linux: `pnmt-agent`

- **`config check`** lists the new lines: reboots and updates from PNMT.
- **New commands,** for root only. Each edits only its own block of `config.yaml` and keeps every comment:
  - a line-based writer next to `ConfigYaml` does the editing;
  - the file stays root's with mode 0644 and is written atomically;
  - the inotify watch applies the change.

```
pnmt-agent config reboot on|off
pnmt-agent config reboot at 04:00[,22:30] [--days sat,sun]
pnmt-agent config reboot anytime
pnmt-agent config remote-update on|off
pnmt-agent reboot [status|cancel]          # the reboot PNMT asked for
```

- **The template** (`Rights/config.yaml`, embedded) gets both blocks, with comments.
  - The join writes it only when no file exists. An existing file gets a block from the first command that sets it; until then the defaults apply.
- **`status`** shows the pending reboot and whether PNMT may update the agent.

### 9.2 Windows: `pnmt-sensor.exe`

- **The same verbs:** `config`, `config reboot on|off|anytime|at 04:00 [--days …]`, `config remote-update on|off`, `reboot status|cancel`.
- They write `remote-policy.json`. The executable already runs as an administrator (`requireAdministrator`).

### 9.3 The Windows window

- **The existing tabs stay as they are:** *Status*, *Scripts*, *WMI*, *Log*.
- **New: a *Remote* tab,** between *Scripts* and *WMI*, built like `ScriptsTab` with `Card`, `Kit` and `Theme`:
  - **Card *Reboots from PNMT*:**
    - *Allow PNMT to reboot this computer* (a checkbox);
    - *Only at these times* (a box with `04:00` and the days Mon to Sun as checkboxes), or *At any time, with a minute's notice*;
    - the pending reboot, with *Cancel*;
    - *Save*, and a muted note.
  - **Card *Updates from PNMT*:**
    - *Allow PNMT to update this agent* (a checkbox);
    - a muted note: "Signed with PNMT's key from the join, and rolled back if it doesn't run within 30 seconds."
    - *Save*.
  - **Saving:** `WindowsRights` notices the file and the agent reconnects. The note says "Saved; the agent tells PNMT." The service doesn't restart.
- **On the *Status* tab,** the *Update* card gains one muted line, "PNMT may start updates: no (Remote tab)". Nothing else moves.
- **Checked at 100 % and 150 % scaling.**

---

## 10. DNS zones (items 1 to 3)

### 10.1 The first view (item 1)

- **The *Records* panel shows only the mismatches**: records that neither match nor are ignored, with their number.
- **Below them, *All records (N)*,** collapsed. It opens the full table with the *Ignore* column, through a button with `aria-expanded`, as `DnsZonesView`'s history does.
  - The browser remembers whether it is open.
  - Ignored records show muted.
- **With no mismatches:** "All N records match", with the same collapsed section below.
- **This replaces the *Mismatches only* switch.**

### 10.2 What has to change first

- **Today:**
  - The zone text (`DnsZoneEntity.ZoneFileContent`) is the reference, and the entries are derived from it.
  - No code writes the text.
  - **The parser** reads only `name TTL IN TYPE value` lines. It doesn't handle:
    - `$ORIGIN`, `$TTL` or `@`;
    - relative names;
    - an omitted TTL or class;
    - comments at the end of a line;
    - TXT records in several strings or in parentheses.

    It also drops the MX priority.
  - **Reprocessing** (`DnsCheckTask.UpdateZonesThatRequireProcessing`, every 15 s) matches entries by name, type and value. A changed value is therefore deleted and added again, and loses its id, *Ignore* and failure count.
- **Step 1: the parser.**
  - It reads the zone as lines, each with its record and its position (`DnsZoneLine`).
  - It understands everything listed above.
  - It normalises for comparison as it does today.
  - A test checks that today's zones (the dev seed and fixtures) parse to the same entries.
- **Step 2: the writer.** `DnsZoneEditor` (pure functions, tested) replaces, adds or deletes one record in the text:
  - **It changes only that line's TTL and data,** and keeps comments and layout.
  - **A new record** goes after the last record with the same name, otherwise at the end. Its name is relative where the file uses `$ORIGIN`.
  - **The SOA serial goes up by 1,** in `YYYYMMDDnn` form where it already looks like a date.
  - **The result must parse** to the old entries plus exactly the change; otherwise the edit is refused.
- **Step 3: keeping the entries.**
  - An edit changes its entry row and the text in the same transaction, so the entry keeps its id and *Ignore*.
  - Reprocessing matches a changed value one to one by name and type, where there is only one candidate.
  - Then `ForceUpdate`, so the check runs within seconds.
- **MX entries gain `Priority`,** so the editor can write it back. The check compares it too: a changed priority is a mismatch (§14.1, question 14).

### 10.3 Editing a record (item 2)

- **Clicking a row** (Monitoring: Edit) turns it into fields:
  - the TTL;
  - the value: MX as priority and host; SRV as priority, weight, port and target; TXT as plain text, which PNMT quotes.
- **Name and type stay.** Changing either means deleting the record and adding another.
- ***Save*** calls `PUT /api/v1/dns-zones/{id}/records/{recordId}`.
  - `DnsRecordRequest` gains `ttl`, `value` and `zoneVersion`.
  - It answers 409 when the zone changed since the page loaded it.
  - It is audited as `DnsRecordChanged`. The audit log records the text's diff already (`[AuditText]`).
- ***Delete*** is in the same row, confirmed with `ask()`.

### 10.4 Accepting the resolvers' answer (item 2)

- **Mismatched rows get *Accept the actual value…***.
- **It accepts per name and type** (the record set), not per row.
  - The resolvers' whole answer replaces the zone file's records of that name and type.
  - Answers from a round-robin set can't be paired with rows reliably: `DnsCheckTask` assigns them to the first unmatched entry. Accepting one row of such a set would be a guess.
- **The dialog** follows `AcceptChangeDialog.vue`: a checkbox has to be ticked.

  > **Make the resolvers' answer the reference?** PNMT trusts the zone file. Accepting writes what the resolvers answer right now into it, and PNMT stops reporting this difference. If the change wasn't yours (a hijacked domain, a mistake at the provider, a poisoned resolver), PNMT will take the wrong value for the right one. Check it with your DNS provider first. This changes PNMT's zone file only, not the zone at your provider.
  >
  > ☐ I checked that `203.0.113.7` is right.

- **The endpoint:** `POST /api/v1/dns-zones/{id}/records/accept { name, type, confirmed: true, zoneVersion }`.
  - It is audited as `DnsRecordAccepted`, with the old and the new values.
  - It writes a zone log entry of a new type, `ENTRY_ACCEPTED`.
- **It takes the last check's answers only.** If that check is older than the zone's interval, it is refused: "Check again first."

### 10.5 Adding a record (item 3)

- ***Add record*** above the table opens a form:
  - the name: `@`, relative, or full;
  - the type: A, AAAA, CNAME, MX, TXT, SRV, NS, CAA or PTR;
  - the TTL, the zone's `$TTL` by default;
  - the value's fields for the type.

  *Look up* asks the resolvers and fills in what they answer. The form saves through `POST /api/v1/dns-zones/{id}/records`.
- **Answers the zone file lacks:**
  - The check already finds them, but only logs them ("Actual value contains more").
  - They become *Not in the zone file* rows under the mismatches, each with *Add to zone file*, confirmed as in §10.4.

### 10.6 Bugs fixed on the way

- A null result after a caught `DnsResponseException` throws at `DnsCheckTask.cs:211`.
- `NewDnsLogEntry` ignores its type and writes every entry as `ENTRY_DISCREPANCY`.
- Ignored records are still queried and written.
- `DnsZoneFormView.vue`'s default template has no SOA, so the validator refuses it.

---

## 11. Rights

| Action | Right | Audit |
|---|---|---|
| Acknowledging a sensor or an alarm | **Monitoring: Acknowledge**, new (§4.2) | `SensorAcknowledged`, `SensorAlarmAcknowledged` |
| Acknowledgement settings, server conditions and login warnings, routers' login warnings | Monitoring: Edit, as the sensor's and the agent's settings today | Through the entities, as today |
| A notification rule's *Warnings* switch | As the rule's other fields today | As today |
| OS update settings | Servers: Manage, as today | As today |
| Defaults for new servers, and applying them | Servers: Manage | `ServerDefaultsApplied` |
| Asking for or cancelling a reboot | Servers: Run | `ServerRebootRequested`, `ServerRebootCancelled` |
| Updating agents: one server, agent-update rollouts and their presets | Servers: Manage | `RolloutStarted`, `…Paused`, `…Resumed`, `…Stopped`, `…PresetChanged`, with the kind |
| OS-update rollouts and their presets | Servers: Run, as installing OS updates on one server | The same |
| Editing, accepting or adding DNS records | Monitoring: Edit | `DnsRecordChanged`, `DnsRecordAccepted`, `DnsRecordAdded`, `DnsRecordDeleted` |

**Cookie and MCP get none of these actions.** MCP's DNS tools stay read only (`docs/mcp-plan.md`).

---

## 12. Order of work

| Step | Items | Release | Agents |
|---|---|---|---|
| 1 | 9: `StatusCodeRules`, the Warning state, the rules' *Warnings* switch, UI | 1.31.0 | – |
| 2 | 8, 12: Monitoring: Acknowledge, acknowledgeable sensors, `AcknowledgeBox`, the dialog | 1.31.0 | – |
| 3 | 4, 11: `sensor_alarms`, `ServerCondition`, the *Settings* tab, login warnings on servers, the defaults for new servers | 1.32.0 | – (the agents already send the logins) |
| 4 | 10, 11: the poll interval's label, presets and jitter; login warnings on routers | 1.32.0 | – |
| 5 | 1, 2, 3: the parser, the writer, the first view, editing, accepting, adding | 1.33.0, or earlier: it depends on nothing above | – |
| 6 | 5, 6, 7: the agents' new rights, reboots, updates from PNMT with their progress messages, the command lines, the window's *Remote* tab | 1.34.0 and `sensor-1.34.0` | Both |
| 7 | 6 (review): rollouts of both kinds, presets, the monitoring view, the system sensor *Rollouts* | 1.35.0 | – (step 6's agents send what agent updates need; OS updates use the runs as built) |

- **Steps 1 to 4 build on each other.** Step 5 stands alone. Step 6 needs only step 3's *Settings* tab, for its read-only panel. Step 7 needs step 6.
- **New agent features go by capability** (`reboot.v1`, `update.remote.v1`). An older agent doesn't announce them, and PNMT greys out what it can't do, with the reason. The feature level of `docs/agent-feature-level-plan.md` isn't built, and this plan doesn't need it.

---

## 13. Tests

- **Step 1:**
  - `KindOf` at the edges (399, 400, 899, 900, 999, 1000);
  - the SQL parity test (§3.1) and the guard test;
  - `NotificationRuleTriggerLogic.Eval` for every rule type and every pair of kinds, with and without *Warnings*: Failure → Warning is *back to OK* without it; OK → Warning alerts only with it;
  - `MonitoringState`: a warning in a host and in an ENCAPSULADED parent; uptime that counts a warning as up;
  - the sensor API's contract tests, unchanged, with a 9xx code on `/read`.
- **Step 2:**
  - the rights: Acknowledge may acknowledge but not change the settings; Edit includes Acknowledge; groups keep their levels after the enum grows;
  - `confirmed` missing; nothing to acknowledge;
  - a code outside 0 to 399 refused;
  - the name in the message;
  - VALUECHECK not recomputing the acknowledgement's code;
  - a heartbeat that fails again after interval plus grace period.
- **Step 3**, with a fake clock (fake clocks start on whole seconds from one read):
  - a burst stays bad across heartbeats, for days, until it is acknowledged;
  - a repeat adds to the count, and a burst after an acknowledgement raises a new alarm;
  - an acknowledgement writes the name and the next open alarm;
  - a restart with an alarm open keeps the state bad and keeps the 251/261 event;
  - switching a condition off ends its alarms;
  - the dedupe keeps one row per unchanged condition;
  - the settings migrate from the old columns;
  - login warnings: each setting of §5.4, the excepted accounts and networks, PNMT's own script runs skipped;
  - the defaults: a join copies them; *Apply* changes only the chosen panels and servers, and its preview matches what it does.
- **Step 4:**
  - a router login raises 944;
  - the `pnmt` poll and an admin job don't;
  - the poll's condition order;
  - the interval's maximum and the jitter's spread.
- **Step 5:**
  - the parser over today's zones;
  - the writer's round trip with comments, `$ORIGIN`, `@`, relative names, TXT in several strings and MX;
  - the serial;
  - accepting a round-robin set;
  - adding a record;
  - 409 on an old `zoneVersion`;
  - the entry keeping its id and *Ignore*;
  - a changed MX priority as a mismatch.
- **Step 6:**
  - `config.yaml` with and without the `reboot` and `agent_update` blocks, and a refused file;
  - `LocalSchedule` across daylight saving time, days, and a missed time;
  - the YAML writer keeping comments;
  - `remote-policy.json` and `WindowsRights`;
  - refusals with their texts;
  - `SignedRequests` holding the new types;
  - the guard that only `RemoteUpdateFeature` calls the updater;
  - the progress messages and `LastUpdate` after an update and after a rollback.

  Lab checks on Debian 12 and Windows Server 2022: a reboot at the next time, *anytime*, cancelling, and a remote update with its rollback.
- **Step 7**, with simulated agents (`pnmtd agent simulate`) and a fake clock:
  - canary, waves, concurrency and the pause between waves;
  - the window across midnight in two time zones;
  - each check failing (not back, unstable, worse state, rolled back) and *stop after*;
  - offline servers under each option;
  - the version changing mid-rollout;
  - reboots after the update;
  - quiet while updating;
  - a restart of PNMTD mid-rollout;
  - 935 and 435 on the system sensor;
  - OS updates: refused for the mode or for changed removals; *Failed*, *Lost* and *Warnings* under each option; past the time limit while the run goes on; a service stopped after the upgrade; *only when needed* rebooting just the servers with `/run/reboot-required`;
  - never together: an agent update waits for a running OS update (a rollout's or a person's) and the other way round; a server in two rollouts at once refused;
  - the rights per kind: Servers: Run may start an OS-update rollout but not an agent-update one.

---

## 14. Decisions and open questions

### 14.1 The review's answers

| # | Question | Answer |
|---|---|---|
| 1 | The warning range | **900 to 999.** 1000 and above stay failures (§3.1) |
| 2 | Do warnings notify? | **Only through rules that include them:** a switch per rule, off by default (§3.3.1) |
| 3 | Uptime | **A warning counts as up** (§3.3) |
| 4 | Who may acknowledge | **A new right, Monitoring: Acknowledge,** between Details and Edit (§4.2) |
| 5 | Which simple types can be acknowledged | **As proposed:** SIMPLE, VALUECHECK, HEARTBEAT, HEARTBEAT_VALUECHECK (§4.1) |
| 6 | Where servers show the button | **On *Overview* too,** besides the Configuration box on *Events* (§4.3) |
| 7 | Bursts of failed logins | **Off, Warning or Failure, and no clearing by itself:** only an acknowledgement ends an alarm. This holds for every alarm (§5.2, §5.3) |
| 8 | Which logins warn | **Successful and failed, remote and console, every account, and each of these can be set** (§5.4) |
| 9 | Linux servers already joined | **Rebootable at 04:00 by default** after the agent update. The release notes and `deploy/README.md` say it clearly (§7) |
| 10 | Updating many agents | **Yes, with many options and a good monitoring view:** the rollouts of §8.4, waiting for approval (§14.2) |
| 11 | Defaults for new servers | **In this run** (§5.7) |
| 12 | What a DNS edit changes | **PNMT's zone file only,** not the zone at the provider (§10) |
| 13 | `ADVANCED_WARNING` (296) | Stays a success (§3.4) |
| 14 | MX priority | A changed priority counts as a mismatch once entries store it (§10.2) |
| 15 | The access watch's *Expected* answers | Don't silence login warnings in this run (§5.4) |
| 16 | Agent updates or OS updates in rollouts | **Both, never together:** each rollout is one kind or the other, and a server is never in both at once (§8.4) |

### 14.2 To approve: the rollouts (§8.4)

1. **The options and their defaults** in §8.4.1 and §8.4.4:
   - **both kinds:**
     - canary 1, waves of 5, 2 at a time, 10 min between waves;
     - stable for 10 min;
     - stop and pause after 1 failure;
   - **agent updates:** back within 5 min, no reboot, quiet for 30 min;
   - **OS updates:**
     - upgrade, not full upgrade;
     - `apt-get update` first;
     - skip servers whose upgrade would remove packages;
     - the run done within 60 min;
     - every service that ran before still runs;
     - *Warnings* counts as done;
     - reboot only when needed, at the next allowed time;
     - quiet for 120 min.

   Is anything missing, or wrong by default?
2. **One server's *Update* button is an agent-update rollout of one,** with the preset *Default*, so every agent update is followed in the same place. A single server's OS update stays on its *OS updates* tab, as built.
3. **Quiet while updating,** on by default: no notifications for the server's own sensor during its update (at most 30 or 120 min), while the events are still written.
4. **Problems reported through the system sensor *Rollouts*** (935 paused, 435 stopped), so the existing notification rules reach people. Is that enough, rather than an e-mail to whoever started the rollout?

---

## 15. Documents to update

- **`docs/features.md`:**
  - *Sensors*: the third range;
  - *DNS zones*: editing, accepting, adding;
  - *Windows servers*, *Linux servers*: conditions, alarms, the *Settings* tab, login warnings, reboots;
  - *OS updates*: the settings moved, and rollouts over many servers;
  - *The agents' versions*: updates from PNMT where allowed, and rollouts;
  - *MikroTik routers*: poll interval, login warnings.
- **README:** the line on codes (118), and the features list.
- **`deploy/README.md`:**
  - the `reboot` and `agent_update` blocks;
  - the Windows *Remote* tab;
  - the new command-line verbs.
- **`docs/windows-sensor-plan.md` §8.2 and `docs/linux-sensor-plan.md` §9.2:** conditions and alarms.
- **`docs/linux-os-updates-plan.md`:** D4 and §13 (reboots), §13's *upgrading many servers, in waves* (now §8.4 here), and §10.1 item 6 (the settings moved).
- **`docs/agent-update-plan.md` §7:** the exception.
- **`docs/mikrotik-plan.md` §5.2 and §5.3:** the jitter, and the order of conditions.
- **`docs/cookie-access-plan.md`:** its non-goal "454 and 464 stay as they are" now points here.
- **The web UI's Documentation pages:** the status codes and their pairs, and `MarkdownDocs.vue`'s state diagram ("Failing → OK: code < 400").
- **`docs/agent-update-plan.md` §8 (the web UI):** the *Update* button and the rollouts.
- **The release notes of each step,** with §3.5's note in 1.31.0 (warnings and the rules' new switch) and §7's in 1.34.0 (Linux servers rebootable by default).

---

## 16. As built

**Built on 2026-11-28: all seven steps,** each merged on master (`ace83e9`, `4487f62`, `4a7839d`, `502be52`, `6860ddb`, `93eeeec`). Six migrations: `FixRun1WarningsAcknowledge`, `FixRun1DnsEditing`, `FixRun1ServerAlarms`, `FixRun1AgentRebootUpdate`, `FixRun1MikrotikLogins`, `FixRun1Rollouts`. The rollouts' defaults (§14.2) were approved as proposed. No release yet.

### 16.1 Steps 1 and 2: the Warning state, and acknowledging sensors

**Where it is:**
- **The rule:** `PNMTD.Lib/Models/StatusCodeRules.cs` (also `WarningOffset` and `WarningOf`: 454 → 954), and the web UI's `src/api/statusCodes.ts` (`codeKind`, `isProblem`). `StatusCodeGuardTests` is the guard; `MonitoringQueriesTests` has the SQL parity test.
- **Notifications:** `NotificationRuleTriggerLogic.Eval(…, warnings)` and `Subject`, `NotificationRuleEntity.Warnings`, and the Notification manager's *Warnings no rule sends*.
- **The upgrade:** `PNMTD/Data/WarningsUpgrade.cs`.
- **Acknowledging:** `SensorService.AcknowledgeAsync` behind `POST /api/v1/sensors/{id}/acknowledge`, `PNMTD/Auth/Actor.cs`, and `views/sensors/acknowledge/` (`AcknowledgeBox`, `AcknowledgeDialog`, `AcknowledgeConfigRows`).

**Where it differs from the plan:**
- **The upgrade's log line** comes from the start-up migrator, once, before the migration that adds the rules' `Warnings` column (`WarningsUpgrade.Pending`), not from the migration itself. A new database logs nothing.
- **The Notification manager's list** (§3.3.1, §3.5) holds at most 500 sensors: the active ones that warn now or had a 900–999 event in the last 90 days, and that no enabled rule reaching someone covers with *Warnings* on.
- **`Actor.Of` is the one reading of the claims,** and `AuditWho`, `LocationActor` and `UdpViews` call it. They stay, where §4.2 had it replace them.
- **Acknowledging refuses more than §4.2 lists:**
  - 400 `confirmation_required` without `confirmed: true`;
  - 403 for an MCP token, or anything that isn't a signed-in person;
  - a note of more than 500 characters;
  - 409 `nothing_to_acknowledge` also for a sensor without any event.
- **The level's text:** "Details, plus acknowledging sensors and their alarms: it ends their open problem and changes nothing about the sensor." *Edit*'s text now starts "Acknowledge, plus …".

**Tests:** `AcknowledgeTests`, `WarningTests`, `StatusCodeGuardTests`, `NotificationRuleTriggerLogicTest`, `MonitoringQueriesTests`; in the web UI, `statusCodes.test.ts` and `Acknowledge.test.ts`.

### 16.2 Step 3: servers' conditions, alarms, the *Settings* tab and the defaults

**Where it is:**
- **The alarms:** `PNMTD/Alarms/` (`SensorAlarmService`, generic per sensor, with the `ISensorConditionWriter` hook; `ServerAlarmSettings`).
- **The condition and the logins:** `PNMTD/Agents/ServerConditions.cs`, `ServerLoginAlarms.cs` and `ServerSettingsChanges.cs`.
- **The defaults:** `AgentDefaultsService`; the API in `AlarmControllers.cs`.
- **Migration `FixRun1ServerAlarms`:** `sensor_alarms`; `agents.AlarmSettings` (jsonb), filled from the seven old columns, which it drops; `agent_setting_defaults`, with §5.3's defaults for both platforms.
- **The web UI:** `AgentSettingsTab.vue`, `ServerConditionsForm.vue`, `ServerLoginsForm.vue`, `alarms/SensorAlarmsPanel.vue`, the status strip's tag, and `admin/servers/DefaultsTab.vue` with `ApplyDefaultsDialog.vue`.

**Where it differs from the plan:**
- **The *Settings* tab's panel 4, *What this server allows PNMT* (§5.5), came with step 7** (`ServerRemotePanel.vue`, §16.6). Until then the tab had a placeholder, and what a server allows showed only elsewhere (§16.5).
- **A condition moved between Warning and Failure** gives its open alarms the new level and code. Switched off, it ends them (`setting-off`), as planned.
- **Notes don't cover a bad state:** after an event in the OK range the condition is written again when it is bad, so the sensor stays bad. These are changes (253, 263, a key removal included), admin logins (254, 264) and an upgrade (265).
- **The condition is written between heartbeats** when an alarm is raised, acknowledged or ended. It uses the last heartbeat's clock and problems, and writes nothing while 460 holds.
- **Login warnings never raise for:**
  - PNMT's own script runs, as planned;
  - lockouts and RDP connection records, which the bursts have;
  - Linux's invalid users (the internet's scanners);
  - logins older than 24 hours when they arrive (the access watch's `LateAfter`).
- **The kinds by platform:** Windows offers remote, console and network; Linux remote, console, elevation and file transfer.
- **The settings API:**
  - `PUT …/settings` is audited as `AgentSettingsChanged`, the existing event, not `AgentServerSettings` (§5.3);
  - `GET` needs Monitoring: View.
- **The defaults' API:**
  - `GET /api/v1/agents/defaults`;
  - `PUT …/{platform}`, audited as `ServerDefaultsChanged`, which §11 doesn't list;
  - `POST …/{platform}/preview`, and `…/apply` with `confirmed` (`ServerDefaultsApplied`).
- ***Apply to existing servers…* chooses the servers in its dialog:** all of the platform, a location's, or chosen ones. Not the selection from the servers list (§5.7).
- **Ended alarms are kept `Agents__KeepAlarmsDays` (180) days,** a setting.
- **Acknowledging an alarm** answers 409 when it ended already, or, for *all*, when none is open.
- **The conditions table shows 466 and 467 read only,** with their switches. The *Settings* tab's OS updates panel sets them, for Servers: Manage.

**Tests:** `ServerAlarmTests`, `ServerAlarmMigrationTests`, `ServerDefaultsTests`, `ServerLoginAlarmTests`; in the web UI, `serverSettings.test.ts`, `alarmsFormat.test.ts` and `defaultsFormat.test.ts`.

### 16.3 Step 4: MikroTik routers' poll interval and login warnings

**Where it is:**
- **The poll:** `RouterPoller` (`MaximumIntervalSeconds`, `Jitter`, `NextPollAt`), `RouterPollService` (each poll's SSH time), and `SensorService`'s check of 60 seconds to 24 hours.
- **The login warnings:** `PNMTD/Alarms/RouterLoginAlarmSettings.cs`, `PNMTD/Mikrotik/RouterLoginAlarms.cs` and `RouterOwnLogins.cs`. `RouterLoginStore` hands them a poll's new and grown logins.
- **The condition:** `PNMTD/Mikrotik/RouterConditions.cs`, the `ISensorConditionWriter` of `MIKROTIK`.
- **Migration `FixRun1MikrotikLogins`:** `mikrotik_routers.LastPollMilliseconds`, and `LoginAlarms` (jsonb; null is the defaults).
- **The web UI:** `PollEveryField`, `PollEveryRow` and `pollInterval.ts`; `RouterLoginFields` in `MikrotikFields` (the sensor form and the settings dialog); the *Setup* tab's and the status strip's polling lines and the strip's alarms tag.

**Where it differs from the plan:**
- **The login settings are one jsonb column,** not columns of their own (§6.2), read through `RouterLoginAlarmSettings.Of`, which is off for *WireGuard only* routers whatever it says.
- **Successful and failed are two switches,** and **every way is on** once the setting is: WinBox, WebFig, API, SSH, Telnet, FTP and the console.
- **These never raise an alarm:**
  - PNMT's own logins, as planned: `pnmt` from PNMTD's address, a failure included, and PNMT's admin jobs while they run, two minutes either side. `RouterOwnLogins` holds that rule for the access watch too;
  - the first read of a router's log, which is history;
  - a login read later than 24 hours, or two poll intervals where that is longer.
- **The setting relevels or ends its open alarms at once,** and the condition is written right away, as on servers (§16.2). It is written at once on an acknowledgement too, from what the last poll stored.
- **The jitter** comes from a SHA-256 of the sensor id, so routers made in sequence spread too.
- **The presets** read *Every minute*, *Every 5 minutes*, *Every 15 minutes* and *Hourly*. A custom value is in minutes or hours.
- **How each poll connects,** on the *Setup* tab and the status strip: "Connects over SSH for each poll", "Connects over SSH through the WireGuard tunnel for each poll", or "WireGuard only: no SSH, each poll looks at the tunnel's handshake".
- **One acknowledge box:** `AcknowledgeBox` holds a server's or router's alarms too, and `SensorAlarmsPanel` uses the same `AcknowledgeDialog`. The alarms' acknowledgement takes its person from `Actor.Of` now, as a sensor's does.
- **The status-code catalog** (`SystemService`) lists the codes of §3.4 only since this step: 435/935, 444/944, 455/955, 468/968, 953, 954 and 962 to 965. 435 and 935 are listed although step 7 isn't built.

**Tests:** `PNMTD.Tests/Mikrotik/RouterAlarmTests.cs`; in the web UI, `pollInterval.test.ts`, `mikrotikDraft.test.ts` and `Acknowledge.test.ts`.

### 16.4 Step 5: DNS zones

**Where it is:**
- **The parser and the writer:** `PNMTD/Services/DnsZones/`: `DnsZoneFile` with positions, `DnsZoneEditor`, `DnsZoneEntries.Reconcile`, `DnsAnswers`, `DnsRecordInput`, `DnsRecordValues`, `DnsResolver`.
- **The service and the check:** `DnsZoneService`, `DnsCheckTask`.
- **Migration `FixRun1DnsEditing`:** `dnszones.LastAnswers` (jsonb), and the entries' `Priority` and `ActualPriority`.
- **The web UI:** `views/dns/`: `DnsRecordsTable`, `DnsRecordFields`, `DnsAcceptDialog`, `DnsRecordAddDialog`, `dnsState.ts`.

**Where it differs from the plan:**
- **The last check's answers are stored on the zone** (`LastAnswers`, per name and type), for accepting and for *Not in the zone file*. Accepting takes that answer, not a new one.
- **More refusals than §10.3 and §10.4 name:**
  - accepting: 409 `check_again` (no stored answer, or one older than the zone's interval), `no_answer`, `answer_changed` (the page sends the values it showed), `not_checked` (ignored records) and `no_change`; 400 `confirmation_required` without `confirmed`;
  - every edit: 409 `zone_changed`, `zone_processing` (while the check still reads a text saved as a whole), `zone_edit_refused` (the editor's own check) and `record_not_in_file`.
- **The SOA record** is neither edited nor deleted in a row: it changes in the zone file itself.
- **Adding refuses** a CNAME beside other records of its name, and a record the file already has.
- **CAA** is a new record type (`DnsZoneResourceType.CAA`).
- **Two endpoints more:**
  - `DELETE /api/v1/dns-zones/{id}/records/{recordId}?zoneVersion=`;
  - `POST …/{id}/lookup` for *Look up* (Monitoring: Edit, not audited).
- **The `PUT` keeps `DnsRecordUpdated`** for *Ignore*, next to `DnsRecordChanged`.
- ***Add to zone file…*** on a *Not in the zone file* row goes through the add endpoint, behind the same warning and checkbox as accepting.
- **The serial:** a date serial of an earlier day becomes today's first (`…00`); today's, or a later one, goes up by one. Any other serial goes up by one.

**Tests:** `DnsRecordsApiTests`, `DnsZoneEditorTests`, and `DnsZoneFileTests` with `LegacyDnsZoneFile` (the old parser) and today's zones as fixtures in `PNMTD.Tests/Fixtures/Dns/`; in the web UI, `DnsZoneView.test.ts` and `dnsState.test.ts`.

### 16.5 Step 6: reboots and agent updates from PNMT, the command lines and the window

**Where it is:**
- **Agents, shared:** `PNMTD.Sensor.Core/Reboot/RebootFeature.cs`, `Update/RemoteUpdateFeature.cs`, `Rights/RemotePolicy.cs` (with `WindowsRights`) and `Rights/RemoteRefusals.cs`; `PNMTD.Lib/Agent/LocalSchedule.cs` and `AgentRemote.cs`.
- **Linux:** `ConfigYaml`, `ConfigYamlEdit` (the line-based writer) and `Platform/LinuxRemote.cs`.
- **Windows:** `Service/WindowsRemote.cs` and `Ui/RemoteTab.cs`.
- **PNMTD:** `PNMTD/Agents/AgentRemote.cs` (`ServerReboots`, `AgentRemoteUpdates`) and `AgentRemoteControllers.cs`. Migration `FixRun1AgentRebootUpdate`: `agent_remote_updates` and `agents.PendingReboot`. `pnmtd agent simulate` answers both requests.
- **The web UI:** `RebootButton`, `RebootDialog`, `PendingReboot`, `AgentRemoteUpdate` and `remoteFormat.ts`, in `views/sensors/agent/`.

**Where it differs from the plan:**
- ***Update to x.y.z* came as a request of its own** (§8.3), before the rollouts. **Since step 7 it starts a rollout of one,** as planned (§16.6).
  - Each request is a row of `agent_remote_updates`; the rollouts start theirs through the same `AgentRemoteUpdates.RequestAsync`.
  - `POST /api/v1/agents/servers/{id}/agent-update` stays, audited as `AgentUpdateRequested`, which §11 doesn't list. The web UI no longer uses it.
- **PNMT's own refusals** (409):
  - updates: `agent_outdated`, `refused_by_server`, `same_version`, `version_not_offered`, `update_in_progress` and `agent_offline`;
  - cancelling a reboot: `nothing_pending`;
  - the agent's refusal is `agent_refused`, and no answer in time `agent_timeout`.
- **How long an update may take:** the agent refuses one while another runs, and records one without an outcome after 30 minutes as failed. PNMTD marks a request without an outcome after an hour as lost.
- **The updater runs as a hidden `update --request <id>`,** not `update --quiet` (§8.2). Its steps and outcome go to the state folder: `update-request.json`, `update-progress.json` and `last-update.json`.
- **`LocalSchedule` is in `PNMTD.Lib`,** not `PNMTD.Sensor.Core` (§7.2). The OS updates' slot uses it too.
- **A reboot that waits also ends:**
  - when the machine no longer allows it;
  - as a problem, when `shutdown` didn't take the server down within 10 minutes (cancelled on the machine).
- **Reboot times:** a `reboot.at` without a time refuses reboots, and a time or a day that can't be read turns them off.
- **The heartbeat also carries the next allowed time,** for the dialog's "today 04:00 server time, in 5 h 12 min".
- **`config reboot …` keeps `config.yaml`'s mode** (at most 0644; the join writes 0600), not "mode 0644" (§9.1). It refuses a refused file, or a link.
- **What a server allows** is on the *Settings* tab only since step 7 (§16.2). It shows in other places too:
  - the Linux *Agent* tab lists *Reboots from PNMT* and *Updates from PNMT* with the other `config.yaml` rights, each with the line that grants it;
  - both overviews show what reboots the server allows;
  - the *Agent* tab's update panel shows what blocks an update.
- **The *OS updates* tab's button** reads *Reboot within a minute* where the server allows reboots at any time.
- **The Windows *Remote* tab:**
  - the times are one box (`HH:mm`, separated by commas), with the days as checkboxes;
  - the *Updates* card also shows how the last update PNMT asked for ended.

**Tests:** `PNMTD.Tests/Agents/AgentRemoteTests.cs`, `Linux/RemoteAgentTests.cs` (with the guard of §8.1, `OnlyRemoteUpdateFeatureStartsTheUpdaterFromTheService`) and `Windows/RemotePolicyTests.cs`; in the web UI, `remoteFormat.test.ts` and `linuxFormat.test.ts`.

**Not recorded:** the lab checks of §13 on Debian 12 and Windows Server 2022.

### 16.6 Step 7: rollouts

**Where it is:**
- **PNMTD:** `PNMTD/Rollouts/`: `RolloutService` (the API's side, the preview, the presets), `RolloutWorker`, `RolloutRules` (the options, the waves, the window, the estimate, `ServerClock`) and `RolloutSensor` (the system sensor, `RolloutQuiet`). `RolloutsController` serves `/api/v1/rollouts`.
- **Migration `FixRun1Rollouts`:** `rollouts`, `rollout_targets`, `rollout_log` and `rollout_presets`, with each kind's *Default* preset.
- **The web UI:**
  - `admin/servers/RolloutsTab.vue`, and `admin/servers/rollouts/` (`NewRolloutView`, `RolloutView`, `RolloutOptionsForm`, `RolloutStrip`, `RolloutProgress`, `rolloutFormat.ts`);
  - the selection on the servers list, the dashboard's *OS updates* card, and the server's status strip;
  - `sensors/agent/ServerRemotePanel.vue`, panel 4 of the *Settings* tab (§5.5).

**Where it differs from the plan:**
- ***Stop after* and *On a failure* work together:** below *Stop after*, a failure doesn't hold the others up. Reaching it, the rollout pauses and waits for a person (935) when *On a failure* is *Pause*, and stops (435) when it is *Go on*.
- **The system sensor *Rollouts*** (§8.4.2):
  - 935 also while a rollout paused because PNMT's offer changed;
  - 435 lasts until someone retries the failed servers (*Retry failed*) or marks it handled (*Stop* on a stopped rollout);
  - rollouts with *Reporting* off don't count, and the sensor is created with the first rollout.
- **The pinned version:** a change of PNMT's offer pauses the rollout, and *Resume* takes the new version.
- **Reboots:**
  - *at the server's next allowed time*: the server counts as done for the waves while its reboot waits, so it doesn't hold the wave;
  - *as soon as the server allows*: the wave waits for the boot.
- **The window's time zone** is the server's own, as its system section reports it (`timedatectl` on Linux, Windows' zone id). Without one, the offset of the agent's own times (the next or pending reboot) is used, else PNMT's `TZ`.
- **Never together** (§8.4.2) holds for a person's requests too: an agent update is refused with 409 `os_update_running` while apt runs, and an OS update with `agent_updating` while the agent updates.
- **The worker:**
  - `Rollouts:Worker`, which defaults to `BackgroundTasks:Enabled` (deploy/README.md doesn't list it, as it doesn't list the background tasks);
  - a round every 10 seconds, and at once after a person's change;
  - after PNMTD starts, it waits 90 seconds for the agents to reconnect, and PNMTD's own downtime isn't counted against a server.
- **Limits in `RolloutRules`:** at most 2,000 servers in a rollout; a gap of 3 minutes in the heartbeats breaks *Stable*; an assigned diagnostics set's result is waited for 10 minutes, and a server without one passes.
- **Rights and audit** (§11): every endpoint needs Servers: Run, and agent-update rollouts and their presets also Servers: Manage (403 `missing_right`). `GET /api/v1/rollouts/running`, for the strip and the dashboard card, needs Monitoring: View. *Retry failed* is audited as `RolloutResumed`.
- **People with Servers: Run alone** see only the *Rollouts* tab of *Admin → Servers*, at `/admin/servers/rollouts`.
- **Presets:** a kind's *Default* can be changed but not deleted (409 `default_preset`), and two presets of a kind can't share a name.
- **A new rollout is a page, not a dialog** (`/admin/servers/rollouts/new`): the preview is read again as the choices change. A selection on the servers list opens it with those servers.
- ***Update to x.y.z*** starts a rollout of one with *Default* (§8.3) and links to it, on the *Agent* tab and, through `AgentUpdateHint`, on both overviews.
- **The texts that said PNMT never starts an update or never reboots** are fixed: *Versions*, *Download*, `AgentUpdateHint`, and the *Install updates* dialog's note for a new kernel.

**Tests:** `PNMTD.Tests/Rollouts/RolloutTests.cs` and `RolloutRulesTests.cs`, and the audit matrix in `EndpointAuditTests`; in the web UI, `rolloutFormat.test.ts`.

**Open:**
- **The *Diagnostics* check has no test.**
- **Two people creating rollouts of the same server at the same moment can both succeed.** The worker still never updates a server for two rollouts at once.

### 16.7 The documents

- **Done** (§15):
  - `docs/features.md`, the README (the codes' line, the features list) and `deploy/README.md`, with the note that Linux servers become rebootable at 04:00, and the rollouts;
  - the notes in `docs/linux-os-updates-plan.md` (§4.4, §10.1, §13, D4), `docs/agent-update-plan.md` (§7, §8), `docs/windows-sensor-plan.md` §8.2, `docs/linux-sensor-plan.md` §9.2, `docs/mikrotik-plan.md` §5.2 and §5.3, and `docs/cookie-access-plan.md` (its non-goals and §4.2);
  - the web UI's *Documentation* page: the three ranges, the codes in pairs and the state diagram came with step 1, the new codes with step 4.
- **Open:** the release notes.
