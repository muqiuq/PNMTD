# PNMT 1.35: UDP nodes that report their own event codes

## What's new

### EVENT packets as the node's events

- **A new setting on every UDP node, *EVENT packets*:**
  - ***Show the node alive*** is the default, and what 1.34 did: an EVENT counts as alive (230), and its code and message are kept
    only with the last EVENT packet;
  - ***Are the node's events***: an EVENT on channel 0 writes its code and message as the node's event, as
    `/event/<token>/<code>/<message>` does for an HTTP sensor. A device can make its node fail ("503 Pump: overcurrent"), warn
    (900–999) or turn OK (200), with codes from 0 to 65,535.
- **The reported state holds until the device's next EVENT.** Heartbeats, command results, firmware reports and JOINs keep the node
  alive without changing it, and they write no event of their own. One change is one event, for logic and notification rules alike.
- **BOOT and DATA write no event either once a state is reported.** The restart, its reason, the firmware version and the data stay on
  the node's page and in its last packets.
- ***BOOT and DATA are events too*** keeps them as 231 and 232, but only while the reported state is OK, so they can't hide a failure.
  It is off by default and shown only with *Are the node's events*.
- **460 still comes when the device goes silent.** For a UDP node, *Heartbeat missing* now counts from its last accepted packet, not
  from its newest event. The device's next packet after a 460 writes its reported state again, with its own reason.
- **The node's page:**
  - *Reported by the device* on the status strip: the code, the message, and since when;
  - ***Clear reported state…*** in the node's menu, for a device that reported a problem and never reports again. It writes no event:
    the next packet shows the node alive, or the device's next EVENT sets its own code. It is audited.
- **Warnings on the node:**
  - EVENTs that arrive at a node set to *Show the node alive*, with the setting to change;
  - an EVENT on a channel other than 0, which isn't the node's;
  - EVENTs over NONE or TOKEN32, or without replay protection: anyone who has seen a packet can then set the node's state, or send an
    old one again. They are accepted all the same.
- **The packet builder** on the *Protocol* page has fields of their own for an EVENT: channel, code and message.
- ***Admin → UDP nodes*** marks the nodes whose EVENT packets are their events.
- **Tools:**
  - `pnmtd udp send --type event --code 503 --text "Pump: overcurrent"` builds the EVENT (`--channel` for another channel, `--hex`
    for the raw payload);
  - `pnmtd udp node --event 503:"Pump: overcurrent"` makes the simulated device send one EVENT after its BOOT;
  - `examples/udp/pnmt_udp.py event --code 503 --text …` already could.
- **MCP:** `sensor_update` and `sensor_create` take `udp.eventMode` and `udp.bootAndDataEvents`.

## 1.35.1

- **A git repository on HTTPS with an untrusted certificate says so again.** The image's git (Debian's, with GnuTLS) words it
  *SSL certificate verification failed: certificate signer not trusted*, which PNMT didn't recognise: the test answered
  *git failed* instead of *The server's certificate isn't trusted*, and didn't point to *Skip TLS verification*. Both wordings
  count now.
- **The deploy test no longer fails on about every second run.** It compared the repository key's fingerprint after a restore as
  a pattern, and the answer writes a `+` as `\u002B`; it compares the text as it is now.
- **A browser test of UDP nodes expects *events only alive*** in a node's settings line, as 1.35.0 shows it.
- **Updating from 1.35.0:** `./update.sh --tag v1.35.1`. No migration, nothing to configure.

## 1.35.2

- **The dashboard's browser test no longer fails in the evening.** At 1920×1080 it expected all problems above the fold, the
  warnings included. After the working day the demo data's evening check is overdue, and on Mondays its weekly walk too: two
  more warnings on PNMT's host, at the end of the problems. The problems may now reach as far below the fold as the warnings
  take, as the recent changes already could.
- PNMT itself is unchanged: the fix is in the test.
- **Updating from 1.35.0 or 1.35.1:** `./update.sh --tag v1.35.2`. No migration, nothing to configure.

## 1.35.3

- **Scroll long tab rows with a mouse.** On sensor pages and other pages with more tabs than fit on one line, use the
  arrows at either end to bring hidden tabs into view. The current page stays open while you scroll.
- **Dismiss the availability picker by clicking outside it.** After opening a cell such as *ANWE*, click the blank space
  beside the table or elsewhere on the page to close the picker and clear the selection without changing the plan.
- **Updating from 1.35.0 through 1.35.2** requires only `./update.sh --tag v1.35.3` in the `deploy/` folder.

## 1.35.4

- **The availability browser test works at the start of the month.** It uses *Go to a day* to reach the first of the
  following month before checking the month heading. The grid renders only the rows near the current scroll position.
- **The dashboard browser test waits for the reported warning.** Refresh can reuse a snapshot for two seconds. The test
  now waits for the test sensor’s code 954 before checking its warning badges, message and position among the problems.
- **Updating from 1.35.0 through 1.35.3** requires only `./update.sh --tag v1.35.4` in the `deploy/` folder.

## 1.35.5

- **Read responsibilities directly on the overview.** Each box shows the full name and up to two lines of its summary.
  Select a box to read the full summary and escalation order.
- **Choose how to arrange the boxes.** Responsibilities without saved positions appear in a narrow alphabetical grid.
  Use *Arrange → Narrow grid* to align the whole map, or *Around their responsible* to group boxes around the first
  person in each escalation order. Existing saved positions are respected. Use *Save layout* to share an arrangement.
- **Updating from 1.35.0 through 1.35.4** requires only `./update.sh --tag v1.35.5` in the `deploy/` folder.

## Updating from 1.34

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.35.5`. It takes a backup first.

- **One migration:** six columns on `udp_nodes`, the setting and what the device reported. **Every node keeps *Show the node alive*:**
  nothing changes until you switch one.
- **The agents are unchanged.**
- **A new audit event, *UDP reported state cleared*,** and a new endpoint, `POST /api/v1/sensors/{id}/udp/clear-reported`
  (*Monitoring: Edit*).

## Good to know

- **Only channel 0 is the node's event.** Sensors per channel, as the protocol's CHANNEL field was meant for, are a later step.
- **The device is the source of the state.** An HTTP `/event` on the node holds only until its next packet, which writes the reported
  state again.
- **For a device:** send an EVENT when its state changes and heartbeats in between, and send the current state again after a BOOT. A
  device that sends the same EVENT every interval works too: the repeats are folded as for every sensor.
- **Use a keyed suite with replay protection** for a node whose EVENTs are its events. Over TOKEN32 the counter isn't enforced, so a
  recorded "200" could be sent again later to hide a failure.
- **The message:** control characters become spaces, invalid UTF-8 becomes U+FFFD, and an empty message is stored as none.
- **Switching back to *Show the node alive*** forgets what the device reported. Its next packet writes 230.
- **The plan:** docs/udp-direct-events-plan.md, with the decisions in §12 and, in §13, where the build differs from it. The protocol,
  docs/udp-protocol.md, describes EVENT's two meanings and adds them to the device checklist.
