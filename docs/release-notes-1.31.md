# PNMT 1.31: warnings, acknowledging, alarms that stay, reboots and agent updates from PNMT, rollouts, DNS records edited where they show

## What's new

### Warnings, and acknowledging

- **A third state, *Warning*,** for every code from 900 to 999. It shows amber on the dashboard, the hosts, boards and the network
  map, and counts as up. PNMT's own conditions that can be a warning have a twin: its failure code plus 500 (454 a failure, 954 the
  same as a warning). The *Documentation* page lists the pairs.
- **Each notification rule has a *Warnings* switch,** off by default. Without it a rule treats a warning as OK, so Failure → Warning
  counts as resolved; with it, warnings are sent with the subject *Warning*. The Notification manager lists the sensors whose
  warnings no rule sends.
- **Acknowledging simple sensors:** Simple, Value check and Heartbeat sensors can be set to be acknowledgeable, with a code (201 by
  default) and a message. *Acknowledge…* at the top of the *Configuration* box, after a confirmation with an optional note, writes
  "Acknowledged by *name* (*user*): *note*".
- **A new right, *Monitoring: Acknowledge*,** between *Details* and *Edit*: it acknowledges sensors and alarms, and changes nothing
  about them. *Edit* includes it.

### Windows and Linux servers: alarms that stay, and a *Settings* tab

- **Bursts of failed logins, critical log entries, unregistered SSH keys and logins now keep the server's sensor bad until someone
  acknowledges them.** They no longer turn OK at the next heartbeat. Conditions that last (pending security updates, a high-risk
  update, a failed upgrade, the agent's own problems) end with their cause, as before.
- **The server's new *Settings* tab:**
  - *Conditions*: each off, a warning or a failure, with its threshold or days;
  - *Logins*: warn about successful or failed logins, by kind (remote, console, network, sudo and su, file transfer), for every
    account or admins only, except accounts and source networks. Off by default;
  - *OS updates* (Linux): the settings moved here from the *OS updates* tab;
  - *What this server allows PNMT*: whether PNMT may reboot it and update its agent, and where that is changed on the server.
- **Acknowledge** at the top of the server's *Overview* and in the *Configuration* box on its *Events* tab, one alarm or all of them.
  The status strip says *N alarms to acknowledge*.
- ***Admin → Servers → Defaults*:** the conditions, logins and OS update settings a new server gets, per platform, and *Apply to
  existing servers…* with a preview.

### MikroTik routers

- ***Poll every*,** with presets of 1, 5, 15 and 60 minutes, from 1 minute up to 24 hours. Each router polls with a stable offset of
  up to a tenth of its interval, so routers added together don't poll at the same moment.
- **The status strip and *Setup* say how the router is reached** (*Connects over SSH for each poll*, or through the tunnel), and show
  the last poll's duration and the next poll. There never was an SSH connection kept open between polls.
- **Login warnings,** per router in its settings: off, a warning (944) or a failure (444); successful and failed logins; by way
  (WinBox, WebFig, API, SSH, Telnet, FTP, console); except accounts and source networks. Each lasts until acknowledged on the
  router's *Events* tab. PNMT's own logins never count.

### DNS zones

- **The mismatches first,** then the answers the zone file lacks (*Not in the zone file*); *All records* is folded.
- **A record's TTL and value are edited in place,** records are added (*Add record*, with *Look up*) and deleted, and *Accept the
  actual value…* makes what the resolvers answer the reference, per name and type, after a warning and a checkbox.
- **PNMT's zone file keeps its comments and layout,** and its SOA serial goes up. It now reads BIND syntax: `$ORIGIN`, `$TTL`, `@`,
  relative names, comments at the end of a line, TXT in several strings. An MX record's priority is compared too.

### Reboots and agent updates from PNMT

- ***Reboot…*** on a server's *Overview* and in its *More* menu (*Servers: Run*), with a reason. The reboot waits for the time the
  server allows; it shows as pending with *Cancel* until then, and the restart's event says who asked for it.
- **The server decides,** in its own configuration, as for scripts and OS updates:
  - **Linux:** `config.yaml`'s `reboot` block, **allowed by default at 04:00 local time**, every day;
  - **Windows:** the agent window's new *Remote* tab (or `state\remote-policy.json`), off by default;
  - either can allow other times and days, or any time with a minute's notice. A time missed by more than an hour waits for the
    next one.
- **Agent updates from PNMT:** off by default on both platforms, switched on on the server (`agent_update: remote: true`, or the
  *Remote* tab). The update is the one `update` runs: PNMT's signed manifest, the SHA-256, and the rollback when the new version
  doesn't run within 30 seconds. *Update to x.y.z* on the server's *Agent* tab starts it, as a rollout of that one server.
- **On the server:** `pnmt-agent config reboot on|off|anytime|at 04:00[,22:30] [--days sat,sun]`, `config remote-update on|off`
  and `reboot [status|cancel]` (Linux, keeping `config.yaml`'s comments); the same verbs for `pnmt-sensor.exe` on Windows.

### Rollouts

- ***Admin → Servers → Rollouts*:** agent updates (Windows and Linux) or OS updates (Linux: upgrade or full upgrade) over many
  servers, never both in one rollout, and never both on a server at once.
- **In waves:** a canary first, then waves of a size, at most so many at once, with a pause between waves, optionally only within
  hours and days of each server's local time.
- **Checked after each server:** back in time, stable, its state not worse, its services still running (OS updates), optionally a
  diagnostics set. Then a reboot if wanted: never, at the server's next allowed time, or for OS updates only when the server needs
  one.
- **On a failure** the rollout pauses for a person, or goes on, and stops after so many; *Retry failed* takes failed servers once
  more. A server's own notifications stay quiet while it is updated.
- **Presets** per kind, a preview before the start (the waves, the servers skipped and why, the time), and a live page with each
  server's state, the timeline and *Pause*, *Resume*, *Stop*.
- **A new system sensor, *Rollouts*:** 935 while a rollout waits for a person, 435 when one stopped. Notification rules reach people
  as for any sensor.

## Updating from 1.30

In the `deploy/` folder: `git pull`, then `./update.sh --tag v1.31.0`. It takes a backup first.

- **Six migrations:** acknowledging and the rules' *Warnings* switch; server alarms, their settings and the defaults; DNS answers
  and MX priorities; reboots and agent updates; routers' login warnings and poll times; rollouts and their presets.
- **The agents are new too (1.31.0).** Update them with `pnmt-agent update` (Linux) or *Update* in the agent's window (Windows).
  Older agents keep working; what they can't do yet (reboots, updates from PNMT) shows greyed out, with the reason.
- **Linux servers become rebootable from PNMT at 04:00 once they run the 1.31 agent,** also those joined before: a `config.yaml`
  without a `reboot` block allows it. Where that's not wanted, run `pnmt-agent config reboot off` on the server, or set
  `reboot: allowed: false`, before or after updating the agent. PNMT itself never reboots a server nobody asked it to.
- **Codes from 900 to 999 are warnings now.** A sensor that sends one turns *Warning* instead of *Failing*, and its notifications stop
  until a rule that covers it has *Warnings* switched on. PNMT's log says at the update how many sensors sent such a code in the last
  90 days, and the Notification manager lists them.
- **Each server keeps its event switches,** an *on* becoming a condition raised as a failure. What changes is that 453/463, 454/464
  and 465 stay until acknowledged. Give *Monitoring: Acknowledge* to the groups who should acknowledge (*Admin → Groups*); *Edit*
  includes it.

## Good to know

- **Editing a DNS zone changes PNMT's zone file only,** the reference PNMT compares with, never the zone at your DNS provider.
- **Accepting the resolvers' answer** makes it the reference: if the change wasn't yours (a hijacked domain, a mistake at the
  provider), PNMT stops reporting it. The dialog says so, and wants the checkbox ticked.
- **Rollouts need *Servers: Run*,** agent updates also *Servers: Manage*. People with *Servers: Run* alone see the *Rollouts* tab only.
- **Cookie and MCP** acknowledge nothing, reboot nothing and start no rollout.
- **The plan:** docs/fix-run1-plan.md, with, in §16 *As built*, where the build differs from it.
