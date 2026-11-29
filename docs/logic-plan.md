# Plan: Logic — what PNMT does by itself when an event comes in: board messages, Pushover to the responsible, and more

| | |
|---|---|
| Status | **Built (§20 *As built*). Released in 1.33.0;** [release-notes-1.33.md](release-notes-1.33.md). Revision 3; every decision of §17 taken, D11 and D12 as proposed.<ul><li>**Revision 3:** **the review's answers** (§17). **Logic may react to events another logic wrote** when the writing action has ***pass through*** on, with loop protection: a cycle is refused when saving, and at run time a logic never runs twice in one chain, and chains stop at `Logic:MaxChainDepth` (§7.4, U16). The rest as proposed.</li><li>**Revision 2:** **a message into the lounge** as an action (§4.7, U15). The voices leave it alone by default, or may take it up.</li><li>Revision 1: the first draft.</li></ul> |
| Date | 2026-11-29 |
| Source | The request of 2026-11-29: *Logic* gets a page of its own; there can be many logics; a background task of its own runs them, on events that the other background tasks have already processed. The first use case: an event with a certain code arrives → a message box on a chosen board, and a Pushover to the responsible, with a choice of whether the fallbacks are asked when nobody is available. *Think of more common use cases.* The follow-up: *it should also be able to send a message into the lounge.* |
| Scope | **A logic** is one *when → only if → then*: <ol><li>**When:** which events, from which sensors, with which codes (§4.1).</li><li>**Only if:** optional conditions checked at that moment, such as working hours or another sensor's state (§4.2).</li><li>**Then:** one or more actions. These are a board message, **a message into the lounge**, Pushover or e-mail to people (the day's responsible, with or without the fallbacks), a notification address, an event on a sensor, acknowledging, a checklist run, or a Redmine ticket (§4.3).</li><li>**When it's over** (optional): withdraw the board message, add a line under the lounge message, tell the same people it's resolved (§4.4).</li></ol>**The hand-over:** the notification task passes each event on once it has decided every notification rule for it (§6). **The logic task** runs the logics, keeps a record of every run, and reports its own problems through a new system sensor, *Logic* (§7). **The page *Alerts → Logic***: the list, the editor with a live preview of who would be reached today, a test, and the runs (§8). |
| Goals | <ol><li>**An event can do more than notify:** it can show a message on a board, post in the lounge, start a checklist or open a ticket, without a person or Cookie in between (R1, R4).</li><li>**People are reached the way the team works:** the day's responsible or a responsibility's owner. **The editor chooses whether the fallbacks are asked** when the first one isn't available (R5).</li><li>**Alerts never wait for logic:** notification rules go first, unchanged; logic acts on what they processed, within seconds (R3).</li><li>**Predictable:** the same event gives the same result, no AI. Every run is kept and says why: why this person, why nobody, why it didn't fire (§7.2).</li><li>**Safe by default:** no loops, no floods, and nothing that changes a device (§7.4).</li></ol> |
| Not in scope | <ul><li>**Stopping or replacing what notification rules send.** Logic runs after them, so it can only add (§18).</li><li>**An expression language,** OR, or nested conditions: two logics instead (§18).</li><li>**Triggers that aren't events:** a time of day, a checklist done, a ticket, a mail that made no event (§18).</li><li>**Actions that change devices:** reboots, scripts, router commands. Those always need a person (§18).</li><li>**AI deciding anything:** Cookie only reads logics (§10).</li><li>**Editing logics over MCP** (§18).</li></ul> |
| Depends on | <ul><li>**The notification task** (`NotificationTask.RunOnce`, `GetAllPendingNotificationsForLastMinutes`, `NotificationRuleTriggerLogic`, `RolloutQuiet`).</li><li>**Board messages** (`BoardMessageService.SendAsync` and `WithdrawAsync`; docs/board-messages-plan.md).</li><li>**The lounge** (`lounge_messages`, `LoungeService`, `LoungeVoice.ConversationAsync`, Jev's screening; docs/lounge-plan.md §3.2, §3.3, §9.2, §9.3).</li><li>**Notifications** (`NotificationService`, `PushoverPriorities`, the outbound log).</li><li>**The availability plan** (`ResponsibleOn`, `ChainOn`, `WorkingCalendar`; docs/availability-extensions-plan.md).</li><li>**Responsibilities** (`EscalationOrder`; docs/responsibilities-plan.md).</li><li>**The checklists' assignees** (`ChecklistAssignees.Chain`; docs/checklists-plan.md §6.1).</li><li>**System sensors** (`SystemSensors`), **acknowledging** (`SensorAlarms`; docs/fix-run1-plan.md §4), **the Redmine write path** (docs/redmine-queue-outbound-plan.md).</li><li>**The Advanced evaluator's nudge**, as a pattern (`AdvancedEvaluator.Nudge`).</li></ul> |
| Target | 1.33.0 (migrations, so a minor version; 1.32.0 is out) |

**Words.**

- ***A logic*** is one *when → only if → then*, with a name, on or off. There can be many; they run in the page's order, each on its own.
- ***The trigger*** (*When*) says which events a logic reacts to. ***A condition*** (*Only if*) is checked when the trigger matches. ***An action*** (*Then*) is what PNMT does.
- ***A match*** is one event that the trigger accepts, on a sensor the logic covers.
- ***A run*** is one match and what came of it: the conditions, what each action did and for whom, or why nothing happened. Runs are kept (§7.2).
- ***Open:*** a logic in *while it lasts* mode that matched a sensor and hasn't seen the end yet (§4.4). One sensor has at most one open run per logic.
- ***The hand-over*** is the notification task passing an event to logic once it has done its part (§6).
- ***Pass through*** is a switch on the action *event on a sensor*: on, the event it writes is handed over to logic like any other, so other logics may react to it. ***A chain*** is the logics that led to a run, one event after another (§7.4).
- ***The day's responsible*** is the availability plan's, as in docs/checklists-plan.md: the person set for the day. ***The fallbacks*** are the next steps of the plan's chain (`ChainOn`), in this order: the day's fallback, the global fallback, then the global fallback group's working members. Then comes the logic's own ***stand-in***.
- ***Available*** (for an action that reaches people): the account is active, the person works that day by the availability plan, and they have what the channel needs (a Pushover key for Pushover). The plan's people must also be in working hours when the action says *working hours only* (§5).

---

## 1. The requirements

| # | Requirement | Where |
|---|---|---|
| R1 | Logic has a page of its own | §8 |
| R2 | Several logics can be added | §4, §8.1 |
| R3 | Logic runs in a background task of its own. Events reach it once the other background task has processed them | §6, §7 |
| R4 | An event with a certain **code** (the "number", read as the event's status code; D1) shows a message box on a chosen board and sends a Pushover to the responsible | §3 (U1), §4.1, §4.3 |
| R5 | The editor chooses whether the fallbacks are asked when nobody is available | §5 |
| R6 | *Think of more common use cases.* §3 lists sixteen; the model of §4 covers them with one trigger, a few conditions and a list of actions | §3 |
| R7 | A logic can send a message into the lounge (revision 2) | §4.3, §4.7, U15 |
| R8 | A logic can react to events another logic wrote, when *pass through* is on, with loop protection (revision 3, D7) | §4.3, §7.4, U16 |

---

## 2. Today

- **Events are written by the check tasks, the sensor API, the agents, UDP, MikroTik, mail rules and PNMT's system sensors.** `SensorEventWriter` folds repeats: when the last two events and the new one have the same code, message and source address, it moves the last event's time forward and adds no row. **A repeat is not a new event,** for notifications and for logic.
- **The notification task is the one task that processes every event** (`PNMTD/Tasks/NotificiationTask.cs`, every 10 s):
  - it loads the events of the last 30 minutes that have no `notificationruleevent` row;
  - it evaluates each rule that covers the sensor (links, scopes, exclusions), sends, and records one row per event and rule (`NoAction` when the rule didn't fire).
  - **An event that no rule covers gets no row,** and is loaded again every run for 30 minutes. So the event table has no "processed" mark today. §6 adds one.
- **Notification rules are today's only *when → then*,** and they can only notify:
  - **They filter by kind of change,** not by code: *always*, *only on change*, *only failures*, *failures on change*, *and back to OK* (`NotificationRuleType`).
  - **They reach** an address, a user, a group, or *the responsible of the day* (`NotificationRecipients`). For the responsible, **the fallbacks are always used:** `ResponsibleOn` falls through to the fallback and the global fallback, then the rule's stand-in. There is no "only the responsible".
  - **They can't** post to a board, wait, count, look at another sensor, or do something when it's over.
- **Board messages come from a person** (*Admin → Debug*), **from Cookie or over MCP** (`BoardMessageSource { Person, Cookie, Mcp }`):
  - at most 10 open per board, 10 s to `Boards:MessageMaxMinutes`;
  - a title of up to 100 characters and a text of up to 1000;
  - sending and withdrawing are in the audit log.
- **Cookie can send Pushover and board messages,** but by an AI's judgement: through gates, Seraph's review and its own limits, at the pace of its rounds. Logic is the opposite: fixed rules, the same result every time, within seconds.
- **The lounge** (docs/lounge-plan.md) is **one conversation that every signed-in user reads, with no right needed.** There is no filtering per reader (§3.2 there).
  - **Who writes in it:** the voices (`cookie`, `seraph`); people (`person`, as a *message* the voices answer or a *comment* they take up; writing needs *Lounge: Use*); and the room itself (`system`, a muted line such as *The lounge is closed*).
  - **The voices read the last 30 lines, but never `system` lines** (`LoungeVoice.ConversationAsync`). **People's text passes Jev's screening** before a model reads it; what Jev flags or can't read stays in the room, marked, and never reaches a model (§9.2 there).
  - **Closed** (stopped, or `Cookie__Enabled` off): the room stays readable, and posting answers 409. *Asleep* and *paused* still take posts.
  - **Nothing but the voices, people and the room's own lines posts there today.**
- **Who to reach is solved three times already:**
  - `NotificationRecipients` (rules);
  - `ChecklistAssignees.Chain` (checklists: the day's responsible with the plan's chain, a responsibility with its escalation order, a person, a group, then a stand-in);
  - the board element *On duty today*.

  Logic reuses the checklists' chain (§5.3).
- **Background tasks** follow one pattern: a timer, a `RunGuard`, a `LAST_*_TASK_RUN` key that `SystemService` checks against the interval. The Advanced evaluator adds a *nudge*, so that it runs at once when there is work.

---

## 3. The use cases

Each in the editor's words. U1 is the request; the others are the common ones the model has to cover. *Templates* on the page start from them (§8.1).

| # | Use case | When | Only if | Then | When it's over |
|---|---|---|---|---|---|
| **U1** | **A code on a board and to the responsible** (the request) | *UPS cellar* sends **471** (it starts) | — | Alert box on *Office wall*; Pushover to **the day's responsible**, fallbacks **on** or **off** | Withdraw the box; Pushover *"resolved"* to the same people |
| U2 | **Only if it lasts** (no flapping) | Any of *Uplink A*, *Uplink B* fails | — | after **5 minutes**, if still failing: Pushover to the responsibility *Network* (escalation order) | the same people: *resolved* |
| U3 | **The safety net** | A sensor of importance *High* fails | **no notification rule reached anybody** | Pushover to the day's responsible with fallbacks, and the stand-in *IT group* | — |
| U4 | **Office hours on the wall, nights on the phone** | *Server room temperature* sends 4xx | in working hours | Warning box on *Office wall* | withdraw |
| | (a second logic, same trigger) | | outside working hours | Pushover (emergency) to the global fallback | *resolved* |
| U5 | **Something repeats** | *Backup NAS* fails | **3 times within 24 h** | a Redmine ticket in *IT*, once | — |
| U6 | **A site is down** | a sensor of the hosts at *Branch Bern* (picked as hosts) fails | **at least 3 of these sensors** are failing now | one alert box *"Branch Bern: 3 of 5 down"* on every board; Pushover to the responsibility *Branch Bern* | withdraw; *resolved* |
| U7 | **A combined sensor** | an event on *Uplink A* or *Uplink B* | both are failing | an event **400** on the Simple sensor *Internet* | an event **200** on *Internet* |
| U8 | **A procedure starts** | *UPS cellar* sends **472** (on battery) | — | Maintenance box *"Power outage: follow the checklist"*; **a run of the checklist *Power outage*** for the day's responsible | withdraw |
| U9 | **Harmless and known** | *Backup NAS* sends **975** (*skipped: holiday*) | on a closed day | **acknowledge** it with the note *"Closed day, expected"* | — |
| U10 | **The checklists' own sensors** | a checklist's sensor: *overdue* | — | Information box *"Morning check is overdue"* on *Office wall* | withdraw |
| U11 | **Expiring things** | a certificate's or licence's sensor turns *Warning* | — | a Redmine ticket in *IT* (at most once in 14 days per sensor) | — |
| U12 | **A mail said so** | the mail input *Vendor RMA* writes **210** with *"approved"* in the message | — | Success box *"RMA approved: {message}"* for 10 minutes | — |
| U13 | **A webhook** | any failure of the hosts *Web 1* and *Web 2* | — | POST to the address `https://chat.example/hooks/…` (an HTTP notification address) | the same: *resolved* |
| U14 | **Escalate while nobody reacts** (§4.5, D9) | *Core switch* fails | — | Pushover (high) to the day's responsible; **after 15 min still failing (not acknowledged): the next in the chain**, every 15 min | *resolved* to all who were told |
| U15 | **The team hears it in the lounge** (revision 2) | a sensor of importance *High* fails | in working hours | a **lounge message** (*Warning*): *"Mail server: SMTP failing since 10:42"*; **the voices may take it up** | a line under it: *"OK again after 41 min"* |
| U16 | **A chain** (revision 3) | U7's *Internet* sensor turns **400** (U7's event has *pass through* on) | — | alert box *"No internet"* on every board; Pushover to the responsibility *Network* | withdraw; *resolved* |

The codes 471, 472, 975, 400 and 210 are examples a device or a mail rule might send. PNMT itself uses none of them today.

**What the use cases need,** and so what the model of §4 has:

- **Triggers:**
  - by sensors, hosts, importance;
  - by codes and ranges, or a kind (failure, warning, not OK);
  - by change (when it starts, or every event);
  - by text in the message;
  - by what the notification rules did.
- **Conditions:** time (working hours, closed days, weekdays and times), another sensor's state, *N times within M*, *at least N of these sensors*.
- **Actions:** board message, lounge message, Pushover, e-mail, a notification address, an event on a sensor, acknowledge, checklist run, Redmine ticket.
- **Timing:** once per occurrence or every event, a wait before acting, a cooldown, actions when it's over, escalation.

---

## 4. A logic

A logic has: **a name** (up to 100 characters), **a description**, **on or off**, **a position** in the list, **a mode** (§4.4) and **its definition**: trigger, conditions, actions, end actions and limits. The definition is one JSON document with a version (§12). Its references (sensors, boards, people) are checked when it is saved and again at each run.

### 4.1 When: the trigger

| Part | Choices | Default |
|---|---|---|
| **Sensors** | **specific sensors**, **all sensors of hosts**, **everything** (optionally from an importance up). Specific sensors can be excluded. These are the notification rules' scopes (`NotificationScopeKind`) plus direct sensors, so the editor looks the same | — (required) |
| **Codes** | **a list of codes and ranges** (`471`, `471, 473-479`), **or a kind:** *any*, *OK*, *warning*, *failure*, *not OK* (warning or failure), by `StatusCodeRules` | *not OK* |
| **Change** | ***when it starts*:** the sensor's event before this one didn't match the codes. ***every event*** that matches | *when it starts* |
| **Message** | optional: ***contains*** a text (case-insensitive) or ***matches*** a regular expression, with a 250 ms timeout as the mail rules have | — |
| **Notification rules** | *whatever they did*; ***only if none reached anybody*** (U3); *only if one reached somebody* | *whatever they did* |

- **The gates of the notification task apply first, always:**
  - the sensor and its host are enabled, and the sensor isn't *ignored*;
  - the sensor isn't quiet because of a rollout (`RolloutQuiet`; a logic can switch this off: *also during rollouts*);
  - timespan sensors count only their verdicts (`ONE_WITHIN_TIMESPAN_OK`/`_FAILED` and the *all* pair), as for rules.
- ***The event before this one*** is the one the notification task compares with. The query moves from `NotificationTask` into a helper both tasks use (`PreviousEvent.Of`), so a logic and a rule never disagree about whether something changed.

### 4.2 Only if: conditions

All conditions must hold. For *or*, make two logics (U4). Conditions are checked **when the match happens,** or when the wait is over if the logic waits (§4.5).

| Condition | Choices | Example |
|---|---|---|
| **Time** | *in working hours*; *outside working hours*; *on a working day*; *on a closed day*; *on these weekdays, from–to* (PNMT's time zone, `TZ`). Working hours and holidays are the availability plan's (`WorkingCalendar`) | U4, U9 |
| **Another sensor** | sensor X **is** / **isn't** *OK*, *warning*, *failure*, *not OK*, by its last event | *only if Uplink is OK* |
| **How often** | this trigger matched **N times within M minutes or hours**, for this sensor or for any of the logic's sensors. Runs are counted, so repeats folded by the event writer don't count (§2) | U5 |
| **How many at once** | **at least N** of the trigger's sensors are now *not OK* / *failure* (their last events) | U6, U7 |

### 4.3 Then: actions

One to `Logic:MaxActions` (10) actions, in order. **Each action stands alone:** one that fails or reaches nobody doesn't stop the next. *Needs* is the right the person who saves the logic must have for that action (§9.1).

| Action | What it does | Settings | Needs | Uses |
|---|---|---|---|---|
| **Board message** | a message box on boards | the boards, or *all boards that show messages*; the kind (*Alert*, *Warning*, *Maintenance*, *Information*, *Success*); title and text (§4.6); how long (10 s to `Boards:MessageMaxMinutes`); ***withdraw when it's over*** (§4.4) | *Boards: Message* | `BoardMessageService.SendAsync`, with the new source `Logic` |
| **Lounge message** | a notice in the lounge, which everyone signed in reads (§4.7) | the kind (the board messages' five); title and text (§4.6); **the voices:** *leave it* (default) or *may take it up* | *Lounge: Use* | a new `LoungeService.NoticeAsync`, `From = "logic"` |
| **Pushover** | a push to people | **who** (§5); the priority: *by the sensor's importance* (as rules do), *low*, *normal*, *high*, *emergency* (repeats until acknowledged in the app, with the Pushover priorities' retry and expiry); title and text | *Logic: Edit* | `NotificationService`, `PushoverPriorities` |
| **E-mail** | an e-mail to people | **who** (§5); subject and text | *Logic: Edit* | `NotificationService` |
| **Address** | a notification address as rules have one: `pushover://…`, an e-mail address, an `http(s)://` webhook | the address; subject and text | *Logic: Edit* | `NotificationProviders` |
| **Event on a sensor** | writes a code and a message to a **Simple** sensor, so that the normal pipeline takes it from there (U7) | the sensor; code; message; ***pass through to logic*** (off by default): whether other logics may react to the event (§7.4, U16) | *Monitoring: Edit* | `SensorEventWriter` with the source `logic:<id>` |
| **Acknowledge** | acknowledges the triggering sensor, if it can be acknowledged | the note | *Monitoring: Acknowledge* | the acknowledge path (`SensorAlarms.AcknowledgeAsync` and the simple sensors' code) |
| **Checklist run** | starts a run of a checklist for whoever §5 resolves | the checklist; who; due in N minutes | *Checklists: Edit* | `ChecklistRunService.StartAsync` |
| **Redmine ticket** | a new ticket, through Redmine's one write queue | project, tracker, subject and text; *once while it lasts* | *Redmine: Manage* | the Redmine worker's write lane (docs/redmine-queue-outbound-plan.md) |

- **Every action records its outcome on the run:** the board message's id and boards; the lounge notice's id; who got the Pushover and why ("the fallback: Anna is off today"); the ticket's number; or the error.
- **Board messages:** a board that is off, has messages off, or already has 10 open makes the action *failed* for that board (409 today). The other boards still get it.
- **Simulation:** with `Development:DoNotSendNotifications`, Pushover, e-mail and addresses are simulated as the notification task does. Board and lounge messages are still sent, since they only reach PNMT's own boards and room.

### 4.4 Once, or while it lasts

| Mode | Behaviour | For |
|---|---|---|
| ***While it lasts*** (default) | **Per sensor:** the first match **opens** the logic for that sensor and runs *Then*. Matches while it is open run nothing; the run counts them (*3 more*). **The sensor's next event that no longer matches closes it** and runs *When it's over*: back to OK, another code, or an acknowledgement (201) | U1, U2, U4, U6, U7, U8, U10, U14, U15 |
| ***Each time*** | Every match runs *Then*. A **cooldown** (at most once every N minutes, per sensor) keeps it quiet | U3, U5, U9, U11, U12 |

- **When it's over** (*while it lasts* only), zero or more of:
  - **withdraw** the board messages that this run sent and that are still open;
  - **a line under the lounge message** this run posted (*"OK again after 41 min"*; §4.7);
  - **Pushover / e-mail *resolved*** to **the same people** this run reached. The run's deliveries are used, not resolved again: whoever was woken at night hears that it's over, even if the day has changed;
  - an address, *resolved*;
  - **an event on a sensor** (U7: 200 on *Internet*).
- **An open run also ends:**
  - after `Logic:MaxOpenHours` (24), with its end actions;
  - when the logic is switched off or deleted, or the sensor is deleted, **without** end actions (the board messages run out by themselves);
  - with ***End now*** on the run (§8.4), with or without the end actions.
- **Editing a logic** keeps its open runs. Their end actions are the ones the run started with (the run keeps a copy), so an edit never withdraws a message it didn't send.

### 4.5 Timing: wait, cooldown, escalation

- ***Only if it lasts N minutes*** (*while it lasts*, 1 to 240 minutes; U2): the run opens as *waiting*, due at the match plus N.
  - If it closes before then, it ends as *ended before the wait*, and nothing was sent.
  - When the wait is over, the conditions are checked, then *Then* runs.
- ***Cooldown*** (*each time*, 0 to 10,080 minutes): a match within the cooldown after the last run for the same sensor is recorded as *cooldown*, and does nothing.
- ***Escalate while it lasts*** (U14; a phase of its own, D9): for one Pushover or e-mail action. **If the run is still open after N minutes, the next step of its chain is told** (§5), then the next, every N minutes, until the chain ends. Acknowledging the sensor writes 201, which closes the run (§4.4), so acknowledging is how a person says "I have it".

### 4.6 Texts

- **Every text has a default,** so a new logic works without writing any. Box title: `{host}: {sensor}`. Text: `{state} — code {code}. {message}`.
- **Placeholders:**

| Placeholder | Is |
|---|---|
| `{host}`, `{sensor}` | the names |
| `{code}`, `{state}` | 471, *Failure* / *Warning* / *OK* |
| `{previousCode}`, `{previousState}` | the event before (§4.1) |
| `{message}` | the event's message |
| `{time}`, `{date}` | the event's time in PNMT's time zone, in the board's format for board messages |
| `{since}` | when the run opened, for end actions (*"down since 03:12, 41 min"*) |
| `{logic}` | the logic's name |
| `{link}` | the sensor's page (`PublicBaseUrl`); in Pushover and e-mail only |
| `{count}` | for *how often* and *how many at once* |

- **An unknown placeholder is an error when saving.** After filling in, texts are cut to the action's limit (a box title is one line of 100 characters) with "…".
- **On boards and in the lounge, `{message}` is plain text,** never Markdown: the event's text can't add links or images to a wall or the room.
- **Sensors whose messages name people** (servers' and routers' logins, advanced sensors marked so): on boards and in the lounge `{message}` is left out, as the *Sensor message* element does (docs/board-messages-plan.md §9.3). Pushover and e-mail to people get it, as notification rules send it.

### 4.7 The lounge

- **A notice, not a person's message:**
  - `From = "logic"`, `Kind = "notice"`, with the logic's name, a kind (the board messages' five, with their colours and icons), a title and the text;
  - **the room shows it as a card:** *Logic · UPS on battery · 10:42*, the title, the text, and *Open sensor* for whoever has *Monitoring: View*.
- **When it's over:** one line under the card (`OnId` = the notice, as a comment stands under its message), in *Success*'s colour: *"OK again after 41 min"*. No second card.
- **The voices,** chosen per action:
  - ***Leave it*** (default): **the voices never get it,** like the room's own lines. It costs nothing, and needs no AI: only an open lounge.
  - ***May take it up*:** it is given to a voice once, as a person's comment is (`TakenById`), at the voice's next turn: *"The mail server again. Third Monday in a row, Seraph."* The lounge's guards apply:
    - **Jev screens the text when it is posted,** since an event's message comes from a device or a mail. What Jev flags or can't read stays in the room as a notice and never reaches a model: it fails closed, as for people;
    - the privacy filter masks it, as it masks everything the voices read;
    - **it counts against the lounge's budget and rhythm.** A notice doesn't wake the lounge or start a scene. Asleep, the notice waits for the next awake period. It is only taken up while it is younger than `Logic:LoungeTakeUpMinutes` (60); after that it stays a notice;
    - the voices read it as *"PNMT (logic «UPS on battery»), a notice: …"*, marked untrusted like every line. **Their tools still read with the lounge's group only:** a notice doesn't widen what they may look up.
- **A closed lounge** (stopped, or `Cookie__Enabled` off): the action is ***skipped: the lounge is closed***. The run says so, and the *Logic* sensor stays quiet, because closing the lounge is an admin's choice. *Asleep* and *paused* take notices, as they take people's posts.
- **Everyone signed in reads it** (§2), so:
  - `{message}` is left out for sensors whose messages name people, and texts are plain (§4.6). `{link}` is allowed here: it points to PNMT's own sensor page;
  - **the editor shows the gap,** as *Admin → Cookie → Lounge* does: *"Everyone signed in reads the lounge. 5 of 23 users don't have Monitoring: View: they will read what this logic writes about these sensors."* A warning, not a block.
- **Limits:**
  - **at most `Logic:MaxLoungePerHour` (6) notices an hour,** all logics together, so the room stays a conversation and doesn't turn into a log. Above that, the action is *failed: the lounge's hour is full*, and the *Logic* sensor warns;
  - the title is one line of up to 100 characters; the text is up to 1000, the lounge's limit for a person's message (`LoungeService.MaxMessageChars`).
- **Removing:** an admin removes a notice as any message, and the audit log has `LoungeMessageDeleted`. The run notes that it was removed, and its end line is then not posted.
- **No badge and no push:** the lounge has neither. Pushover is the action for reaching someone.

---

## 5. Who: people, the responsible and the fallbacks

### 5.1 Whom an action reaches

| Who | First | The fallbacks (when *fallbacks* is on) |
|---|---|---|
| **The day's responsible** | the person the plan sets for the day | `ChainOn(day)`'s later steps: the day's fallback, the global fallback, the global fallback group's working members; then the stand-in |
| **A responsibility** | its responsible | its escalation order (`EscalationOrder`): deputy, global responsible, global deputy; then the stand-in |
| **A person** | that person | the stand-in |
| **A group** | its available members, all of them | the stand-in |
| **The same people** (end actions only) | whoever this run reached | — |

### 5.2 The options

- ***Fallbacks*** (**on** by default):
  - **Off:** only the first step. If they aren't available, **nobody is reached.** The run says why (*"Anna Muster is off today"*, *"has no Pushover key"*, *"outside working hours"*, *"a closed day"*), and the *Logic* sensor warns (§7.5).
  - **On:** the chain's first available step, then the stand-in. **A step with several people** (the global fallback group) reaches all of them who are available.
- ***Hours:*** *any time* (default), or *working hours only*. Outside working hours, *working hours only* treats the plan's people as not available. Same meaning as the rules' *Hours* (`NotificationHours`).
- ***Stand-in*** (optional; a person or a group): reached when the chain gives nobody, **whether or not they work that day**, as for notification rules. Only with *fallbacks* on.
- ***If nobody is available*** (*warn* by default, or *fail*, or *nothing*): what the *Logic* sensor does (§7.5).
- **Available** is defined in *Words*. A person without a Pushover key isn't available *for Pushover*, so with *fallbacks* on the next step gets it. The run says so.
- **The chain is resolved when the action runs,** and again at each escalation step. A change in the plan during the night counts.

### 5.3 One chain for checklists and logic

`ChecklistAssignees.Chain` already does all of §5.1 except *the same people*. It is cut out into a shared `PeopleChain` with a small *who* record (kind, id, stand-in user, stand-in group, hours). Checklists and logic both call it. Checklists don't change; their tests show that. `NotificationRecipients` stays as it is: rules keep their behaviour.

---

## 6. The hand-over: from the notification task to logic

**"Processed" means: the notification task has decided every rule for the event and recorded it.** Only then is the event handed over.

- **A new table, `logic_handoffs`** (§12): one row per event, at most. It holds:
  - the event, the sensor, the code and the event's time;
  - what the rules did: **how many fired** and **how many people or addresses they reached**, so the trigger can say *only if none reached anybody* (U3);
  - when it was handed over, and when logic handled it.
- **Written by `NotificationTask.RunOnce`:**
  - **an event with rules:** in the same `SaveChanges` as the event's last `notificationruleevent` row. Both are saved, or neither: a run that fails halfway hands over nothing for that event, and the next run does both again;
  - **an event no rule covers** has no row and is loaded again for 30 minutes (§2). It is handed over in the run that first sees it, once; `GetAllPendingNotificationsForLastMinutes` also returns these events, without the ones already handed over;
  - the early `return` when no notification is pending moves below the hand-over.
- **Only what logic can use:**
  - the notification task asks the logic catalog (in memory, refreshed when a logic is saved) whether **an enabled logic's trigger covers the sensor**, by its scope only;
  - **with no logic on, nothing is written:** the feature costs nothing until it's used.
  - **Never handed over:** events of the *Logic* system sensor, and events a logic wrote **without *pass through*** (source `logic:…`, no row in `logic_event_origins`; §7.4).
  - **An event a logic wrote with *pass through*** is handed over like any other: first the rules, then logic. So each step of a chain takes up to one notification tick (10 s) more.
- **The nudge:** after saving a hand-over, the notification task calls `LogicTask.Nudge()`. The logic task runs within a second instead of at its next tick (`Logic:Nudge`, on).
- **How fast:** an event reaches the notification task within 10 s, logic within about 1 s after that, and a board shows a message at its next poll (5 s). **A board message appears at most about 16 s after the event,** usually sooner. A Pushover takes the same plus Pushover's own delivery.
- **Why after notifications:**
  1. a slow logic (a mail server's timeout, Redmine) can never delay an alert;
  2. logic knows what the rules did;
  3. one order everywhere: logic never sees an event the notification task hasn't judged.
- **The price:** when the notification task is slow or stalled, so is logic. *System health* shows both tasks' last runs, and the logic page's header says *"Waiting: the notification task last ran 4 min ago"* when it is late.
- **Too old:** a hand-over that logic hasn't handled within `Logic:MaxEventAgeMinutes` (30) is dropped as *too old*, after a long stop of PNMT for example. It is counted, and the *Logic* sensor warns. An alert box about something an hour ago would mislead the room.
- **Cleaned** every hour: handled hand-overs after 24 hours. Their events are deleted sooner or later anyway (2000 per sensor).

---

## 7. The logic task

### 7.1 A run

`PNMTD/Tasks/LogicTask.cs`, `IHostedService`. It runs every `Logic:IntervalSeconds` (5), and on a nudge, behind a `RunGuard`. It writes `LAST_LOGIC_TASK_RUN` each run, and `SystemService` lists it as *Logic* (5 s) once a logic exists.

1. **Due runs:** waits that are over and escalation steps that are due (§4.5). For each: check that it's still open, check the conditions, then act, or end it.
2. **Expired runs:** runs open longer than `Logic:MaxOpenHours` end, with their end actions.
3. **Hand-overs:** those not handled, oldest first, `Logic:BatchSize` (200) at a time. For each:
   1. load the event, sensor and host, **the event before** (`PreviousEvent.Of`), and the event's chain if a logic wrote it (`logic_event_origins`);
   2. for each enabled logic, in the page's order:
      1. the gates, and the chain's guards: *loop*, *too deep* (§7.4);
      2. **an open run for this sensor:** count the match, or close the run (§4.4);
      3. the trigger;
      4. the cooldown, and the rate guard (§7.4);
      5. the conditions;
      6. a new run: *waiting* (§4.5), or the actions now;
   3. mark the hand-over handled, and save.
4. **The *Logic* sensor's state** (§7.5).

- **One logic failing** (an exception, a reference gone) records a *failed* run and goes on to the next logic.
- **Actions run one after another,** each bounded by its service's timeout (Pushover's HTTP client, Redmine's lane), as in the notification task.

### 7.2 Runs: what is kept

A run keeps:

- the logic (and its name at the time) and the sensor and host;
- a copy of the event: code, message (cut at 500 characters), time;
- **the state:**

  | State | Meaning |
  |---|---|
  | *waiting* | waiting for the wait to be over |
  | *open* | while it lasts |
  | *done* | all actions ran |
  | *ended* | closed, with end actions |
  | *ended before the wait* | |
  | *nobody* | an action reached nobody |
  | *failed* | |
  | *not met* | a condition didn't hold |
  | *cooldown* | |
  | *throttled* | the rate guard |
  | *too old* | |
  | *loop* | the logic is already in the event's chain (§7.4) |
  | *too deep* | the chain is at `Logic:MaxChainDepth` (§7.4) |

- **each action's outcome** and each end action's;
- how many matches came while it was open, and the event that closed it;
- **its chain:** the logics that led to it, itself last (§7.4); one entry for a run on an ordinary event;
- whether it was a test (§8.3).

**Not every event makes a run:** an event the trigger doesn't match leaves no trace. A match whose condition fails records *not met* (with which condition), because *"why didn't it fire?"* is the question the runs must answer. Runs are kept `Logic:KeepRunsDays` (90), and deleted every night.

### 7.3 At most once, and after a restart

- **A run is saved before its first action,** and each action's outcome is saved as soon as it has one.
- After a restart, a run with actions missing (it was cut off) does **only the missing ones**. **The one action in flight at the stop may run twice;** the others never.
- A run is unique per logic and event, so a hand-over handled twice can't make two runs.

### 7.4 Loops and floods

**Chains and loops** (D7). Events a logic writes (*event on a sensor*) carry the source `logic:<id>`. Notification rules, boards and the dashboard always see them: that is the point of U7. **Logics see them only when the action has *pass through* on.**

- ***Pass through* off** (default): the event is never handed over (§6), so no logic reacts to it.
- ***Pass through* on:** the event is handed over like any other, and other logics may react to it (U16). **Three guards keep that from looping:**
  1. **A cycle is refused when saving.**
     - PNMT draws the logics as a graph. There is an arrow from logic A to logic B when:
       - A writes code *c* to sensor *S* with *pass through*;
       - B's trigger covers *S*;
       - *c* is one of B's codes.
     - A logic whose save would close a circle is refused, with the circle named: *"Would loop: Internet combined → Internet down → Internet combined"*. This includes a logic that writes to a sensor its own trigger covers. Switching a logic on runs the same check.
     - The graph leaves out the message filter, the change and the conditions, which only show at run time. So it refuses some logics that might never loop. That errs on the safe side; the editor says which arrow closes the circle, and a narrower scope or another code opens it.
  2. **At run time, a logic never runs twice in one chain.**
     - Every run has a chain: the logics that led to it, itself last (§7.2).
     - An event written with *pass through* gets a row in `logic_event_origins` (§12), in the same transaction as the event, with the writing run's chain.
     - A logic whose id is already in the event's chain records ***loop***, runs nothing, and the *Logic* sensor warns, naming the chain. This catches what the save can't, such as a logic edited while a chain was under way.
  3. **Chains stop at `Logic:MaxChainDepth` (3) logics.** A match on an event whose chain is that long records ***too deep***, runs nothing, and the *Logic* sensor warns.
- **A repeat isn't passed on:** when `SensorEventWriter` folds the written event into the row before it (§2), there is no new event, so no new hand-over and no origin row. That's the same as for every other event.
- **The *Logic* sensor's own events are never handed over,** with or without *pass through*.

**Floods.**

- **The rate guard:** a logic that made more than `Logic:MaxRunsPerHour` (30) runs with actions in the last hour is **throttled**. Its matches are recorded as *throttled*, its actions don't run, and the *Logic* sensor warns once, naming it. It resumes when the hour's count drops. A flapping sensor can't send 500 Pushovers or fill every board.
- **The boards' own limit** (10 open per board) and Pushover's monthly limit per app stay in force. A logic that hits them records *failed*.
- **The lounge's own limit:** at most `Logic:MaxLoungePerHour` (6) notices an hour, all logics together (§4.7).
- **Limits on size:** `Logic:MaxLogics` (200), `Logic:MaxActions` (10) per logic, and a regular expression's 250 ms timeout.

### 7.5 The *Logic* system sensor

- **A new system sensor, `logic`,** on the host *PNMT*, made with the first logic. Notification rules reach people as for any sensor.
- **221**: every logic's last run went well. **939** (a warning; *nobody*'s default): a run reached nobody, an action failed, a logic was throttled, a chain looped or went too deep, or hand-overs were too old. The message names the logics and what went wrong. **439** (a failure): the same, for a logic whose *if nobody is available* is *fail* (§5.2).
- **Back to 221** when the next run of each logic that had a problem went well, or when the logic is switched off.
- **The codes are free today** (221, 439, 939; 939 is 439's warning twin). They go into `PNMTStatusCodes` and the *Documentation* page.

---

## 8. The page *Logic*

**The menu:** *Alerts → **Logic***, after *Notification manager*. Icon `pi pi-bolt`, path `/logic`, right *Logic: View* (D2).

### 8.1 The list

- **One row per logic:**
  - the switch;
  - the name;
  - **a sentence that says what it does,** built from the definition: *"When **UPS cellar** sends **471**: an alert on **Office wall**, and Pushover to **the day's responsible** (with fallbacks). When it's over: withdraw, *resolved*."*;
  - *open now* (how many sensors);
  - the last run (time and outcome);
  - runs in 24 h;
  - a warning badge for a missing reference or a throttled logic.
- **Drag to reorder.** **Filters:** on/off, a sensor or host, an action kind, *has problems*.
- **New:** empty, or ***from a template***: U1, U2, U3, U4, U6, U7, U8, U14, U15 with blanks to fill. ***Duplicate***. ***Delete*** after a confirmation that says how many runs go with it, and how many are open.
- **The header:** the logic task's state (*running*; or *waiting for the notification task*, §6) and the *Logic* sensor's.

### 8.2 The editor

`/logic/new`, `/logic/:id`. Four cards, then the limits:

1. ***When***: sensors (the rules' scope picker), codes (a field with chips, and *or a kind*), change, message, notification rules.
2. ***Only if***: *Add condition*, one row each.
3. ***Then***: *Add action*. A card per action, in order, with drag.
   - A board message has **a live preview of the box** in the first board's theme, as on the Debug page.
   - A lounge message has **a preview of the card**, and the gap: who reads the lounge without *Monitoring: View* (§4.7).
   - An event on a sensor with *pass through* lists **the logics that would react to it** (*"Then: Internet down"*), from the graph of §7.4.
4. ***When it's over*** (*while it lasts*): withdraw, the lounge line, *resolved*, an event.
5. ***Limits***: mode, wait, cooldown, escalation, *also during rollouts*.

- **The sentence of §8.1** sits on top and follows every change.
- **The *who* picker shows today:** *"Now: **Anna Muster** (the day's responsible), Pushover ✓"*. With fallbacks: *"If not: Ben Keller (fallback), then IT group (global fallback, 3 working), then the stand-in"*. Without: *"If not: nobody"*. It is resolved by the server (`/logic/who`), as the action would be.
- **Saving checks:**
  - the references exist;
  - texts and placeholders are valid;
  - the saver has each action's right (§9.1); a missing one names the action;
  - **no cycle** through *pass through* (§7.4); a cycle names its logics.

### 8.3 Test

***Test*** in the editor, on the saved or the unsaved definition:

- **Pick an event:** the trigger's sensors' events of the last 7 days, newest first. **Or a sample:** a sensor, a code, a message.
- **The dry run** sends nothing and shows:
  - whether the gates and the trigger match, and if not, which part didn't (*"the event before also had 471: not a start"*);
  - the conditions, each with its result;
  - each action as it would happen **now**: the rendered box per board, who gets the Pushover and why, the rendered texts.
- ***Send for real…*** (confirmation, *Logic: Edit*) runs the actions with **"[Test] "** before every title. A board message lasts at most 60 s, *while it lasts* doesn't open, and an event it writes never passes through, so a test starts no chain. The run is marked *test*. Use it to see the box on the wall and the push on the phone.

### 8.4 Runs

- **A tab *Runs*** on the page (all logics) and on each logic: time, logic, sensor, code, state, and a line per action (*"Board: Office wall ✓"*, *"Pushover: Ben Keller (fallback: Anna is off) ✓"*).
- **Filters:** logic, sensor, state, time. **CSV.**
- **An open run** has ***End now…***, with or without its end actions (*Logic: Edit*, audited).
- **A board message a run sent** links to *Admin → Debug*'s open messages, where it can be withdrawn by hand as any other. **A lounge notice** links to its place in the lounge.
- **A run in a chain** shows it: *"After Internet combined (run of 10:42:03)"*, with links both ways, and *loop* and *too deep* name the chain.

### 8.5 Elsewhere

- **A sensor's and a host's page:** *Used by logics* (from `logic_references`), and open runs as a chip: *"Logic UPS on battery: open since 03:12"*.
- **A board's page** (*Look → Messages*): the logics that send to it.
- **Deleting a sensor, host, board, user, group, responsibility or checklist** that a logic uses: the confirmation says *"Used by 2 logics"*. Afterwards the action is skipped, with the reason on the run, and the logic gets its badge.
- ***Admin → Debug*:** board messages from logic show *Logic: UPS on battery* as their sender.
- **The lounge** (`/lounge`): logic notices as cards, with their end line under them (§4.7). *Admin → Cookie → Lounge* counts them on its status, and shows which ones the voices took up.
- **The *Documentation* page:** the *Logic* sensor's codes.

---

## 9. Rights and audit

### 9.1 Rights

- **A new area, *Logic*,** granted to nobody; admins have it all:
  - **View:** the page, the logics, their runs, the dry run, the *who* preview;
  - **Edit:** View, plus creating, changing, reordering, switching and deleting logics, *Send for real*, and *End now*.
- **Saving a logic also needs each action's right** (§4.3): *Boards: Message* for a board message, *Lounge: Use* for a lounge message (as for writing there by hand), *Monitoring: Edit* for an event on a sensor, and so on. **Logic can't be used to get a right one doesn't have.**
- **The rights are checked when saving, not at each run** (D5). A logic keeps working when its last editor leaves or loses a right. The page shows who saved it last, and an admin can take it over by saving it.
- **Pushover, e-mail and addresses need *Logic: Edit* only,** as notification rules need *Monitoring: Edit* only: reaching the team is what the feature is for.

### 9.2 Audit

- **Logics are audited** (`[Audited]`): created, changed (the definition as a diff), switched, reordered, deleted. *Send for real* and *End now* too.
- **What actions do is on record where it already is:**
  - board messages: `BoardMessageSent` and `BoardMessageWithdrawn`, with *Logic: name* as the sender;
  - lounge notices: the room itself, like every lounge message (`lounge_messages` is `[NotAudited]`); removing one is `LoungeMessageDeleted`;
  - Pushover, e-mail and webhooks: the outbound log;
  - acknowledgements: the sensor's event, *"Acknowledged by Logic «name»: note"*;
  - tickets: Redmine's queue.
- **Runs aren't audited** (`[NotAudited("logic runs: the log itself")]`).

---

## 10. Cookie and MCP

- **Read-only tools** for both:
  - `list_logics`;
  - `get_logic`, with today's *who*;
  - `logic_runs`, by logic, sensor or time.
- **What they're for:**
  - Cookie can answer *"why did Ben get a Pushover at 03:12?"*;
  - a case's brief can say *"Logic «UPS on battery» already put a box on Office wall and told Ben"*, so Cookie doesn't send the same again.
- **The lounge's voices** get logic notices only as §4.7 says: when the action lets them take it up, after Jev's screening, and never with more than the lounge reads with.
- **The rights:** *Logic: View* over MCP; Cookie's group as for its other reading.
- **Cookie never creates, changes, switches, tests or ends a logic.** Editing over MCP is §18.

---

## 11. Settings

| Setting | Default | Is |
|---|---|---|
| `Logic__IntervalSeconds` | 5 | the task's tick (2 to 60) |
| `Logic__Nudge` | true | the notification task wakes it (§6) |
| `Logic__BatchSize` | 200 | hand-overs per run |
| `Logic__MaxEventAgeMinutes` | 30 | older hand-overs are *too old* |
| `Logic__MaxRunsPerHour` | 30 | the rate guard, per logic |
| `Logic__MaxOpenHours` | 24 | an open run ends after this |
| `Logic__KeepRunsDays` | 90 | runs older than this are deleted at night |
| `Logic__MaxLogics` | 200 | |
| `Logic__MaxActions` | 10 | per logic, end actions included |
| `Logic__MaxChainDepth` | 3 | the most logics in one chain through *pass through* (1 to 5; §7.4) |
| `Logic__MaxLoungePerHour` | 6 | lounge notices an hour, all logics together (§4.7) |
| `Logic__LoungeTakeUpMinutes` | 60 | how long the voices may still take up a notice (§4.7) |

---

## 12. Data

One migration.

| Table | Columns | Notes |
|---|---|---|
| **`logics`** | `Id` uuid; `Name` (100); `Description` (1000); `Enabled`; `Position` int; `Mode` smallint; **`Definition` jsonb**; `CreatedAt`, `CreatedById`; `UpdatedAt`, `UpdatedById`, `UpdatedByName`; `LastRunAt`, `LastOutcome` | `[Audited]`; the last two `[AuditIgnore]` |
| **`logic_references`** | `LogicId`, `Kind` smallint (*sensor, host, board, user, group, responsibility, checklist*), `TargetId` uuid | rewritten on every save; PK (`LogicId`, `Kind`, `TargetId`); index (`Kind`, `TargetId`) for *Used by* (§8.5) |
| **`logic_handoffs`** | `Id` bigint identity; `EventId` uuid **unique**; `SensorId`; `EventCode`; `EventCreated`; `HandedAt`; `RulesFired` smallint; `Reached` smallint; `HandledAt` null; `Outcome` smallint (*handled*, *too old*) | partial index on `Id` where `HandledAt is null`; no FK to `events` (events are deleted at 2000 per sensor) |
| **`logic_runs`** | `Id` uuid; `LogicId` (FK, cascade); `LogicName`; `SensorId`, `HostId`; `EventId` (no FK); `EventCode`, `EventMessage` (500), `EventCreated`; `State` smallint; `Test` bool; `StartedAt`, `DueAt` null, `EndedAt` null, `EndedByEventId` null; `Matches` int; `EscalationStep` smallint; **`Chain` uuid[]** (the logics that led here, itself last; §7.4); **`Steps` jsonb**, **`EndSteps` jsonb** (outcomes, and the end actions as they were); `Definition` hash | unique (`LogicId`, `EventId`); **partial unique (`LogicId`, `SensorId`) where `State` in (*waiting*, *open*)**: one open run per sensor; index (`StartedAt`), (`SensorId`, `StartedAt`), (`DueAt`) where not null |
| **`logic_event_origins`** | `EventId` uuid PK; `RunId` uuid; `Chain` uuid[]; `CreatedAt` | one row per event a logic wrote **with *pass through***, in the event's transaction (§7.4); no FK to `events`; cleaned with the hand-overs |
| `board_messages` | + `LogicRunId` uuid null | `BoardMessageSource.Logic` added at the end of the enum |
| `lounge_messages` | + `Title` (100) null, `NoticeKind` smallint null, `LogicRunId` uuid null, `SensorId` uuid null, `ForVoices` bool | `From = "logic"`, `Kind = "notice"`; the end line has `OnId` = the notice. `ForVoices` marks *may take it up*; `TakenById` as for comments (§4.7) |

- **Elsewhere:**
  - `KeyValueKeyEnums.LAST_LOGIC_TASK_RUN`;
  - `SystemSensors.Logic = "logic"`;
  - `PNMTStatusCodes` 221, 439, 939;
  - `Area.Logic`.
- **The definition,** U1 as an example. Ids are shortened here; texts left out use the defaults (§4.6):

```json
{
  "v": 1,
  "trigger": {
    "scope": { "sensorIds": ["7c1e…"], "hostIds": [], "everything": false, "importanceAtLeast": null, "excludeSensorIds": [] },
    "codes": { "list": "471", "kind": null },
    "change": "starts",
    "message": null,
    "notified": "any"
  },
  "conditions": [],
  "wait": null,
  "cooldownMinutes": 0,
  "duringRollouts": false,
  "actions": [
    { "kind": "boardMessage", "boardIds": ["a41b…"], "boardKind": "alert", "seconds": 3600, "withdrawWhenOver": true },
    { "kind": "pushover",
      "who": { "kind": "dayResponsible", "id": null, "fallbacks": true, "hours": "always", "standInUserId": null, "standInGroupId": null, "ifNobody": "warn" },
      "priority": "high" }
  ],
  "endActions": [
    { "kind": "pushover", "who": { "kind": "same" }, "title": "Resolved: {sensor}", "text": "{sensor} is {state} again (since {since})." }
  ]
}
```

- **The definition is typed in C#** (records with a version, read and written in one place: `LogicDefinitions.Read`/`Write`, as `BoardLayouts` does). **One validator** serves the API, the test and the task.

---

## 13. API

Under `/api/v1/logic`. Rights: View (V) or Edit (E), plus the actions' own rights on saving.

| Method | Path | Right | Does |
|---|---|---|---|
| GET | `/logic` | V | the list, with the sentence, open count, last run |
| POST | `/logic` | E | create (400 for the definition, 403 naming an action's missing right) |
| GET | `/logic/{id}` | V | one, with its definition and references' names |
| PUT | `/logic/{id}` | E | change |
| DELETE | `/logic/{id}` | E | delete, with its runs |
| PUT | `/logic/{id}/enabled` | E | on/off |
| PUT | `/logic/order` | E | the order |
| POST | `/logic/{id}/duplicate` | E | a copy, off |
| POST | `/logic/test` | V / E | the dry run of a definition with `eventId` or `sample`; `send: true` needs E (§8.3) |
| GET | `/logic/who` | V | today's chain for a *who* (§8.2) |
| GET | `/logic/templates` | V | the templates (§8.1) |
| GET | `/logic/runs` | V | runs, filtered; `?format=csv` |
| POST | `/logic/runs/{id}/end` | E | *End now*, `{ "endActions": true }` |

- **A sensor's, host's and board's details** get `usedByLogics` (ids and names) and open runs.
- **The lounge's room** (`/api/v1/lounge`): `LoungeMessageItem` gets `title`, `noticeKind`, `logic` (id and name) and `sensorId` for `from: "logic"`. There is no endpoint to post a notice: only the logic task does.
- **`POST /logic` and `PUT /logic/{id}`** answer 409 `logic_cycle` for a cycle through *pass through*, with the logics in order (§7.4).
- **Contract tests** in `PNMTD.Contract.Tests`, as for the other areas.

---

## 14. Order of work

| Phase | What | Done when |
|---|---|---|
| **L1** | **The hand-over:** `logic_handoffs`; the notification task writes them (with and without rules) and nudges; `PreviousEvent.Of` taken out of the notification task; the catalog's *covers*; `LogicTask` skeleton with `LAST_LOGIC_TASK_RUN` and *System health* | the notification tests are unchanged and green; each event is handed over once; nothing is written without a logic |
| **L2** | **Logics that act:** the table, definition and validator; trigger and gates; *time* and *another sensor* conditions; actions *board message*, *lounge message* (*leave it*), *Pushover*, *e-mail*, *address*; `PeopleChain` taken out of the checklists, with *fallbacks on/off*; runs; the *Logic* sensor; rights; audit | U1 and U3 run end to end on the test PG |
| **L3** | **The page:** list, editor with the sentence and the *who* preview, test (dry and real), runs, menu, templates | U1 can be set up and tested by clicking |
| **L4** | **While it lasts:** open and close, end actions (withdraw, the lounge line, *resolved* to the same people), the wait, cooldown, rate guard, *how often*, *how many at once*, *too old*, expiry | U2, U4, U5, U6 |
| **L5** | **More actions:** event on a sensor **with *pass through*** and its three guards (the cycle check on saving, *loop*, *too deep*; `logic_event_origins`), acknowledge, checklist run, Redmine ticket; **the lounge's voices taking notices up** (Jev, `ForVoices`, `TakenById`); `logic_references` and *Used by* on sensor, host and board pages; deletion warnings | U7 to U12, U15, U16 |
| **L6** | **Escalation** (D9); Cookie's and MCP's read tools; the dev seed gets U1 as a logic that is off; docs and release notes | U14 |

L1 can ship alone: it changes nothing anyone can see.

---

## 15. Tests

- **Pure, no database:**
  - **The trigger:**
    - codes, ranges and kinds;
    - *starts* against *every event*, with the event before, also for timespan sensors' intermediate codes;
    - message *contains* and *matches*, including the regular expression's timeout;
    - *none reached anybody*.
  - **Conditions:**
    - working hours and closed days from a `WorkingCalendar`;
    - weekdays and times across the DST change;
    - *how often* and *how many at once* at their edges.
  - **Who** (`PeopleChain`), each case on its own:

    | Case | Expected |
    |---|---|
    | the responsible is available | they are reached |
    | the responsible is off, fallbacks **on** | the fallback |
    | the responsible is off, fallbacks **off** | nobody, and the run says why |
    | no Pushover key, fallbacks on | the next step |
    | a group step | all of its available members |
    | the chain gives nobody | the stand-in, only with fallbacks on, whatever their day |
    | *working hours only*, at night | not the plan's people |
    | a responsibility | its escalation order |

    **The checklists' existing chain tests stay green unchanged.**
  - **Texts:** placeholders; plain text on boards and in the lounge; cutting at the limits; left out for sensors that name people; an unknown placeholder refused.
  - **The validator:** missing references; each action's right.
  - **The cycle check** (§7.4):
    - A → B → A refused, naming both;
    - a logic writing to a sensor its own trigger covers, refused;
    - A → B with B's codes not including A's code, allowed;
    - a chain of three that doesn't close, allowed;
    - switching on a logic that closes a cycle, refused.
- **On the test PostgreSQL** (`dotnet run` on the test database, not the dev one):
  - **The hand-over:**
    - an event with rules is handed over with its last rule row, an event without rules once, an event in a failed run not at all;
    - no logic on, no rows;
    - the *Logic* sensor's events, and events a logic wrote without *pass through*, are never handed over;
  - **Pass through:**
    - U7 → U16: the *Internet* event with *pass through* reaches the second logic, whose run has the chain of both;
    - a loop built behind the check's back (two logics edited directly in the database): the second time round records *loop*, runs nothing, and the *Logic* sensor turns 939;
    - a chain longer than `MaxChainDepth`: *too deep*;
    - a written event folded into a repeat: no hand-over, no origin;
  - **The lounge:**
    - a notice appears in the room with `From = "logic"`, its title and kind; the end line stands under it;
    - *leave it*: the voices' conversation (`ConversationAsync`) leaves it out;
    - *may take it up*: given to a voice once; Jev's flag keeps it from the model; older than `LoungeTakeUpMinutes`, not given;
    - a closed lounge: *skipped*, no warning;
    - the seventh notice in an hour: *failed*, 939;
    - a removed notice gets no end line;
  - **End to end:**
    - an event → `NotificationTask.RunOnce` → `LogicTask.RunOnce`: a board message open for the board, with source *Logic*;
    - a simulated Pushover in the outbound log to the expected person;
    - the run's steps;
  - **While it lasts:**
    - a second 471 counts and sends nothing;
    - 200 closes the run, withdraws the box and sends *resolved* to the same person, even after the plan changed;
    - an acknowledgement closes it;
    - expiry;
  - **Timing:**
    - the wait cancelled by a recovery, and acted on when it lasts;
    - the cooldown;
    - throttling after `MaxRunsPerHour`, and the *Logic* sensor's 939;
    - *too old*;
  - **Restarts and changes:**
    - a restart halfway: only the missing actions run;
    - a deleted board: skipped with the reason, the other actions done;
  - **The API:** a missing *Boards: Message* or *Lounge: Use* refuses the save; a cycle answers 409.
- **The clock and the shared database:**
  - fake clocks start on whole seconds, from one read (PostgreSQL's microseconds against .NET's ticks);
  - the shared test database has other classes' events and runs, so each test filters by its own sensors and logics, and cleans up.
- **The web UI:** the editor's sentence and the *who* preview, with the project's test setup, in the Podman container.

---

## 16. Risks

| Risk | Answer |
|---|---|
| **Floods**: a flapping sensor, a broad scope | *while it lasts* by default, the cooldown, the rate guard, the boards' 10 open, *Logic* sensor 939 (§7.4) |
| **Loops** | *pass through* is off by default; with it on, a cycle is refused when saving, a logic never runs twice in one chain, and chains stop at `MaxChainDepth`. *Logic*-sensor events are never handed over (§7.4) |
| **The lounge turns into a log** | *leave it* by default; at most 6 notices an hour; *while it lasts* makes one notice per problem (§4.7) |
| **Untrusted text reaching the lounge's models** | only with *may take it up*, through Jev's screening, failing closed (§4.7) |
| **Everyone reads the lounge** | the editor shows the gap; `{message}` left out for sensors that name people (§4.7) |
| **Logic waits for the notification task** | the nudge; *System health*; the page's header says so (§6) |
| **"Why didn't it fire?"** | runs record *not met*, *cooldown*, *throttled*; the dry run explains the trigger part by part (§7.2, §8.3) |
| **Complexity creep** | AND only, no expressions; two logics instead (§18). Chains only through a sensor's event, never a logic calling a logic |
| **People's data on a wall** | `{message}` left out on boards and in the lounge for sensors that name people; plain text only (§4.6) |
| **Repeats don't count** | the event writer folds identical repeats; *how often* counts runs, and the editor says so (§2, §4.2) |
| **Editing while open** | open runs keep their end actions; an edit never withdraws what it didn't send (§4.4) |
| **The hand-over table** | only sensors a logic covers, cleaned after 24 h (§6) |

---

## 17. Decisions (the review, 2026-11-29)

D1 to D10 are taken: D7 changed the plan, the rest as proposed. D11 and D12 came with the lounge (revision 2) and were taken as proposed when the build started.

| # | Question | Decision |
|---|---|---|
| D1 | **"A certain number"**: the event's status code, or a number in its message? | **The code,** as a list or ranges. A number in the message is covered by *message contains / matches* (§4.1) |
| D2 | Where in the menu? | ***Alerts → Logic***, `/logic`, next to the notification rules (§8) |
| D3 | *Fallbacks off*: does the stand-in still count? | **No:** off means the first one only. On means the chain, then the stand-in (§5.2) |
| D4 | What is *available*? | **An active account that works that day by the plan and has the channel's details.** Working hours only when the action says so (§5.2) |
| D5 | Are the actions' rights checked at each run? | **At saving only,** and the page shows who saved it (§9.1) |
| D6 | The default mode? | ***While it lasts***, so that one problem is one box and one push (§4.4) |
| D7 | May logic react to events another logic wrote? | **Yes, when the writing action has *pass through* on** (off by default), **with loop protection** (the review's answer): a cycle is refused when saving, a logic never runs twice in one chain, and chains stop at `Logic:MaxChainDepth` (3) (§7.4, U16) |
| D8 | After a crash, repeat an action or miss it? | **Neither for recorded actions;** only the one in flight may repeat (§7.3) |
| D9 | Escalation (U14) in 1.33? | **Yes, as the last phase (L6).** It can move to 1.34 without touching the rest |
| D10 | The word: *a logic*, *logics*? | **Keep the request's word:** the page *Logic*, each one *a logic* |
| D11 | Do the lounge's voices take up a logic's notice? | **Only when the action says *may take it up*;** *leave it* is the default, costs nothing and needs no AI (§4.7) |
| D12 | A lounge message while the lounge is closed? | ***Skipped*, without a warning:** closing the lounge is an admin's choice. Asleep and paused take notices (§4.7) |

---

## 18. Later, not in this plan

- **Holding back or replacing notification rules** (*"while the site is down, don't send each host"*). That needs logic before the rules, which is a different order than R3 asks for.
- **OR, nested conditions, expressions** (`{value} > 30`), and values out of advanced sensors' reports.
- **Triggers that aren't events:**
  - a time (*every Monday 08:00*; checklists do routines);
  - a checklist completed with problems, a Redmine ticket, a Cookie case, a mail with no event.
- **A logic calling a logic directly,** without an event on a sensor between them. Chains go through *pass through* only (§7.4).
- **A notice that wakes the lounge** or starts a scene of its own; logic notices in the lounge's *Relevant now* (docs/lounge-notes-plan.md §6, not built).
- **Pushover's emergency receipts:** acknowledged in the app, closing the run.
- **A location as a scope** (U6 uses hosts today).
- **Handing an event to Cookie** as an action: *look into this*.
- **Actions on devices:** reboot, a script, a router command. Never without a person.
- **Editing logics over MCP; Cookie proposing logics** from what it sees repeat.
- **Sounds on boards** (docs/board-messages-plan.md §17).

---

## 19. Documents to update

- **README.md:** one line, *Logic*.
- **docs/features.md:** a section *Logic*.
- **docs/release-notes-1.33.md**, with *Updating from 1.32*:
  - the migration;
  - the new area *Logic*, granted to nobody;
  - nothing changes until someone makes a logic.
- **The *Documentation* page:** the *Logic* sensor's codes (221, 439, 939) and the placeholders.
- **docs/lounge-plan.md:** a note that logic posts notices (`From = "logic"`), pointing here. The lounge's *Not in scope* stays true for the voices themselves.
- **This plan:** §20 *As built*, when it is.

---

## 20. As built

**Built on 2026-11-29** by five parts in parallel (the engine, the actions, the lounge, the API, the web UI) on a seed of the shared
contracts, then made one feature. **Released in 1.33.0.** Where the code differs from the sections above, this section is right; the rest
is as planned.

### Code and contracts

- **The namespace is `PNMTD.Logics`** (folder `PNMTD/Logics`, tests `PNMTD.Tests/Logics`): `PNMTD.Lib.Logic` exists already.
- **The *Logic* sensor's OK is `SYSTEM_OK`, 220,** as for every system sensor, not 221 (§7.5). 439 is `LOGIC_FAILED`, 939
  `LOGIC_WARNING`.
- **One more placeholder, `{duration}`** ("41 min"), for the lounge's end line *"OK again after {duration}"*. `{since}` stays
  "03:12, 41 min" (§4.6).
- **The definition is one flat JSON shape** (`LogicDefinition`: an action has every kind's fields, its kind's count), shared by the
  database, the API and the web UI's generated types (§12).
- **The API (§13), beyond the table:**
  - `POST /logic/who` (a body, not a query);
  - `POST /logic/test/events`, the events a test offers;
  - `GET /logic/runs/export.csv`;
  - `GET /logic/used-by?kind=&id=`, instead of a field on the sensors', hosts' and boards' details;
  - `GET /logic/lounge-audience`, who reads the lounge;
  - `GET /logic/options`, what the editor picks from (people, groups, responsibilities, boards, checklists, hosts), with *Logic: View*
    only;
  - `GET /logic/status`, the header's tasks and the *Logic* sensor, without *System: Manage*.
- **Error codes:** 400 `validation_failed` with JSON paths (`definition.actions[1].who.id`), 403 `action_right` (with `index`, `end`,
  `area`, `level`), 409 `duplicate_name`, `too_many_logics`, `edit_conflict` (with `by`, `at`), `logic_cycle` (with `logics` in order),
  `not_open`.
- ***System health* lists the logic task always**, as *Logic*, not only once a logic exists (§7.1): it runs either way, and with no
  logic it does nothing.

### The hand-over (§6)

- **As planned**, in `NotificationTask.RunOnce` (`LogicHandover`). A failure in the logic part (the catalog, saving a hand-over) is
  logged and never stops an alert.
- **`PreviousEvent.Of` is the newest other event created no later than this one,** not the sensor's newest other event, so the task
  (which asks later) and the test (on events up to 7 days old) agree with the rules. It changes the notification task only when several
  events of one sensor are pending in one run.
- **`Reached`** counts the deliveries that came back OK, simulated ones included.

### The task, runs and the sensor (§7)

- **Conditions with a wait** are checked only when the wait is over, not at the match too.
- **An open run** counts or closes by the trigger in its own copy of the definition, even when an edit narrowed the scope since.
- ***Too old*:** the hand-over is marked `TooOld`; a logic whose trigger would have matched records a *too old* run, and that is what
  makes the sensor warn. A too-old event still counts towards, or closes, an open run.
- ***End now* on a waiting run** ends it as *ended before the wait*: nothing was sent.
- **Escalation:** only the first Pushover or e-mail action with *escalate every* escalates (the editor sets one, under *Limits*).
- **`ImportanceAtLeast`** narrows *everything* only. Exclusions stop hosts and *everything*, not sensors named directly, as for rules.
- **The sensor** judges each enabled logic's last run that did something. *Waiting*, *ended before the wait*, *not met* and *cooldown*
  neither raise nor clear a problem. Nobody among *the same people* in an end action is never a problem.
- **A test sent for real** checks each action's right for the sender (§9.1). An unsaved definition's test is sent and audited, but
  makes no run (`RunId` null).
- **Whose messages name people** (`LogicEvent.MessageNamesPeople`): Windows, Linux and MikroTik sensors (their condition messages
  carry login alarms) and advanced sensors marked so.

### Who (§5)

- **`PeopleChain`** (`PNMTD/Availability/PeopleChain.cs`) is the one chain; `ChecklistAssignees` wraps it unchanged.
- **D4 for every kind of who:** a person or a group's member must work that day too. On a closed day a *group* reaches only the
  stand-in (checklists still give such runs to all members).
- ***Working hours only*** applies to every step but the stand-in. ***Fallbacks off*** is the who's own first role only: a
  responsibility without a responsible reaches nobody, its deputy doesn't move up.
- **Deactivated people** stay in their step with the reason; a group's deactivated members are left out.

### Actions (§4.3)

- **Board messages** go one per board, so a board that refuses doesn't stop the others; the sender is *Logic: name* on every board,
  whatever the board's *People* setting. The default is an *Alert* for an hour (or `Boards:MessageMaxMinutes`).
- **Acknowledging** writes its event with the source `acknowledge:logic`, not `logic:…`: it is handed over, so it closes the logic's
  open run. Its note is the action's text only.
- **A test** also puts "[Test] " before an event's message.
- **The lounge line** goes under every notice the run posted.
- **`{link}`** is `PublicBaseUrl` (the request's host in a dry run) plus `/pnmt-admin/sensors/{id}`.
- **E-mails** end with "— Logic «name»: to you as the …". A logic's checklist run sends no *run opens* e-mail.
- **New, compatible service calls:** `BoardMessageService.SendAsync(…, logicRunId)`, `ChecklistRunService.OpenForAsync`,
  `RedmineWorker.CreateTicketAsync` (through the one write queue), `PlanSnapshot.MembersOf`.

### The lounge (§4.7)

- **A test's notice is never for the voices,** and Jev isn't asked.
- **The voices read a notice only once it was given to one;** one never taken up within `LoungeTakeUpMinutes` stays out of their last
  30 lines too. Notices are given only in awake hours, never in a reply to a person, and never by *Talk now* outside them.
- **Jev** reads a notice with the question for outside text, not the chat's.
- **People may comment on a notice,** not on its end line. The board's lounge element shows a notice as *Logic · name*.
- **The room scrolls to a notice** a run links to (`/lounge#message-<id>`).

### Saving (§8.2, §9)

- **Stricter than §4:** a board message needs its kind and duration, a lounge message its kind; a stand-in needs *fallbacks* on (D3);
  *the same people* needs a Pushover or e-mail in *Then*, a lounge line a lounge message; users must be active, checklists not
  archived; at most 20 conditions. Redmine's project and tracker are checked to be numbers, not against Redmine.
- **Duplicate** checks the copier's action rights too.
- **Switching** changes `UpdatedAt`, so an editor open before gets `edit_conflict`; reordering doesn't.
- **Problems** also name a deactivated user and an archived checklist.
- **Without *Logic: Edit*,** a notification address shows masked (a Pushover key, a webhook's path), as a rule's recipient does.
- **Ten templates:** U4 is two (*u4*, *u4-night*).

### The web UI (§8)

- **The scope picker** is the logic's own (`ScopePicker.vue`), in the rules' words: the rules' picker saves itself to a rule.
- **Withdraw** shows on the board action's card and again under *When it's over*; both are the same switch.
- ***Used by logics*** is on the sensor, host and board pages and in their delete confirmations; not yet on users, groups,
  responsibilities and checklists.

### Cookie and MCP (§10)

- **The tools are `logics_list`, `logic_get` and `logic_runs`,** in the catalog's noun-verb names. MCP tokens get at most *Logic:
  View*. Addresses are always masked, texts come as untrusted.

### Not built

- **Browser (Playwright) tests** for the page.
- ***Used by logics*** on users, groups, responsibilities and checklists (above).

### Documents (§19)

- **Updated:** the README's features, `docs/features.md` (*Logic*), `deploy/README.md` (*Logic*), the note in
  `docs/lounge-plan.md` §20.
- **The release notes:** [release-notes-1.33.md](release-notes-1.33.md).
