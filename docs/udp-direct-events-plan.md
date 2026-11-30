# Plan: UDP nodes that report their own event codes

| | |
|---|---|
| Status | **Built: phase E1** (§13), with the decisions of §12 (2026-11-29). Released in 1.35.0. E2 (§4) is not built |
| Date | 2026-11-29 |
| Scope | What PNMTD does with a UDP node's `EVENT` packets (docs/udp-protocol.md §3.4): a per-node setting under which the packet's `CODE` and `MESSAGE` become the node's event, as an HTTP `/event/<token>/<code>/<message>` does for other sensors. Its effects on the other uplinks, the 460 check, the API, MCP, the UI, the protocol documentation and the tools |
| Goals | <ol><li>**A device can set its node's state itself.** An `EVENT` with code 503 and the message "Pump: overcurrent" makes the node fail with that message, and an `EVENT` 200 makes it OK again.</li><li>**The state holds until the device changes it.** Heartbeats in between keep the node alive but don't overwrite a reported 503 with 230.</li><li>**Nothing changes for existing nodes.** The setting is off by default, and the wire format stays as it is.</li><li>**One report is one event.** Logic, notification rules and the dashboard see one new event per change, not one per heartbeat.</li></ol> |
| Not in scope | Interpreting `DATA` payloads (value checks, U7 of docs/udp-iot-plan.md §8). Acknowledging UDP nodes (`SensorTypeRules.CanAcknowledge`, §11). Any change to the frozen sensor API (`/event`, `/read`) |

---

## 1. Today

### 1.1 What an EVENT packet does

- **On the wire it is defined and validated.** The payload is `CHANNEL`(1) `CODE`(2, big-endian) `MESSAGE`(UTF-8, the rest), with at least 3 bytes. `Payloads.ReadEvent` (`PNMTD.Lib/Udp/Payloads.cs`) decodes it, and the packet inspector shows the three fields.
- **The server ignores the content.** In `UdpPacketProcessor.AcceptAsync` (`PNMTD/Udp/UdpPacketProcessor.cs`), `case PacketType.Event` only stores the last EVENT packet. The event written is the default, **230 "Alive"**.
- **The plan postponed it.** docs/udp-iot-plan.md §4.2 and decision 4: *"A child sensor per `CHANNEL`, created on demand as ENCAPSULADED creates its siblings, gets `CODE` and `MESSAGE`. Until U7, EVENT packets count as alive (230)."*
- **The tools can already send one.**
  - `examples/udp/pnmt_udp.py event --code 503 --channel 0 --text "…"` builds the payload.
  - `pnmtd udp send --type event` works too, but only with the payload typed as `--hex`.

### 1.2 A node's state is its newest event

Every accepted uplink writes an event, and everything that judges a sensor reads the newest one:

- **The state.** `MonitoringQueries.LatestAsync` takes the newest event, and `MonitoringSnapshot.StateOf` turns its code into Ok, Warning or Failing (`StatusCodeRules`: 0–399 success, 900–999 warning, everything else failure).
- **The 460 check.** `HeartbeatCheckTask` writes 460 "Heartbeat missing" when the newest event is older than Interval + GracePeriod.
- **Notifications and logic.** They process every **new event row**. A repeat that `SensorEventWriter` folds into the row before it (same code, message and source address as the last two) is no new event (docs/logic-plan.md §2).
- **Uptime.** It runs from one event to the next, with no gap rule, so a state that lasts a long time counts in full.

**So the obvious implementation doesn't work.** If an EVENT simply wrote its code and left the rest as it is, the next heartbeat would write 230 and turn a reported 503 back to OK within one interval. §3 solves this.

---

## 2. The setting

A new setting per node: **`EventMode`**, labelled *EVENT packets* in the UI.

| Value | Label | What it does |
|---|---|---|
| `Alive` | *Show the node alive* | **Today's behaviour, and the default.** An EVENT counts as alive (230), and its code and message are kept only with the last EVENT packet |
| `Direct` | *Are the node's events* | An EVENT on channel 0 writes its `CODE` and `MESSAGE` as the node's event. **That stays the node's state until the next EVENT** (§3) |

- **Off by default, also for new nodes.** The request is for something a node *may* do, and an existing device that sends EVENTs today keeps its behaviour. The migration sets `Alive` on every node.
- **Edited where the node's other settings are:** the sensor form, the node page's *Edit settings…* dialog, `PUT /api/v1/sensors/{id}` with `udp`, and MCP `sensor_update` (§7).
- **Channels other than 0** are not the node's events (§3.6). Phase E2 (§4) could give them sensors of their own later.
- **A second setting, `BootAndDataEvents`** (*BOOT and DATA are events too*, off by default, shown only with `Direct`), keeps BOOT and DATA as events once a state is reported, but only while that state is a success (§3.2, decision 2).

---

## 3. Direct mode

### 3.1 The reported state

- **An EVENT on channel 0 sets the node's *reported state*.**
  - It is written through `SensorEventWriter` as the node's event: the code as it came, the message by §3.5, and the source `udp:<endpoint>`. The advisory lock, the dedupe and the 2000-event cap therefore apply as for every event.
  - The code, message and time are stored on the node (`ReportedCode`, `ReportedMessage`, `ReportedAt`, §6), in the same transaction. So is the id of the event row, as `LastEventId`: the newest event the node's packets wrote.
- **Only the device changes it,** with its next EVENT. Its other packets, and PNMT, never change the reported state. They can only add a 460 when the node goes silent (§3.3). Two ways out remain for a person: clearing it, and switching back to `Alive` (§3.6).

### 3.2 What each uplink writes

| Uplink | `Alive` (today) | `Direct`, nothing reported yet | `Direct`, a state reported |
|---|---|---|---|
| EVENT, channel 0 | 230 "Alive" | **its CODE and MESSAGE**, which become the reported state | **its CODE and MESSAGE**, the new reported state |
| EVENT, channel 1–255 | 230 | 230 | no event (E2: the channel's sensor, §4) |
| HEARTBEAT | 230, with its status bytes as the message | 230, as today | **no event** |
| DATA | 232 with the payload | 232, as today | **no event.** The payload is kept as the last DATA packet. With *BOOT and DATA are events too*: 232, while the reported state is a success |
| BOOT | 231 "Restarted: …" | 231, as today | **no event.** The restart, its reason and the firmware version are recorded on the node as today. With *BOOT and DATA are events too*: 231, while the reported state is a success |
| CMD_RESULT, OTA reports, JOIN | 230 | 230 | no event |
| An open OTA download | at most one 230 a minute | the same | no event |
| **Any uplink, when the sensor's newest event isn't the node's own** | – | – | **the reported state is written again** (§3.3) |

- **Before the first report, a `Direct` node behaves exactly like an `Alive` one.** Switching the setting on changes nothing until the device sends an EVENT.
- **Once a state is reported, the other uplinks only prove the node is alive.** They move `udp_nodes.LastSeenAt`, the last packets and the counters as today, and they still open their response slot (ACKs, commands, OTA offers). No event row is written, so a reported 503 isn't overwritten. One change also stays one new row, for logic and notifications.
- **What's kept:** the heartbeat's status bytes, DATA payloads and BOOT info stay visible in *Last packets* and on the node's status strip. They don't appear in the node's events while a state is reported, unless *BOOT and DATA are events too* is on and the state is a success (§12, decision 2).

### 3.3 The 460 check reads the last packet's time

Once no event is written per heartbeat, the newest event's time no longer shows whether the node is alive. Two changes keep the 460 check right:

- **`HeartbeatCheckTask`:** for `UDP_NODE`, the last sign of life is **the later of the newest event and `udp_nodes.LastSeenAt`**.
  - `LastSeenAt` is set by every accepted uplink, in the packet's transaction (`AcceptAsync`), and during OTA downloads it is flushed by the next GET at most a second later (`FlushAsync`).
  - **For an `Alive` node this changes nothing,** because every accepted uplink writes an event at the same moment.
  - Rejected packets never move `LastSeenAt`, as today.
- **Back from a 460, or from anything else written in between:**
  - When the sensor's newest event isn't the last one the node's packets wrote (`LastEventId`), the next accepted uplink writes the reported state again as a new row, from `udp:<endpoint>`. A 231 or 232 that *BOOT and DATA are events too* wrote counts as the node's own, so it isn't followed by a repeat.
  - That covers a 460 from `HeartbeatCheckTask`, an HTTP `/event` on the node (§3.7) and an event from a mail rule.
  - The new row is a real change (460 → 503), so notifications and logic see it, as they should.
- **During an OTA download** a `Direct` node with a reported state skips the 230 a minute (`AliveDuringOta`). `LastSeenAt` keeps it from going 460.

### 3.4 An example

A pump controller, with Interval 10 min and GracePeriod 5 min.

| Time | Uplink | Event written | Node |
|---|---|---|---|
| 08:00 | BOOT, "fw 1.4.2" | 231 Restarted: power on (fw 1.4.2) | OK (nothing reported yet) |
| 08:00 | EVENT 0 / 200 "Pump running" | **200 Pump running** | OK |
| 08:10, 08:20, … | HEARTBEAT | – | OK, last seen moves |
| 09:13 | EVENT 0 / 503 "Pump: overcurrent" | **503 Pump: overcurrent** | Failing since 09:13 |
| 09:20 | HEARTBEAT | – | Failing |
| 09:25 | DATA "2.4A" | – (the last DATA packet) | Failing |
| 09:41 | (silent since 09:25) | 460 Heartbeat missing | Failing |
| 10:02 | HEARTBEAT | **503 Pump: overcurrent**, written again | Failing (the device's reason again) |
| 10:30 | EVENT 0 / 200 "Pump running" | **200 Pump running** | OK, failing from 09:13 to 10:30 |

Logic and notification rules see six new events: 231, 200, 503, 460, 503 and 200. Only one of them comes from a heartbeat: the 503 written again after the 460.

### 3.5 Code and message

- **The code is taken as it is**, 0 to 65,535, as the sensor API takes any number. No code is reserved:
  - 900–999 are warnings, and 400–899 and 1000 and above are failures, by `StatusCodeRules`;
  - a device that sends 460 looks like a missing heartbeat, which is its choice.
- **The message:**
  - It is decoded as UTF-8. Invalid sequences become U+FFFD, as `Payloads.ReadEvent` already does.
  - Control characters (U+0000–U+001F, U+007F) become spaces. PostgreSQL's `text` can't hold U+0000, so a NUL would otherwise fail the packet's transaction.
  - It is then trimmed, and an empty message is stored as null, as `/event/<token>/<code>` without a message is.
  - The datagram limit keeps it at most about 500 bytes, so no cap of its own is needed.
  - The sensor API's `$` prefix (Base64) is **not** applied. UDP carries UTF-8 as it is.
- **Repeats:** a device that sends the same EVENT every interval, as its heartbeat, works. The dedupe keeps two rows and moves the second one's time, as for an HTTP sensor that reports every minute.
- **Retransmissions** (the same bytes within 5 minutes) are processed once, as today (§3.9 of the protocol).

### 3.6 Channels, switching and clearing

- **Channels 1–255 in `Direct` without E2** are not the node's events. They count like a heartbeat (row 2 of §3.2), and the node page warns: *"The last EVENT came on channel 3, which isn't used: only channel 0 is the node's."* The warning comes from the last EVENT packet, so it needs no new state.
- **Switching to `Alive`** clears the reported state. The next uplink writes 230 as today, and switching back to `Direct` doesn't bring an old state back.
- **Clearing the reported state** is the escape hatch for a device that reported a problem and never reports again, for example after a battery change:
  - A *Clear reported state* button on the node page, `POST /api/v1/sensors/{id}/udp/clear-reported` (*Monitoring: Edit*), with a new audit event, `UdpReportedStateCleared`.
  - It writes no event itself, because PNMT doesn't claim the device is fine. The node's next uplink writes 230, or the device's next EVENT its own code.

### 3.7 The HTTP `/event` of a `Direct` node

A UDP node keeps its write token, so `/event/<token>/…` still writes on it (docs/udp-iot-plan.md §4.1). That API is frozen and isn't touched, so an HTTP event **doesn't become the reported state**. It holds until the node's next packet, which writes the reported state again (§3.3). In `Direct` mode the device is the source of the state, and the node page says so.

---

## 4. Phase E2 (not built): sensors per channel

This is what docs/udp-iot-plan.md §4.2 originally meant by EVENT. **Decision 1: only channel 0 for now.** The section stays as the design for later; E1's model (channel 0 = the node) doesn't block it.

- **A second setting, `ChannelSensors`** (a bool, off by default), only with `Direct`.
- **An EVENT on channel *n* (1–255) goes to the node's channel sensor *n*:**
  - a `SIMPLE` sensor on the node's host, with `OlderSiblingId` set to the node, like ENCAPSULADED's children;
  - **created on demand** with the first EVENT of that channel, in the packet's transaction, and named *Channel n*;
  - found again through `udp_node_channels (NodeSensorId, Channel) → SensorId`, not by name, so it can be renamed freely;
  - at most `GlobalConfiguration.MAXIMUM_NUM_OF_YOUNGER_SIBLINGS_SENSORS` (64) per node. Past that, the EVENT counts as alive and the node warns.
- **The children have no 460 of their own.** The node's 460 says the device is gone. Their state is the last code reported on their channel, so they need no "reported state" columns.
- **They inherit the node's Disabled and Ignore** (`MonitoringSnapshot` already does that for every `OlderSiblingId`), are deleted with it (`SensorService`), and are listed on the node's page. The node itself stays a sensor with its own state, not a container.
- **Turning `ChannelSensors` off** keeps the children, with their history, until someone deletes them. EVENTs on channels 1–255 then count as alive again.

---

## 5. Security

`Direct` gives an **accepted** packet a new power: it can set the node's state, failing or OK. Rejected packets still write nothing (docs/udp-iot-plan.md §4.2).

| The node allows | Who can set its state |
|---|---|
| Only keyed suites (2–11), replay protection on | Only the holder of the key. A recorded packet can't be replayed |
| TOKEN32 | Anyone who has seen one packet, as with an HTTP sensor's URL. **Also replays:** TOKEN32 counters aren't enforced, so a recorded "200 Pump running" can be sent again hours later to hide a failure |
| NONE | Anyone who knows the device id |
| A keyed suite with replay protection off | The key holder, and anyone replaying a recorded EVENT |

- **A warning, not a refusal** (decision 3). It follows decision 6 of the UDP plan, where commands over weak suites are sent with a warning. With `Direct` on and NONE or TOKEN32 allowed, or replay protection off, `UdpNodeService.SuiteWarnings` adds: *"EVENT packets set this node's state: over NONE or TOKEN32, or without replay protection, anyone who has seen a packet can set it, or send an old one again. Use a keyed suite with replay protection."* The settings show it next to the choice.
- **Floods** are bounded as today: the per-node rate limit (`Udp:RateLimit:PerNodeBurst`), the dedupe, the 2000-event cap, and in E2 the 64 children.

---

## 6. Data model

One migration, **`UdpEventMode`**, on `udp_nodes`:

| Column | Type | Notes |
|---|---|---|
| `EventMode` | smallint, not null, default 0 | `UdpEventMode { Alive = 0, Direct = 1 }` in `PNMTD/Models/Enums/UdpEnums.cs`, as a string in `/api/v1`. Audited like `AckMode` |
| `ReportedCode` | int null | The last EVENT on channel 0 in `Direct` mode. Null: nothing reported |
| `ReportedMessage` | text null | After §3.5 |
| `ReportedAt` | timestamptz null | |
| `BootAndDataEvents` | boolean, not null, default false | §2, §3.2. Audited like `AckMode` |
| `LastEventId` | uuid null | The newest event the node's packets wrote, or the one it was folded into. No foreign key: events are trimmed, and a missing row just means "write it again" (§3.3) |

- **`ReportedCode`, `ReportedMessage`, `ReportedAt` and `LastEventId` are `[AuditIgnore]`.** They are state, not settings, and packets don't run in an audit scope anyway. Clearing them is audited as its own event (§3.6).
- **No cache change:** `AcceptAsync` reads the mode and the reported state from the row it already locks (`FOR UPDATE`), and the download's keep-alive loads the row once a minute (§13).

**E2** adds `udp_nodes.ChannelSensors` (bool, default false) and the table `udp_node_channels`:

| Column | Type | Notes |
|---|---|---|
| `NodeSensorId`, `Channel` | uuid FK → sensors (cascade), smallint; PK together | |
| `SensorId` | uuid FK → sensors (cascade), unique | The channel's `SIMPLE` sensor |

---

## 7. API and MCP

- **`UdpNodeRequest.EventMode`** (`UdpEventMode?`):
  - null means `Alive` on create, and **unchanged on update**, like `DeviceId`, `Key` and `Token`;
  - this way an API client that doesn't know the field can't switch a node back to `Alive`;
  - **`BootAndDataEvents`** (`bool?`) works the same way;
  - validated with `Enum.IsDefined` in `UdpNodeService.ValidateAsync`.
- **`UdpNodeDetail`** gets `EventMode`, `BootAndDataEvents` and `Reported` (`UdpReportedState(int Code, string? Message, DateTime At)?`), plus the warnings of §3.6 and §5 in `Warnings`.
- **`UdpNodeListItem`** gets `EventMode`, for a chip on *Admin → UDP nodes*.
- **`POST /api/v1/sensors/{id}/udp/clear-reported`** is *Monitoring: Edit* and answers 204, audited `UdpReportedStateCleared`. The endpoint audit test covers it like `reset-counter`.
- **MCP** (`PNMTD/Tools/Write/MonitoringWriteTools.cs`, `UdpField`):
  - `Choice("eventMode", "Alive when left out on create: EVENT packets only show the node alive. Direct: their code and message on channel 0 are the node's events, and stay its state until the next EVENT", …)`;
  - `Bool("bootAndDataEvents", …)`;
  - the read tools return `udp` from `SensorDetail` already, so they show the setting and the reported state without a change.
- **The sensor API is not touched,** so the contract replay (`PNMTD.Contract.Tests`) is unaffected.

---

## 8. Web UI

- **`UdpNodeFields.vue`**, shared by the sensor form and `UdpSettingsDialog.vue`: a select *EVENT packets* with the two values of §2 and a hint below it.
  - *Show the node alive:* "Their code and message are kept with the last EVENT packet."
  - *Are the node's events:* "An EVENT on channel 0 sets the node's code and message until the next one. Heartbeats keep it alive without changing it."
  - The warning of §5 shows below it. `udpDraft.ts` maps the field.
- **`UdpNodePanel.vue`:** a chip *Events: direct*. When a state is reported, a line *Reported by the device: 503 Pump: overcurrent, since 09:13*, with *Clear reported state…* (a confirmation, *Monitoring: Edit*).
- **`LastPacketsTab.vue`:** unchanged. The node's warnings say when EVENTs only count as alive, or come on another channel (§3.6, §13).
- **The Protocol subpage:**
  - `ProtocolReference.vue` (and through it `protocolMarkdown.ts`): the EVENT row of §3.4 follows the new text of docs/udp-protocol.md (§9).
  - `PacketBuilder.vue`: for EVENT, three fields (channel, code, message) instead of a raw payload.
- **Admin → UDP nodes** (`NodesTab.vue`): the chip of the panel.
- **The Documentation page** (`SystemService`): the `UDP_NODE` line adds *"with EVENT packets set to Direct, the codes and messages the device reports"*. The 230 line adds *"(in Direct mode, only until the device reports a state)"*.
- **`schema.d.ts`** is regenerated, and the unit tests of `udpDraft` and `protocolMarkdown` are extended.

---

## 9. Protocol documentation, device guide and tools

- **docs/udp-protocol.md:**
  - *How PNMTD records what a node sends*: one bullet for `Direct`.
  - The §3.4 EVENT row: *"The node's event, with its code and message, when the node's EVENT packets are set to Direct (channel 0; docs/udp-direct-events-plan.md). Otherwise it counts as alive (230)."*
  - The §3.15 checklist, for devices in `Direct` mode:
    - send an EVENT when the state changes, and heartbeats in between;
    - after a BOOT, send the current state again;
    - use a keyed suite with replay protection.
- **docs/udp-iot-plan.md:** the EVENT rows of §4.2 and §4.7, the U7 row of §8 and decision 4 point here.
- **docs/features.md:** a bullet under *IoT nodes over UDP*.
- **`pnmtd udp send`:**
  - `--type event --code <n> [--channel <n>] [--text <message>]` builds the payload;
  - `--hex` stays the raw way;
  - the usage text says so.
- **`pnmtd udp node`:** `--event <code>[:<message>]` sends one EVENT on channel 0 after the BOOT, so the simulated device can show `Direct` end to end.
- **`examples/udp/pnmt_udp.py`** already sends EVENTs (`event --code --channel --text`). Its docstring gets one line about `Direct`.

---

## 10. Phases

| Phase | Contents | Done when | Estimate |
|---|---|---|---|
| **E1** | `UdpEventMode`, the migration, `AcceptAsync` and `FlushAsync` by §3.2–§3.3, the message rules (§3.5), `HeartbeatCheckTask` with `LastSeenAt`, switching and clearing (§3.6), the warnings, the API, MCP, the UI of §8, the docs and tools of §9, the tests of §11 | A simulated node in `Direct` reports 503, stays failing through heartbeats, DATA and an OTA download, goes 460 when stopped, comes back as 503 with its next heartbeat, and turns OK with an EVENT 200. An `Alive` node behaves exactly as before. The contract replay and the UDP flood test are green | 2–3 d |
| **E2** (not built, decision 1) | `ChannelSensors`, `udp_node_channels`, the children on demand (§4), their list on the node's page, the MCP field, the docs | A node's EVENTs on channels 1 and 2 create two sensors, each with its own state, renamed without losing their history | 1.5–2 d |

---

## 11. Testing

In `PNMTD.Tests/Udp/UdpNodeTests.cs` with `UdpTestHarness`, on the test PostgreSQL:

- **`Alive` stays as it is:** an EVENT writes 230 "Alive" and keeps the last EVENT packet. The existing tests pass unchanged.
- **`Direct`, the core:**
  - an EVENT on channel 0 writes its code, message and source, and the node's state follows the code (success, warning, failure);
  - before any report, HEARTBEAT, DATA and BOOT write 230, 232 and 231;
  - after one, they write no row, while `LastSeenAt`, the last packets and the BOOT info still move;
  - commands and ACKs still go out in their slots.
- **One report, one row:** an EVENT followed by ten heartbeats leaves one new event row. The same EVENT three times leaves two rows (the dedupe). A retransmitted EVENT is processed once.
- **The 460 path, with a fake clock** (whole seconds, one read):
  - a `Direct` node whose newest event is older than Interval + GracePeriod, but whose last packet isn't, gets no 460;
  - once silent, it gets one;
  - its next heartbeat writes the reported state again as a new row;
  - an `Alive` node gets its 460 at the same moment as before.
- **Something in between:** an HTTP `/event` on a `Direct` node holds until the next packet, which writes the reported state again.
- **OTA:** a download on a `Direct` node with a reported state writes no 230 a minute and ends without a 460.
- **The message rules:** NUL and other control characters become spaces, the message is trimmed, an empty one is stored as null, invalid UTF-8 becomes U+FFFD, and codes 0, 999 and 65,535 are accepted.
- **Channels:** without E2, an EVENT on channel 3 counts as alive and the warning appears. With E2, two channels give two children, a rename keeps them, and the 65th channel is refused with a warning.
- **Settings:**
  - switching to `Alive` clears the reported state;
  - `clear-reported` clears it, is audited, needs *Monitoring: Edit*, and the next heartbeat writes 230;
  - a `PUT` without `eventMode` keeps it;
  - MCP `sensor_update` with `udp.eventMode` sets it;
  - `Direct` with TOKEN32 allowed gives the warning.
- **Unchanged:** the contract replay, the endpoint audit test (with the new route), and `Performance/UdpFloodTests.cs` (p99 and no rows from the flood). A `Direct` node with a reported state costs one indexed query per packet, the newest event's id.
- **Web UI:** the unit tests of `udpDraft`, `protocolMarkdown` and the packet builder's EVENT fields.

---

## 12. Decisions

Decided on 2026-11-29. The open questions of revision 1 follow the table, with the options as they were put.

| # | Question | Decision | Where |
|---|---|---|---|
| 1 | Sensors per channel (E2)? | **Only channel 0 for now.** Other channels count as alive, and the node warns | §3.6, §4 |
| 2 | Once a state is reported, are BOOT and DATA still events? | **An option per node,** *BOOT and DATA are events too*, off by default. When on, they are written only while the reported state is a success, so they can't hide a failure | §2, §3.2 |
| 3 | EVENTs over NONE and TOKEN32 in `Direct` mode? | **Allowed, with the warning** | §5 |

**The questions as they were put (revision 1):**

| # | Question | Options | Why the recommendation |
|---|---|---|---|
| Q1 | **Sensors per channel (E2): now, later, or not at all?** | (a) **later, when a device with several inputs needs it (recommended)**; (b) together with E1; (c) never, and channels 1–255 stay alive only | The request is about the node's own code. E1's model (channel 0 = the node) leaves room for E2 without changing anything later |
| Q2 | **Once a state is reported, are BOOT and DATA still events?** | (a) **no, never (recommended)**; (b) only while the reported state is a success, so they can't hide a failure; (c) BOOT clears the reported state: it writes 231, and the node is alive until the device reports again | (a) is one rule without flapping: a failing device that restarts doesn't turn OK for a moment, and notification rules don't fire *back to OK* and *failing* in a row. The restart and the data stay visible on the node page and in its last packets. (b) keeps more in the event history, at the price of a second rule. (c) matches "the reported state belongs to the device's run", but makes a watchdog loop flap |
| Q3 | **Can a node in `Direct` mode take EVENTs over NONE and TOKEN32?** | (a) **yes, with the warning of §5 (recommended)**; (b) only from keyed suites; an unkeyed EVENT counts as alive | (a) follows decision 6 of the UDP plan, and TOKEN32 is as safe as an HTTP sensor's URL, which can set a state too. (b) is safer, but it surprises a TOKEN32 shell script that sends EVENTs and sees them ignored |

---

## 13. Implementation notes (where the code differs from the sections above)

- **`LastEventId` instead of `ReportedEventId`.** With decision 2's option, a node's packets can write a 231 or 232 after the report. "The sensor's newest event is the node's own" therefore compares with the last event any of its packets wrote, not only the report. Otherwise every DATA would be followed by a repeat of the reported state at the next heartbeat.
- **The option's guard** is the reported state's kind: BOOT and DATA write their events only while it is a success (`StatusCodeRules.IsSuccess`). A warning (900–999) counts as not OK, so they don't hide it either.
- **`UdpNodeSnapshot` is unchanged.** `AcceptAsync` reads the mode from the row it locks anyway. The download's keep-alive (`FlushAsync`, at most once a minute) loads the row to decide between 230 and nothing.
- **Clearing doesn't invalidate the node cache.** The runtime holds no reported state, and an invalidation would drop a packet in flight.
- **`HeartbeatCheckTask.CreateMissingEvents`** is the check, extracted as a static method that can be limited to some sensors, so tests run it on their own nodes in the shared test database.
- **The node's warnings also cover Alive mode:** when EVENT packets arrive at an `Alive` node, it says they only show it alive and names the setting. That replaces the planned change to `LastPacketsTab.vue`.
- **`pnmtd udp send --type event`** without `--hex` needs `--code`. `--text` is then the message, no longer the raw payload.
- **The tests** (`PNMTD.Tests/Udp/UdpDirectEventsTests.cs`) move event and last-seen times in the database instead of using a clock. The download test uses a clock of its own: the keep-alive is due after a minute.

## Appendix: files touched (E1)

| Area | Files |
|---|---|
| Model | `PNMTD/Models/Enums/UdpEnums.cs` (`UdpEventMode`), `PNMTD/Models/Db/UdpEntities.cs`, the migration `UdpEventMode` |
| Processing | `PNMTD/Udp/UdpPacketProcessor.cs` (`AcceptAsync`, `WriteEventAsync`, `RestoreReportedAsync`, `FlushAsync`), `PNMTD.Lib/Udp/Payloads.cs` (`EventMessage`, next to `ReadEvent`) |
| 460 | `PNMTD/Tasks/HeartbeatCheckTask.cs` |
| API | `PNMTD/Api/V1/Contracts/Udp.cs`, `PNMTD/Api/V1/UdpControllers.cs`, `PNMTD/Services/Domain/UdpNodeService.cs`, `PNMTD/Audit/AuditEvents.cs` |
| MCP | `PNMTD/Tools/Write/MonitoringWriteTools.cs` |
| Documentation page | `PNMTD/Services/Domain/SystemService.cs` |
| CLI | `PNMTD/Cli/UdpCommand.cs` |
| Web UI | `format/udp.ts`, `views/sensors/udp/UdpNodeFields.vue`, `udpDraft.ts`, `UdpNodePanel.vue`, `UdpStatusStrip.vue`, `useNodeActions.ts`, `UdpSettingsDialog.vue`, `views/sensors/SensorFormView.vue`, `views/sensors/SensorView.vue`, `protocol/ProtocolReference.vue`, `protocol/PacketBuilder.vue`, `views/admin/udp/NodesTab.vue`, `api/openapi.json`, `api/schema.d.ts`, `api/resources.ts` |
| Docs | docs/udp-protocol.md, docs/udp-iot-plan.md, docs/features.md, `examples/udp/pnmt_udp.py` (docstring) |
| Tests | `PNMTD.Tests/Udp/UdpDirectEventsTests.cs` (new), `UdpTestHarness.cs`, `Hosting/EndpointAuditTests.cs`, `Mcp/McpExtensionsTests.cs`, `udpDraft.test.ts`, `NodesTab.test.ts` |
