# PNMT 1.40: the roadboard, PNMT on the phone

## What's new

### The roadboard

- **PNMT on your phone,** at `https://pnmt.example.com/pnmt-road/`: the number of errors and warnings, Zabbix's open problems,
  Redmine's counts, one status line, and the availability plan. Numbers by default; details only where an admin switches them on
  (docs/roadboard-plan.md).
- **An installable app:** add it to the home screen on Android and iPhone. It opens at once with the last data, and **never waits
  for a connection**: without one it shows a slim bar, *No connection · data 14:03*, and tries again by itself.
- **Updates install themselves** at a calm moment. *Info & settings* (ⓘ) has *Check for updates* and *Update now*, the versions,
  the connection, the device, the app lock with *Lock now*, your devices and *Disconnect this device*.
- **Connecting a phone:** *Account → Security → Roadboard devices → Connect a device* makes a link that works once, with a QR code.
  **Opening the link connects nothing:** Microsoft's Safe Links, mail gateways and chat previews may open it as often as they like.
  The phone asks, and only the tap on *Connect this device* connects it. From then on `/pnmt-road/` is all it needs.
- **Up to five devices per person** (`Roadboard__MaxDevices`, 1 to 20), each removable on the account page, on another of your
  phones, or by an admin. **A removed phone logs out and deletes all its data** the next time it reaches PNMT.
- **An app lock:** a 4-digit PIN, or the PIN and the phone's fingerprint or face. It locks when the app opens and after a while in
  the background (5 minutes by default). PNMT checks the unlock too, so a copied cookie reads nothing from a locked phone. Ten
  wrong PINs disconnect the device. An admin can require a lock on every device.
- **Page 1:** each element switched on or off and sorted under *Admin → Roadboard*, beside a phone-sized preview. Each shows only
  to people with its area's right (*Monitoring: View* for errors and warnings, and so on).
- **More on page 1, each off until switched on:** *Hosts with errors* (the hosts and their failing and warning sensors, as on the
  dashboard), *Cookie and Seraph* (their summary line, as on the dashboard), and up to five **texts**, written in Markdown with the
  knowledge base's editor. These three take the whole width.
- **A message to a board from the phone:** *✉ Message to a board* sends a board message to the boards, of the kinds and for the
  minutes the admin allows (*Admin → Roadboard → Settings → Board messages from the roadboard*, off by default), for people with
  *Boards: Message*. Your open messages are listed there, with *Withdraw*.
- **The status line:** one line for everyone on the road, shown only while it is set. Set it under *Admin → Roadboard → Status
  line*, or let Cookie set it: a new action, *Roadboard status line* (*Propose* by default, reviewed by Seraph, at most 60 minutes in
  the inbox, ending within 24 hours, never over a person's line), and `set_road_status` in the lounge.
- **Page 2, the plan:** the whole team read-only, *Mine* as a list and *Team* as a grid, days with notes or a comment marked 🗨; your
  own days and notes editable, if the roadboard allows it, back to 14 days ago (a setting) for a day someone forgot.
- **On a desktop** the roadboard uses the whole width: the numbers side by side, the tabs at the top.
- **It looks like PNMT:** the main app's logo, its panels and colours, and **any of its designs**, chosen per browser under *Info &
  settings → Design*. The header shows who is signed in (the plan's code, else the username).
- **The plan's months, years and today** are marked as in the admin's plan; *Mine* and *Team* are the same kind of table, and each
  cell takes its type's colour from edge to edge.
- **`/pnmt-road/` shows nothing to a first visitor** (a plain 404): only a link, a connected device or the installed app gets the page.

## 1.40.1

- **Dependency updates for twelve Dependabot alerts,** all in the web UI's packages. No change to the app's behaviour.
  - **DOMPurify:** Monaco's editor listed its own DOMPurify 3.4.15 as a dependency (seven alerts, one high). The editor never
    loads that package; it ships a copy of its own, which it calls without `SAFE_FOR_TEMPLATES`, `IN_PLACE` or the XHTML parser
    mode that the advisories need. The package now resolves to the app's DOMPurify 3.5.0. The app's own Markdown sanitising
    already used 3.5.0.
  - **KaTeX:** the Markdown math parser asked for KaTeX 0.16, which a low-severity advisory covers (prototype pollution
    bypassing `trust`). It now shares the Markdown editor's (Milkdown's) KaTeX 0.19.1.
  - **glob and minimatch,** in the build and test tools only: ESLint 10.16.0 and typescript-eslint 8.75.0 (both move to
    minimatch 11), glob 14 for js-beautify (used by Vue's test utils), minimatch 11 for editorconfig.
- **The documentation fits a phone again:** the Roadboard right's `Roadboard__MaxDevices` made the *Groups and rights*
  table wider than the screen. Long words in it now break.
- **Updating from 1.40.0** requires only `./update.sh --tag v1.40.1` in the `deploy/` folder.

## 1.40.2

- **The roadboard's *Team* is the admin's plan table:** the day, the date with its hours, your own column first (it stays in
  place while the table scrolls sideways), the responsible and the fallback, the comment, the newest note, the counts with
  their bars, then everyone else. The admin plan's warnings are shown too: empty cells, a responsible who doesn't work, a count
  below its minimum.
- **A new setting decides whether *Team* shows everyone:** *Admin → Roadboard → Plan page → Team shows everyone in the plan*,
  on by default. Off, *Team* shows only your own column, and PNMT doesn't send the others' days to the phone.
- **Updating from 1.40.1** requires only `./update.sh --tag v1.40.2` in the `deploy/` folder.

## 1.40.3

- **The roadboard's plan keeps its header row in view:** the plan fills the screen and its table scrolls inside, so the
  column headers (who is which column), the day, the date and your own column stay in place however far you scroll, in *Team*
  and in *Mine*. The buttons above and below the table stay where they are.
- **Updating from 1.40.2** requires only `./update.sh --tag v1.40.3` in the `deploy/` folder.

## Updating from 1.39

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.40.3`. It takes a backup first.

- **One migration:** four new tables, `roadboard_config`, `roadboard_devices`, `roadboard_links` and `roadboard_status`.
- **The roadboard is off after the update,** and no group has the new rights area *Roadboard* (*Use*, *Message*, *Manage*). Switch it
  on under *Admin → Roadboard → Settings* and give a group *Roadboard: Use*.
- **Behind a reverse proxy,** pass `/pnmt-road/` (all of it) to reach it from outside; the admin UI can stay internal.
- **HTTPS** is needed for installing the app and for the fingerprint lock.
- **The API:** new `GET/PUT /api/v1/roadboard/config`, `POST roadboard/preview`, `GET roadboard/devices`, `DELETE roadboard/devices/{id}`,
  `GET/PUT/DELETE roadboard/status`; `GET account/roadboard`, `POST/DELETE account/roadboard/link`, `PUT/DELETE
  account/roadboard/devices/{id}`; and the phone's own API under `/pnmt-road/api`.
- **New audit events:** `RoadboardLinkCreated`, `RoadboardLinkWithdrawn`, `RoadboardLinkRefused`, `RoadboardDeviceConnected`,
  `RoadboardDeviceRenamed`, `RoadboardDeviceRemoved`, `RoadboardLockSet`, `RoadboardLockChanged`, `RoadboardLockRemoved`,
  `RoadboardConfigChanged`, `RoadboardStatusSet`, `RoadboardStatusCleared`. Board messages sent from a phone are the existing
  `BoardMessageSent` and `BoardMessageWithdrawn`, by the person via the device.
- **Cookie:** a new action level, *Roadboard status line*, and the limit `RoadStatusPerDay` (10; ceiling `Cookie__Ceilings__RoadStatusPerDay`,
  50). Cookie's group needs *Roadboard: Message* for it.

## Good to know

- **Tested in browsers,** not yet on every phone. Try the install, the offline start and the fingerprint lock on your phones over
  HTTPS before handing out links.
- **On an iPhone,** a cookie set in Safari may not reach the app on the home screen. Install first (*Share → Add to Home Screen* on
  `/pnmt-road/`), open the app, and paste the link there; the link is used only when you connect.
- **The app lock guards a phone someone else holds unlocked.** It doesn't stop someone with developer tools on an unlocked phone from
  reading the stored numbers: remove a lost phone.
