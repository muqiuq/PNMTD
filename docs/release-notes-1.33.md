# PNMT 1.33: logic, what PNMT does by itself when an event comes in

## What's new

### Logic

- **A new page, *Alerts → Logic*.** A logic is *when → only if → then*, and *when it's over*. There can be many, each on or off; they
  run in the page's order.
- **After the notification rules:** the notification task hands each event over once it has decided every rule for it, so an alert
  never waits for a logic. A board shows a logic's box within seconds of the event, at most about 16.
- **When:**
  - sensors, hosts, or everything from an importance up, with exclusions;
  - codes and ranges (`471, 473-479`), or a kind: not OK, failure, warning, OK, any;
  - when it starts, or every event;
  - text in the message (*contains*, or a regular expression);
  - whether a notification rule reached anybody, for a safety net.
- **Only if:** in or outside working hours, a working or closed day, weekdays and times; another sensor's state; *N times within M
  minutes*; *at least N of these sensors* failing now.
- **Then:**
  - **a box on chosen boards,** withdrawn when it's over;
  - **a notice in the lounge** (below);
  - **Pushover or e-mail** to the day's responsible, a responsibility's owner, a person or a group. **With *fallbacks* on,** the plan's
    next steps and a stand-in are asked when nobody is available; with it off, only the first. *Working hours only* is a choice too;
  - a notification address or webhook, an event on a Simple sensor, acknowledging the sensor, a checklist run, a Redmine ticket.
- **While it lasts** (the default): one problem is one box and one push.
  - The sensor's next event that no longer matches (OK again, another code, an acknowledgement) closes it, withdraws the box and tells
    the same people it's resolved.
  - *Only if it lasts N minutes* keeps flapping quiet.
  - *Escalate every N minutes* tells the next one in the chain until someone acknowledges the sensor.
- **Each time:** every match acts, with a cooldown.
- **Chains:** an event a logic writes reaches other logics only with *pass through* on. A circle is refused when saving, a logic never
  runs twice in one chain, and chains stop at three.
- **The editor:**
  - a sentence on top says what the logic does;
  - *who* shows whom the action reaches today, and who is next;
  - previews of the box and of the lounge's card;
  - *Test* runs the logic against a past or a sample event without sending anything, and *Send for real…* sends it with *[Test]*;
  - ten templates to start from.
- **Every run is kept** (90 days), with why: who got the push and as what, which condition didn't hold, why nobody was reached.
  *Runs* filters them and exports CSV; *End now…* ends an open one.
- **Safe by default:** at most 30 runs an hour per logic, six lounge notices an hour, events older than 30 minutes dropped. The new system
  sensor ***Logic*** warns (939) when a logic reached nobody, failed, was throttled, looped or got its events too late, and fails
  (439) for a logic set to *fail* when nobody is available.
- **Elsewhere:** *Used by logics* on sensors, hosts and boards, and in their delete confirmations; board messages from a logic are signed
  *Logic: name*.
- **Cookie and MCP** read logics and their runs (`logics_list`, `logic_get`, `logic_runs`); neither changes one.

### The lounge

- **A logic's notice is a card** with its kind, title and text, and the logic's name. When it's over, a line under it: *OK again after
  41 min*.
- **The voices leave a notice alone by default.** With *may take it up*, one voice takes it up once, after Jev's screening, in the awake
  hours and within an hour. A notice never wakes the lounge.
- **A closed lounge** takes no notices: the action is skipped, without a warning.

### Fixed

- **The web UI's menu test** expected the menu order before 1.32, so 1.32.0's web check failed. The menu itself is unchanged.

## Updating from 1.32

In the `deploy/` folder: `git pull`, then `./update.sh --tag v1.33.0`. It takes a backup first.

- **One migration:** the logics' tables, and new columns on board messages and lounge messages. **Nothing changes until someone makes a
  logic:** with no logic on, nothing is handed over.
- **The agents are unchanged.** Servers keep running their 1.31 agent.
- **A new rights area, *Logic*** (View, Edit), **granted to nobody.** Admins have it all. Give *Edit* to the groups who set logics up
  (*Admin → Groups*).
- **A new background task, *Logic*,** shows on *System health*, every 5 seconds.

## Good to know

- **Logic only adds to the notification rules:** it runs after them, so it can't hold back or replace what they send.
- **Saving a logic needs each of its actions' rights:** *Boards: Message* for a box, *Lounge: Use* for a notice, *Monitoring: Edit* for an
  event on a sensor, *Monitoring: Acknowledge*, *Checklists: Edit*, *Redmine: Manage*. Pushover, e-mail and webhooks need *Logic: Edit*
  only. A logic keeps working when the person who saved it loses a right.
- **Everyone signed in reads the lounge,** so the editor says how many of them can't see the monitoring. Messages that name people
  (servers' and routers' logins) are left out of boards and the lounge.
- **Available** means: an active account, working that day by the availability plan, and with a Pushover key or e-mail address for the
  channel. On a closed day the plan's people aren't available; with *fallbacks* on, the stand-in is reached.
- **A box lasts** at most `Boards__MessageMaxMinutes`, even while it lasts; a logic set to withdraw it ends it sooner.
- **The settings** are `Logic__*` (deploy/README.md, *Logic*): the tick, the age limit, the hourly limits, how long a logic stays open,
  how long runs are kept, the chain's depth, the lounge's limits.
- **The plan:** docs/logic-plan.md, with, in §20 *As built*, where the build differs from it.
