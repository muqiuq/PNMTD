# PNMT 1.38: open Zabbix problems on boards

## What's new

### *Open Zabbix problems*, a new board element

- **Only the problems open right now,** from Zabbix's live list. Nothing resolved, no history.
- **Worst first:** by severity, then newest first within a severity. When the element is full, *+ n more* hides only the least
  severe.
- **Choose the severities** with six chips in the element's settings, any set of the six. New elements show Disaster, High,
  Average and Warning. The last chosen chip can't be switched off.
- **Disaster blinks** every 2 seconds: one second filled in Disaster's red, one second plain, with a red bar on the left and the
  *Disaster* tag always visible. All Disaster rows on a board blink in step. It stays solid red, without blinking, when the
  element's *Blink Disaster problems* is off, the board's *Motion* (Look) is off, or the screen asks for reduced motion.
- **Acknowledged problems** are shown with a *✓ ack* mark, or hidden with *Hide acknowledged*.
- **Host groups, suppressed problems and 1 to 50 rows** (20 by default), as on the other Zabbix elements.
- **When nothing is open** it says so, and names the severities it watches, e.g. *✓ No open Disaster or High problems*.
- The seeded NOC board of a development install has one, set to Disaster and High.

### Fixes for every list on a board

- **The last row of a list could disappear** behind *+ 1 more* in a scaled board, such as the editor's preview, and an element
  with its own height never got it back. Fit to window now measures where each row ends.
- **A list that changed twice in quick succession** could keep the row count of the earlier items. It now measures again.

## 1.38.3

- **DOMPurify 3.5.0** (from 3.4.17), which cleans the SVG of Mermaid diagrams in Markdown.
- **Updating from 1.38.2** requires only `./update.sh --tag v1.38.3` in the `deploy/` folder.

## 1.38.2

- **No change for the app:** the tests' shared apps stop at the end of their class, so their job runner no longer takes
  another class's MikroTik commands (a CI failure, not one of PNMTD's).
- **Updating from 1.38.1** requires only `./update.sh --tag v1.38.3` in the `deploy/` folder.

## 1.38.1

- **No change for the app:** a dependency update (cross-spawn 7.1.2, used only by the UI's build tools) and a sturdier
  wait for the WireGuard gateway in `start.sh`, for development.
- **Updating from 1.38.0** requires only `./update.sh --tag v1.38.3` in the `deploy/` folder.

## Updating from 1.37

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.38.3`. It takes a backup first.

- **No migration.** The element's settings live in the board's layout, like every other element's.
- **The agents are unchanged.**
- **The API:** `ZabbixOpen` is a new element type; element settings have `severities`, `hideAcknowledged` and `blink`, and a board
  problem has `acknowledged`.

## Good to know

- **The existing *Zabbix problems* and *Latest Zabbix problems* elements, and the status bar's Zabbix rule,** keep *from the
  severity* and behave as before.
- **Rolling back to 1.37:** 1.37 can't read a layout with the new element and shows that board empty, so remove the element
  before rolling back.
