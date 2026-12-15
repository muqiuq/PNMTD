# Plan: The roadboard: PNMT on the phone, under its own path, as an installable app, for people on the road

| | |
|---|---|
| Status | **Built (§23). Released in 1.40.0** (2026-12-15), after five reviews; P0's checks on real phones are open. **Revision 3: decisions 13–16 confirmed** (the lock can be required, PNMT enforces it, ten wrong PINs delete everything, offline data kept 30 days). **Revision 2: the review's answers applied** (§22, 2026-12-14): the path **`/pnmt-road/`**, **1 to 20 devices in `.env`**, and **a removed device logs out and deletes all its local data.** **Added:** the app **never hangs** without a connection and shows a bar instead (§10.4); it **updates itself,** with an *Update* button in ***Info & settings*** (§10.5, §11.2); an **app lock** with a 4-digit PIN or the device's fingerprint or face (§5.7); and **links that scanners such as Microsoft's Safe Links can open as often as they like** without connecting anything (§5.3). Revision 1 was the first plan |
| Date | 2026-12-14 |
| Scope | **The roadboard:** a small app for the phone, at its own path, with its own configuration:<ol><li>**Its own path, `/pnmt-road/`,** with its data under `/pnmt-road/api/`. **Everything a connected phone needs is under that path:** a reverse proxy can pass `/pnmt-road/` and block `/pnmt-admin/` and `/api/` (§4).</li><li>**Devices, not sign-in.** A person makes **a one-time link** in the admin UI (or on a phone already connected, if allowed). The first device that opens it and taps *Connect* gets a long-lived cookie, and from then on `https://pnmt.example.com/pnmt-road/` is all it needs. **At most five devices per person** (1–20, in `.env`), each removable by hand; **a removed device logs out and deletes all its local data** (§5).</li><li>**Opening the link never connects anything:** scanners and previews fetch it freely; only a person's tap on *Connect* does (§5.3).</li><li>**An app lock:** a 4-digit PIN, or the device's fingerprint or face (§5.7).</li><li>**Page 1, *Status*:** the numbers, never the details: **PNMT's errors and warnings, Zabbix's problems, Redmine's counts,** and **one status line** that Cookie or a person sets, shown only when it isn't empty. **Each element can be switched on or off and sorted** (§7, §8).</li><li>**Page 2, *Plan*:** **the availability plan, read-only,** except **one's own column and one's own notes.** Whether the page exists, and whether it can be edited, are settings (§9).</li><li>**An installable PWA,** mobile first, **keeping the last data in local storage** so it opens at once and still shows something without a connection. **It never hangs without a connection to PNMT:** it shows a little bar, *No connection* (§10.4). **It updates itself,** with an *Update* button in ***Info & settings***, where the general information is too (§10.5, §11.2).</li><li>**Configured separately from the boards,** on its own admin page, *Admin → Roadboard*, with a phone-sized preview (§12).</li></ol> |
| Not in scope | <ul><li>**Details of anything:** no sensor names, no problem texts, no ticket subjects, no lists. Numbers only (requirement).</li><li>**Acting from the road:** no acknowledging, no comments, no Cookie chat, no lounge.</li><li>**Push notifications, the app icon's badge, offline edits** (§20).</li><li>**The plan's other edit features** on the phone: *Fill*, the responsible, the fallback, the comments, other people's columns (requirement).</li><li>**Changing the boards.** `/pnmt-board/` stays as it is; the roadboard shares code, not configuration.</li><li>**A native app,** or an app store.</li></ul> |
| References | <ul><li>**docs/boards-plan.md:** §4 (a second app and build in `PNMTD.WebUI`, its own path), §5 (tokens, `BoardGuard`), §7 (the element sources), §14 (privacy).</li><li>**docs/board-messages-plan.md §8:** Cookie's board message, the template for Cookie's status line (§8.3).</li><li>**docs/availability-extensions-plan.md §6:** the notes.</li><li>**docs/mcp-plan.md §5.2–5.3:** a principal of its own with its user's rights capped (`McpPrincipal`, `McpRights`), the template for a device's principal (§5.6).</li><li>**docs/release-notes-1.39.md:** passkeys, and asking again for the password after 10 minutes (§5.2).</li><li>**deploy/README.md,** *Behind a reverse proxy*.</li></ul> |
| Target | 1.40.0 |

**Words.**

- ***The roadboard*** is the app at `/pnmt-road/`, for phones. It is called a roadboard because it is a board for the road; it is not a *board* (docs/boards-plan.md) and has no token of its own.
- ***A device*** is one browser or installed app on one phone (or tablet, or laptop) that a person has connected. It belongs to that person, and acts as them, with fewer rights (§5.6).
- ***A link*** is the one-time URL that connects a device: `https://pnmt.example.com/pnmt-road/pnmr_…`. It works once, for a limited time.
- ***The device cookie*** is what a connected device sends with each request. It names the device, not a session.
- ***The app lock*** is a PIN or the device's biometrics that a person can put in front of the app on their device (§5.7).
- ***Info & settings*** is the app's page for the versions and the *Update* button, the connection, the device and its lock, and *Disconnect* (§11.2).
- ***The status line*** is one line of text for everyone on the road: *"Mail server down at the main site since 14:10, we're on it"*. Set by Cookie or a person, empty most of the time.
- ***Page 1, Status*** and ***page 2, Plan*** are the roadboard's two pages.
- ***The configuration*** is one for the whole PNMT: which elements, in which order, with which settings; whether the plan page exists and can be edited; the lock; the limits (§6). The number of devices per person is in `.env`.

---

## 1. Summary

| Topic | Decision |
|---|---|
| **Where** | **`/pnmt-road/` serves the app, its manifest and its service worker; `/pnmt-road/api/…` its data.** Nothing a connected device needs is under `/pnmt-admin` or `/api`. A proxy that passes only the sensor paths and `/pnmt-road/` gives full road use (§4) |
| **A third build** | **The roadboard is a third Vite build of `PNMTD.WebUI`** (`road/` as its root, `dist-road` → `wwwroot/pnmt-road`), as the board app is the second. Shared parts in `src/roadboard/`, used by the admin preview; app-only parts in `src/road-app/`. The boards' lint boundary and bundle check apply, with a limit of **150 kB gzipped** (§4.3) |
| **Connecting a device** | **A person makes a link** under *Your account → Security → Roadboard devices*: one-time, valid **60 minutes** (15 min to 7 days, a setting), shown with *Copy* and a **QR code**. Making one more than 10 minutes after sign-in asks for the password or passkey, as adding a passkey does. **Opening the link costs nothing:** no GET changes anything; the device is connected only by a POST that the tap on ***Connect this device*** sends. **Microsoft's Safe Links, mail gateways and previews may open it as often as they like** (§5.2, §5.3) |
| **After that** | **An `HttpOnly`, `Secure`, `SameSite=Strict` cookie, `Path=/pnmt-road`,** holding a random secret that PNMT finds by its SHA-256. It is renewed once a day while used, so it doesn't run out (browsers cap a cookie at 400 days). **`/pnmt-road/` alone is enough** (§5.4) |
| **Five devices** | **At most five per person** (`Roadboard__MaxDevices` in `.env`, 1–20). A sixth link can't be made until one is removed. **Removed by the person** (in the admin UI, on another of their devices, or on the device itself), **by an admin**, **when unused for 90 days** (a setting), **after ten wrong PINs**, and **when the person is deactivated or deleted.** **The removed device logs out and deletes all its local data** at its next contact (§5.5) |
| **App lock** | **Per device, optional:** a **4-digit PIN**, or **PIN and biometrics** (fingerprint, face, the device's own code, through WebAuthn). The admin can require it. **Enforced by PNMT too** (an unlock cookie that ends *Lock after* minutes after the last request), and **working offline** (a local PIN hash, a challenge given in advance). Ten wrong PINs delete everything (§5.7) |
| **What a device may do** | **It acts as its person, with their rights capped:** *Monitoring*, *Zabbix*, *Redmine* and *Availability* at *View*, *Roadboard* at *Use*, never admin. **An element shows only if the person holds its area's right.** Editing the plan uses the rule that already exists: one's own column from today on, and one's own notes, for everyone in the plan (§5.6) |
| **Who may** | **A new area, *Roadboard*: *Use*, *Message*, *Manage*.** *Use* connects devices and uses the roadboard. *Message* also sets the status line. *Manage* also configures the roadboard and removes anyone's device. **And a switch: the roadboard is off until an admin switches it on** (§6, §15) |
| **Page 1: Status** | **Elements, each on or off and in any order:** the status line; **errors** (failing sensors); **warnings**; **Zabbix** (open problems, per severity); **Redmine** (open, urgent, unassigned, overdue, received today, solved today: tiles to choose). **Proposed in addition, off by default:** *on duty today* and *the uplink*. **Big numbers, a colour and a word, no details** (§7) |
| **The status line** | **One line, up to 300 characters, with a kind** (information, warning, alert, maintenance, all clear) **and an optional end.** Shown only when it has text. **Set on *Admin → Roadboard → Status line*** with *Roadboard: Message*, **or by Cookie** through a new action, *Road status*: *Propose* by default, Seraph's review in *Auto*, and a lounge tool. **Cookie never replaces a person's line** (§8) |
| **Page 2: Plan** | **The availability plan for a phone:** *Mine* (one's own days as a list, tap to change) and *Team* (the grid, read-only, one's own column first). Day details with the responsible, the fallback, holidays and notes. **Two settings:** the page on or off, and editing on or off (§9) |
| **PWA** | **A manifest and a hand-written service worker** (no new dependency): installable on Android and iOS, the shell cached, **the last *Status* and *Plan* kept in local storage** and shown at once with *as of 14:03*. **API answers are never cached by the service worker.** A disconnected device deletes all its local data (§10) |
| **Never hangs** | **The start never waits for the network;** every request has a timeout (8 s, 15 s for writes); nothing blocks the page. **Without a connection: the last data and a slim bar, *No connection · data 14:03*.** Only PNMT's own *device unknown* logs a phone out, never a proxy's answer (§10.4) |
| **Updates** | **Automatic:** looked for at start, in front, every 30 min and when PNMT's version changes; downloaded in the background; **taken over at a calm moment** (no sheet open, no save running). **An *Update now* button in *Info & settings*,** with the versions, the connection, the device, the lock and *Disconnect* (§10.5, §11.2) |
| **Mobile first** | **Designed at 360 × 740,** usable from 320 px, a bottom tab bar, touch targets of 48 px, light and dark from the system, safe areas respected. Larger screens get the same column, centred (§11) |
| **The admin UI** | ***Admin → Roadboard*:** *Status page* (elements: switch, drag to sort, settings), *Plan page*, *Status line*, *Devices* (everyone's), *Settings*, with **a phone-sized live preview**. **Your own devices** on *Your account → Security* (§12) |
| **New data** | **Four tables:** `roadboard_config` (one row), `roadboard_devices` (with the lock), `roadboard_links`, `roadboard_status` (one row). Nothing new from Redmine or Zabbix: the elements read the snapshots the boards read (§13) |
| **Audit** | Links made, devices connected, renamed and removed (with why), the lock set, changed and switched off, ten wrong PINs, refused links, the configuration's changes, the status line set and cleared (§15.2) |

---

## 2. Today (checked in the code)

### 2.1 What the boards already give

- **A second app under its own path,** built from `PNMTD.WebUI` with its own Vite config (`vite.board.config.ts`, root `PNMTD.WebUI/board/`), served by `Hosting/BoardHosting.cs`: the 301 from `/pnmt-board`, static files with `immutable` assets and `no-cache` for the rest, the fallback to `index.html`, and a ProblemDetails 404 under `/pnmt-board/api`. **With `Boards__Enabled=false`, all of `/pnmt-board` is a bare 404** (`BoardHosting.cs:36-41`).
- **A token found by its SHA-256,** with a guard that blocks an address after unknown tokens and a budget per address (`Boards/BoardAccess.cs:36-79`, `BoardGuard`). The roadboard's links and devices use the same pattern (§5).
- **`BoardAccess.SignedIn`** (`BoardAccess.cs:85-87`) defines a session past two-factor and without pending password changes. The roadboard doesn't take sessions at all (§5.4), so it doesn't need it.
- **The element sources** in `Boards/BoardData.cs`: monitoring counts with importance, `HostState.Warning` and `SensorState.Warning` (`:235-284`), the Zabbix snapshot with acknowledgement and suppression filters (`:523-530`), Redmine's overview counts (received and solved today among them), *on duty* from the plan. **The roadboard reads the same,** and doesn't compute anything of its own (§7.2).
- **The boards' build check:** a plugin in `vite.board.config.ts` fails the build when admin UI modules or heavy libraries get in, or the JavaScript is over 250 kB gzipped.

### 2.2 Sign-in and rights

- **The session cookie** is `HttpOnly`, `SameSite=Strict`, `Path=/`, with sliding expiration over `Auth:SessionDays` (`Auth/AuthSetup.cs:67-73`). It would reach `/pnmt-road/api` as well; the roadboard ignores it (§5.4).
- **Authentication is skipped per path** in `Program.cs:305-307` (sensor, agent and connector paths). The roadboard's path joins that list and authenticates its own way.
- **A capped principal exists:** `Mcp/McpPrincipal.cs` builds a principal from a token's user with the rights capped by `McpRights` (a ceiling per area, never `pnmt:admin`). Every `User.Has(…)` in the services then sees what the token may do. **A device's principal is built the same way** (§5.6).
- **Asking again after 10 minutes:** adding or removing a passkey more than 10 minutes after sign-in asks for the password or the code (`views/account/PasskeysCard.vue:24`). Making a roadboard link does the same (§5.2).
- **`Area`** (`Auth/Rights/Rights.cs:10-15`) has 29 areas. Its doc comment still says *26 areas* (found along the way; fixed in P1).

### 2.3 The availability plan

- **Who sees it:** *Availability: View*, or being in the plan (`AvailabilityService.cs:35-43`).
- **Cells:** without *Edit*, **one's own column from today on** (`AvailabilityService.cs:89-115`, *"Your own column, from today on. Everything else needs Availability: Edit."*).
- **Notes:** one line of 1–300 characters, at most 20 a day (`AvailabilityEntities.cs:139-140`). **Written by everyone in the plan** and by *Edit*; **changed only by their author**; deleted by their author or with *Edit* (`AvailabilityService.Notes.cs:47-106`).
- **So the roadboard needs no new rule for editing:** with *Availability* capped at *View*, the service itself allows exactly *one's own column and one's own notes* (§9.3).

### 2.4 What doesn't exist

- **No PWA:** no web manifest, no service worker, no PWA tooling in `PNMTD.WebUI` (`package.json`). The admin UI isn't installable, and doesn't become so.
- **No per-device credentials** of any kind, and nothing that connects a browser without a password, a passkey or a token in the URL.
- **No status line:** board messages (`Boards/BoardMessages.cs`) are per board, with a duration of at most a day, and Cookie sends them as `CookieActionKind.BoardMessage` (`Cookie/CookieActions.cs:11`, `CookieBrain.cs:78-92`). The roadboard's status line is a new, single value with the same kinds (§8).

---

## 3. Requirements

| # | Requirement |
|---|---|
| R1 | **Its own path, `/pnmt-road/`.** Everything a connected device needs is under it, because a proxy might block `/pnmt-admin` |
| R2 | **Like a board, but configured separately,** and made for a smartphone first |
| R3 | **Elements:** the number of open errors, of warnings, Zabbix's numbers, Redmine's numbers. **No details** of errors or tickets |
| R4 | **One status line,** written by Cookie or through an admin menu, **shown only when it isn't empty** |
| R5 | **Every element can be switched on or off, and sorted** |
| R6 | **A second page with the availability plan:** visible, **only one's own column editable,** and **one's own notes added and edited.** No other edit features |
| R7 | **Whether the second page exists, and whether it can be edited,** are configurable |
| R8 | **A one-time URL connects a device** and sets what it uses from then on. **After that, `/pnmt-road` is enough;** before, `/pnmt-road/<token>` is needed |
| R9 | **Up to five devices per person** (1–20, in `.env`), each removable by hand |
| R10 | **Whether the feature is available** is configurable |
| R11 | **An installable PWA with local storage** |
| R12 | **Mobile first** |
| R13 | **Nothing that exists changes behaviour:** the admin UI, the boards, the sensor API, sign-in, the availability plan's rules (§17) |
| R14 | **Opening the link doesn't connect the device yet:** Microsoft and others call every URL, several times (§5.3) |
| R15 | **The app never hangs without a connection to PNMT;** it only shows a little bar that there is none (§10.4) |
| R16 | **A new version installs itself;** an *Update* button sits in an info and settings page, with the other general information (§10.5, §11.2) |
| R17 | **The app can be locked** with a 4-digit PIN, or the device's fingerprint (or face, or its own code) (§5.7) |
| R18 | **A device removed by its person logs out and deletes all its local data** (§5.5) |

---

## 4. Paths, hosting, and the third app

### 4.1 The path

| Path | What | Access |
|---|---|---|
| `/pnmt-road` | 301 to `/pnmt-road/` | – |
| `/pnmt-road/`, `/pnmt-road/plan`, `/pnmt-road/info`, `/pnmt-road/devices`, `/pnmt-road/pnmr_…` | **The app's `index.html`:** no data, no secret in it | Anonymous |
| `/pnmt-road/assets/…` | The bundle: hashed, immutable | Anonymous |
| `/pnmt-road/manifest.webmanifest`, `/pnmt-road/icons/…` | The PWA's manifest and icons (§10.1) | Anonymous |
| `/pnmt-road/sw.js` | The service worker, `no-cache` (§10.2) | Anonymous |
| `/pnmt-road/api/link/…`, `/pnmt-road/api/connect` | **Connecting a device** (§5.3) | The link's code, guarded |
| `/pnmt-road/api/…` (the rest) | **A device's data** (§14.2) | The device cookie (§5.4) |
| `/pnmt-road/api/**` (anything else) | ProblemDetails 404 | – |

- **`/pnmt-road/`** (decision 1): it matches `/pnmt-admin/` and `/pnmt-board/`, is plainly PNMT's, and is unlikely to collide with anything else on a proxy's host. It is typed once at most: the link brings a phone there, and the installed app starts there by itself.
- **The set-ups a proxy can have, with no change in PNMT:**

  | Set-up | The proxy passes |
  |---|---|
  | **Road only from outside** | The sensor paths as today, and `/pnmt-road/`. Not `/pnmt-admin/`, `/api/` or `/pnmt-board/` |
  | **Road and boards from outside** | Also `/pnmt-board/` |
  | **Everything** | As today |

- **Connecting a device needs the admin UI once,** in the office or over the VPN, unless devices may connect further devices (§5.3). deploy/README says so.
- **`Roadboard__Enabled`** (`true`): the operator's switch. With `false`, all of `/pnmt-road` is a bare 404, as the boards' switch does, and *Admin → Roadboard* says the setting is off. **The admin's switch** (§6, off by default) is the everyday one: off, the app shows *"The roadboard is switched off"*, and devices stay connected.

### 4.2 On the server

- **`Hosting/RoadboardHosting.cs`,** built as `BoardHosting` is: the 301, the static files with the same cache headers (and `no-cache` for `sw.js` and the manifest), the fallback `/pnmt-road/{**path:nonfile}` → `pnmt-road/index.html`, and the ProblemDetails 404 for `/pnmt-road/api/{**rest}`.
- **`UseSecurityHeaders` covers `/pnmt-road`:** the UI's CSP for the shell, with **`worker-src 'self'` and `manifest-src 'self'`** added; the API's (`no-store`) for `/pnmt-road/api`; `X-Frame-Options: DENY`; `Referrer-Policy: no-referrer`; `X-Robots-Tag: noindex, nofollow`.
- **`UseApiErrors` covers `/pnmt-road/api`.**
- **The cookie authentication of the admin UI is skipped for `/pnmt-road`** (`Program.cs:305-307` gains `RoadboardPaths.IsRoadboardPath`). So a session never counts there, is never renewed by a phone polling, and `UseSessionGates` never meets the path.
- **`RoadboardPaths`,** as `BoardPaths`.

### 4.3 The app: a third build of `PNMTD.WebUI`

```
PNMTD.WebUI/
  road/index.html            the roadboard's entry: its title, theme colour, <link rel="manifest">, <meta name="robots" content="noindex">
  road/main.ts
  road/public/               manifest.webmanifest, sw.js, icons (192, 512, maskable, apple-touch-icon)
  vite.road.config.ts        root road/, base '/pnmt-road/', outDir dist-road, the bundle check (150 kB gzipped)
  src/
    roadboard/               SHARED with the admin preview: what draws the pages
      StatusPage.vue         the elements in order
      elements/*.vue         one component per element (§7)
      StatusLine.vue
      PlanMine.vue, PlanTeam.vue, DaySheet.vue
      config.ts              the configuration's types (from schema.d.ts) and pure helpers
    road-app/                ONLY the app
      RoadApp.vue            the tab bar, the pages, Info & settings; no router library, no Pinia, no VueQuery, no PrimeVue
      client.ts              fetch to /pnmt-road/api, credentials 'same-origin', the X-Roadboard header (§5.4)
      useViewPolling.ts      polling, backoff, offline, as of (§10.4)
      storage.ts             local storage: the last view, the last plan, offlineDays, the deletion (§10.3, §5.5)
      net.ts                 every request: timeouts, what counts as no connection, the bar (§10.4)
      updates.ts             the service worker's updates, the calm moment, Update now (§10.5)
      lock/                  the lock screen, the PIN pad, WebAuthn, the local PIN hash (§5.7, §11.4)
      install.ts             the install prompt and the iOS hint (§10.1)
      connect.ts             the link page (§5.3)
    shared/                  as today: zabbix.ts, plus the availability types' colours if the admin UI keeps them in views/
```

- **One package, three builds:** `build` gains `&& vite build -c vite.road.config.ts`; the Dockerfile copies `dist-road` to `PNMTD/wwwroot/pnmt-road/`.
- **The boundary is the boards' rule, extended:** `src/roadboard/**` and `src/road-app/**` may not import the admin client, stores, router, layouts, views, `sessionHandling` or `primevue/*`. **The admin UI may import `src/roadboard/**`** for the preview, never `src/road-app/**`.
- **Plain HTML and CSS on the roadboard's own variables,** with PrimeIcons' font and the bundled Inter, as the board app.
- **Two pages need no router library:** the app switches on `location.pathname` (`/pnmt-road/`, `/pnmt-road/plan`, `/pnmt-road/info`, `/pnmt-road/devices`) with `history.pushState`, so the back gesture works.
- **Development:** `WEB=dev ./start.sh` starts a third Vite on port 5175 (`ROAD_WEB_PORT`) in the same container, proxying `/pnmt-road/api`. A service worker isn't registered in development (it would cache Vite's modules).

---

## 5. Devices: the link, the cookie, five per person, the lock

### 5.1 The flow

```
 Office (admin UI)                           Phone
 ─────────────────                           ─────
 Your account → Security
   → Roadboard devices → Connect a device
   (password or passkey if signed in > 10 min)
   → link + QR code, valid 60 min  ───────▶  opens https://pnmt.example.com/pnmt-road/pnmr_…
                                             "Connect this phone to Philipp Albrecht's roadboard?"
                                             [ Connect this device ]          ← nothing is used up before this tap
                                             → cookie set, link used, address bar back to /pnmt-road/
                                             → "Install the app" (Android) or "Share → Add to Home Screen" (iOS)
                                             later: /pnmt-road/ or the home-screen icon, nothing else
```

### 5.2 The link

- **Made by the person themselves,** on *Your account → Security → Roadboard devices* → ***Connect a device***, with *Roadboard: Use* and the roadboard switched on.
  - **More than 10 minutes after sign-in, it asks for the password or a passkey first,** as adding a passkey does. A link makes a credential that lasts for months; it deserves the same care.
  - **Not when five devices are connected:** *"You have 5 devices. Remove one to connect another."*
- **One open link per person.** Making a new one withdraws the old.
- **The code:** `pnmr_` and 32 random bytes in base64url. Stored as `CodeHash` (SHA-256) only: **it is shown once,** when made, and never again (unlike a board's URL, which is shown again). Lost before use → make a new one.
- **Valid `LinkMinutes`** (60 by default, 15 minutes to 7 days, a setting, §6). Used once.
- **Shown as:** the URL with ***Copy*** and ***Share*** (the Web Share API where there is one), a **QR code** (`QrCode.vue`) to scan with the phone's camera, and *"Valid until 15:12. Works once."*
- **The URL's base:** `Roadboard__BaseUrl`, else `PublicBaseUrl`, else the admin UI's origin. **On the road, the phone must reach that name,** so the page says which name the link uses.
- **Admins don't make links for others.** Everyone connects their own devices; an admin removes them (§5.5).

### 5.3 Connecting

- **`GET /pnmt-road/pnmr_…` is the app's shell, nothing else.** The app sees the code in its path and asks `GET /pnmt-road/api/link/{code}`:

  | Answer | The app shows |
  |---|---|
  | 200 `{ person, validUntil }` | *"Connect this device to **Philipp Albrecht**'s roadboard?"*, a name for the device (prefilled from the user agent: *iPhone · Safari*, 40 characters), and ***Connect this device*** |
  | 410 `link_used` | *"This link has been used. Make a new one under Your account → Security."* |
  | 410 `link_expired` | *"This link has expired."* The same advice |
  | 404 `link_unknown` | *"This link doesn't exist."* |
  | 403 `roadboard_off`, 403 `no_right` | *"The roadboard is switched off"*, *"You can't use the roadboard any more"* |

  **The GET changes nothing,** so a scanner or a preview, which fetches the URL, can't use the link up (see *Scanners and previews* below).
- ***Connect this device*** sends `POST /pnmt-road/api/connect { code, name }`. In one transaction:
  1. the code is open, not expired, and its person active, with *Roadboard: Use*;
  2. the person has fewer devices than the limit (a race with another link gives 409 `too_many_devices`);
  3. the device is created with a new secret; the link is marked used, with the device;
  4. the answer sets the device cookie (§5.4).

  **Then the app replaces its address with `/pnmt-road/`** (`history.replaceState`), so the code isn't in the history, a bookmark or the installed app's start.
- **A device that is already connected** and opens a link of the same person: *"This device is already connected."* and the link stays unused. Of another person: *"This device is connected to Anna Muster's roadboard. Disconnect it first?"* (§5.5).
- **Unknown codes are guarded** as board tokens are (`BoardGuard`'s pattern, its own instance): 10 unknown codes in 10 minutes block an address for 10 minutes (429). Valid links read again don't count (below).
- **iOS keeps an installed app's storage apart from Safari's.** Whether the cookie set in Safari reaches the home-screen app is checked in P0 (§21) on the iOS versions in use. **The flow works either way:**
  - **The link page offers *Copy link* before connecting,** and on iOS outside an installed app it says: *"To use it as an app: tap Share → Add to Home Screen first, open the app, and paste this link there."* The installed app, unconnected, shows ***Paste a link***.
  - **The link is used up only by *Connect*,** so copying it into the installed app first loses nothing.
- **Connecting from a connected device** (*My devices → Connect another device*, §11.3) **is a setting, off by default** (§6): it lets someone on the road set up a new phone without the admin UI, but a stolen phone could then connect more. With it on, the link says which device made it, and removing a device also removes the devices it connected (§5.5).

#### Scanners and previews: opening the link never connects anything (R14)

**Links are opened by machines before a person sees them,** often several times: **Microsoft Defender's Safe Links** (in Outlook and Teams, when the mail arrives and again at each click, from Microsoft's addresses, sometimes in a full browser that runs the page's script), mail gateways (Proofpoint, Mimecast and the like), messengers' previews (Teams, Slack, WhatsApp, Signal, iMessage, Threema), and browsers that prefetch. **None of them may connect a device or use the link up.**

| Rule | How |
|---|---|
| **No GET changes anything** | `GET /pnmt-road/pnmr_…` is the static shell. `GET /pnmt-road/api/link/{code}` only reads. `HEAD` and `OPTIONS` likewise. **Nothing is written,** not even *opened at*: fifty scanner calls leave the link as untouched as none |
| **Connecting is a POST that only a person's tap sends** | `POST /pnmt-road/api/connect`, sent **only from the click handler of *Connect this device*.** Never on load, never on a timer, never after a redirect, never because the device looks familiar. A scanner that runs the script sees the question and stops: scanners don't press buttons on pages they check |
| **The POST is one no link checker sends** | `X-Roadboard: 1` and a JSON body; a plain fetch of a URL has neither. Without them: 403 `csrf`, and the link stays open |
| **Reading a valid link costs nothing** | It doesn't count towards the guard's unknown codes, so a scanner checking a valid link many times blocks no one. Only unknown codes count |
| **Reads aren't audited** | A scanner re-checking a used link at click time is normal. **Only a *Connect* with a used or expired link** is audited (at most once an hour per link): that is a second device trying, which may mean the link was passed on |
| **The question names the person** | So someone who got another person's link sees whose it is, and doesn't tap |

- **Tested** (§18): a valid link fetched twenty times by GET and HEAD, shell and API, from several addresses, then connected by the POST: it works, and is used up only then.
- **P0 checks the real ones** (§21): a link mailed through Exchange Online with Safe Links and posted in Teams is still open after delivery, preview and click, and connects with the tap.

### 5.4 The device cookie, and each request

- **The cookie:** `pnmt_road`, value `pnmrd_` and 32 random bytes in base64url. **`HttpOnly`**, **`Secure`** (except on `http://localhost` in development), **`SameSite=Strict`**, **`Path=/pnmt-road`**, `Max-Age` 400 days.
  - **Renewed once a day** while the device is used (a new `Set-Cookie` with the same value), so a device in use never reaches the browsers' cap of 400 days.
  - **The secret is stored as `SecretHash`** (SHA-256, unique). Never shown, never kept in clear.
  - **Why a cookie and not local storage** (decision 8): `HttpOnly` keeps the secret out of reach of any script, including an injected one; the browser sends it by itself; and Safari's seven-day clean-up of script-written storage doesn't apply to it. **Local storage holds only data** (§10.3).
  - **`SameSite=Strict` is fine:** the app's own requests are same-origin, and opening the installed app or typing `/pnmt-road/` is a navigation of its own.
- **`RoadboardAccess.CheckAsync`,** for every `/pnmt-road/api` request but the link's two, in this order:

  | Step | Check | Answer when it fails |
  |---|---|---|
  | 1 | **The roadboard is on** (operator's and admin's switch) | 404 bare (operator), 403 `roadboard_off` |
  | 2 | **Within the budget:** `Roadboard__RequestsPerMinute` (60) per device, and per address for requests without a known device | 429 |
  | 3 | **The cookie names a device** (by hash, cached 30 s; removal clears the cache) | 401 `device_unknown`: the app logs out and deletes all its local data (§5.5) |
  | 4 | **Its person is active,** not locked | 401 `device_unknown` (the device is removed, §5.5) |
  | 5 | **Its person holds *Roadboard: Use*** | 403 `no_right`: *"You can't use the roadboard any more. Ask an admin."* The device stays, so giving the right back restores it |
  | 6 | **The lock** (§5.7): with a lock set, a valid unlock cookie; with the lock required and none set, nothing but setting one | 423 `device_locked`: the app shows the lock screen. 403 `lock_required`: the app asks for a PIN |
  | 7 | **For writes:** `X-Roadboard: 1`, `Content-Type: application/json`, and `Origin`, when sent, is PNMT's own | 403 `csrf` |

- **Step 7 is the protection against cross-site requests:** a custom header can't be sent cross-origin without a CORS preflight, which PNMT never grants; `SameSite=Strict` is the second lock. No antiforgery token is needed.
- **`LastSeenAt`, `LastSeenAddress` and `LastSeenAgent`** (200 characters) are written at most once a minute per device.

### 5.5 Five per person, and removing them: the phone logs out and deletes everything

- **`Roadboard__MaxDevices`** in `.env`: 5 by default, 1 to 20 (decision 7). *Admin → Roadboard → Settings* shows it, read-only. Lowering it removes nothing: a person above it can't connect more until below.
- **Removed:**

  | By | Where | Audit says |
  |---|---|---|
  | **The person** | *Your account → Security → Roadboard devices*, or *My devices* on any of their connected devices, including ***Disconnect this device*** | *removed by its owner* |
  | **An admin** (*Roadboard: Manage*) | *Admin → Roadboard → Devices* | *removed by Anna Admin* |
  | **PNMT** | Unused for `UnusedDays` (90 by default, 7–365), by a daily task | *unused for 90 days* |
  | **PNMT** | The person deactivated, locked or deleted; an admin's password reset for them | *its person was deactivated* … |
  | **PNMT** | A device removed that connected others (§5.3): those too | *connected by a removed device* |
  | **PNMT** | Ten wrong PINs in a row (§5.7) | *ten wrong PINs* |

- **Not removed by** the person changing their own password, or adding or removing a passkey. Those end the *sessions* (`PasskeysCard.vue`), and the person would otherwise have to reconnect every phone after each. The confirmation on those pages adds: *"Your 2 roadboard devices stay connected. Remove them under Roadboard devices."* (Decision 9.)
- **Removal takes effect at once on the server:** the cache is cleared, and the device's cookie names nothing any more.

#### What the phone does (R18)

- **At its next contact with PNMT,** the answer is PNMT's 401 `device_unknown`. **The app logs out and deletes all its local data:**
  - every `pnmt.road.*` key in local storage: the numbers, the plan, the lock (its PIN hash and the biometric credential's id), the preferences;
  - its data in the service worker's caches, if any ever gets there (the shell's cache stays: it holds no data, and shows the unconnected page);
  - **the cookies:** PNMT's answer expires `pnmt_road` and `pnmt_road_unlock` (`Set-Cookie … Max-Age=0`, `Path=/pnmt-road`).

  Then it shows the unconnected page (§11.5). Nothing of before is left, and nothing asks.
- ***Disconnect this device*** **on the phone itself** (in *Info & settings*, or on the lock screen) does the same at once: the server removes the device and expires the cookies. **Without a connection,** the app deletes its data at once and keeps only a note, `pnmt.road.pending`, to send the removal at its next connection; the cookie, which script can't delete, then names a device without data, and goes with that request.
- **Only PNMT's own `device_unknown` does this,** never a proxy's 401, a timeout or an error page (§10.4): a phone isn't wiped because a hotel's Wi-Fi answered.
- **A phone removed while it is offline** keeps its last data until it next reaches PNMT, **behind its lock when it has one** (§5.7), and **at most `offlineDays`** (30): older data is deleted when the app opens (§10.3).
- **Not with `Clear-Site-Data`:** that header clears everything of the host name, the admin UI's and the boards' data with it. The app deletes exactly its own.
- **Renaming** a device: on both lists, 1–40 characters.

### 5.6 What a device may do: a capped principal

- **`RoadboardPrincipal.Create(device, user, rights)`,** as `McpPrincipal`: the person's id, name and display name, the device's id, and **the person's rights capped by `RoadboardRights.Ceiling`:**

  | Area | At most |
  |---|---|
  | Monitoring | View |
  | Zabbix | View |
  | Redmine | View |
  | Availability | View |
  | Roadboard | Use |

  **Never `pnmt:admin`; an admin counts as every area's highest level, then capped,** as for MCP.
- **So every service called by the roadboard's endpoints sees exactly what a device may do.** With *Availability* at *View*, `SaveCellsAsync` allows only one's own column from today on, and the notes only one's own (§2.3). **The roadboard's endpoints add their own checks on top** (§9.3), so that the rule doesn't hang on the cap alone.
- **The audit's actor** is the person, with `ActorRef` `road:{deviceId}` and the device's name in the detail: *"Availability: 3 cell(s) of PA, 22.12.2026 to 24.12.2026 (roadboard, iPhone · Safari)"*.

### 5.7 The app lock: a 4-digit PIN, or the device's fingerprint (R17)

- **Per device, set on the phone,** in *Info & settings → App lock*:

  | Choice | Unlocks with |
  |---|---|
  | **Off** | Nothing |
  | **PIN** | **4 digits** |
  | **PIN and biometrics** | **What the device offers through its own screen lock:** fingerprint, face (Face ID, Touch ID, Android's fingerprint or face unlock, Windows Hello), or the device's own code. The PIN stays as the fallback when the sensor fails |

- **The admin can require it:** `lock` in the configuration, ***optional*** (the default) or ***required*** (§6). Required: a device without a lock gets 403 `lock_required` on every data request, and the app asks for a PIN right after connecting, before it shows anything.
- **The PIN:** exactly 4 digits, typed twice when set, on the app's own keypad (§11.4). **The 20 most common** (0000, 1111, 1234, 1212, 4321, 2580, …) **are refused.**
- **Biometrics through WebAuthn:** a credential made for this device on its platform authenticator, with user verification required. **The phone checks the finger or the face; PNMT never sees either.** The credential's public key is kept with the device (§13.1). **It is not a passkey:** it can't sign in to the admin UI, isn't listed under *Passkeys*, and goes when the device goes. The verification is `Auth/Passkeys/WebAuthn.cs`, reused.
- **When the app locks:** when it starts, and when it comes back after more than ***Lock after*** in the background: immediately, 1, **5** (default), 15 or 60 minutes, set on the phone. **The page is covered as soon as the app goes to the background,** so the app switcher's picture shows the lock screen where the platform takes it after that (best effort; P0 looks at iOS and Android).
- **Enforced by PNMT as well as by the app:**
  - **Unlocking sends the proof to PNMT:** the PIN, or the biometric assertion over a challenge from PNMT. PNMT checks it against the device's own record (the PIN as a password hash, `PasswordHasher`; the credential's public key and counter) and sets **`pnmt_road_unlock`**: random, `HttpOnly`, `SameSite=Strict`, `Path=/pnmt-road`, its hash kept with the device.
  - **It slides with each request and ends *Lock after* minutes after the last one.** The app polls while in front, so the server's lock follows the app's: away for longer, both are locked.
  - **Data and writes without it answer 423 `device_locked`** (§5.4). A copied device cookie alone reads nothing from a locked device.
- **Without a connection, the lock works too** (§10.4):
  - **the PIN** is checked against a local PBKDF2 hash (SHA-256, 600,000 iterations, a random salt), set together with the server's;
  - **biometrics** sign a challenge PNMT handed out in advance: one use, valid 24 hours, renewed with each view;
  - **when the connection comes back,** the app sends that proof (the PIN is held in memory only until then; the signed challenge as it is) and gets the unlock cookie without asking again.
- **Wrong PINs:** after 5, a wait of 30 s, doubling with each further one; **after 10 in a row, the app logs out and deletes all its local data** (§5.5), and PNMT removes the device. **PNMT counts too,** so guessing against the API counts the same. A correct PIN resets the count. Audited.
- **Forgot the PIN:** ***Disconnect this device*** on the lock screen (the same wipe), and connect again with a new link. Nobody can reset a PIN from afar; an admin can only remove the device.
- **Changing it, or switching it off,** needs the current PIN. Switching off is refused while the admin requires a lock.
- **What it protects against:** someone holding the phone while it is unlocked: a colleague, a child, a thief who took it open. **What not:** someone with developer tools on an unlocked phone could try the 10,000 PINs against the local hash in seconds and read the stored numbers; PNMT's data stays locked to them, and removing the device ends it. The documentation says so plainly.

---

## 6. The configuration

**One configuration for the whole PNMT,** a JSON document in `roadboard_config`, validated on save, with a revision for edit conflicts, as a board's layout:

```jsonc
{
  "schemaVersion": 1,
  "enabled": false,                       // the admin's switch (R10); off for a new install and after the upgrade
  "refreshSeconds": 60,                   // 30–600
  "linkMinutes": 60,                      // 15–10080
  "unusedDays": 90,                       // 7–365
  "devicesConnectDevices": false,         // §5.3
  "lock": "optional",                     // optional | required (§5.7)
  "offlineDays": 30,                      // 1–90: local data older than this is deleted (§10.3)
  "look": { "people": "names" },          // names | initials, for on duty and the plan
  "status": {
    "elements": [                         // the order is the page's order (R5)
      { "id": "s1", "type": "statusLine", "enabled": true },
      { "id": "e1", "type": "errors",     "enabled": true,  "title": null, "settings": { "importance": "Low", "count": "sensors" } },
      { "id": "w1", "type": "warnings",   "enabled": true,  "title": null, "settings": { "importance": "Low", "count": "sensors" } },
      { "id": "z1", "type": "zabbix",     "enabled": true,  "title": null, "settings": { "minSeverity": 2, "hostGroups": [], "suppressed": false, "acknowledged": true } },
      { "id": "r1", "type": "redmine",    "enabled": true,  "title": null, "settings": { "project": null, "tiles": ["open", "urgent", "unassigned", "overdue", "receivedToday", "solvedToday"] } },
      { "id": "d1", "type": "onDuty",     "enabled": false },
      { "id": "u1", "type": "uplink",     "enabled": false }
    ]
  },
  "plan": { "enabled": true, "edit": true, "daysBack": 7, "daysAhead": 60 }   // R7
}
```

- **Every element type appears once.** A new install and the upgrade get the list above; a later version adds new types at the end, switched off.
- **Sorting** is the order of the list; **switching** is `enabled`. Nothing else to configure for R5.
- **`title`:** null for the type's own (*Errors*, *Warnings*, *Zabbix*, *Redmine*), at most 40 characters.
- **Validated by `RoadboardConfig.Validate`:** 400 with the field's path, as `BoardLayout.Validate`.
- **One configuration, not one per person** (§22, 2): the roadboard is a shared overview, like a board, and the admin decides what goes on the road. A person's own order is in §20.

---

## 7. Page 1: Status

### 7.1 The elements

| Type | Shows | Settings | Shown to a person with | Source |
|---|---|---|---|---|
| `statusLine` | **The status line** (§8), with its kind's colour and symbol, who set it and since when. **Nothing at all when it is empty** (R4) | – | *Roadboard: Use* | `roadboard_status` |
| `errors` | **The number of failing sensors,** large; red from 1, green *0* with *✓ Nothing failing*. Below, small: *3 hosts* | Minimum importance; count sensors or hosts | *Monitoring: View* | The monitoring snapshot, as `BoardData` |
| `warnings` | **The number of sensors in warning,** large; yellow from 1 | Minimum importance; sensors or hosts | *Monitoring: View* | As above |
| `zabbix` | **The open problems:** the total, large, coloured by the worst severity, and **one small number per severity** from the minimum | Minimum severity (Average), host groups, suppressed (off), acknowledged (counted) | *Zabbix: View*, and Zabbix configured | `ZabbixSnapshot`, as the board's `zabbixCount` |
| `redmine` | **Tiles with numbers:** Open, Urgent, Unassigned, Overdue, Received today, Solved today, in the chosen order; *yesterday: 17* under the two *today* tiles | The tiles and their order, a project (or all) | *Redmine: View*, and Redmine configured | The overview snapshot, as the board's `redmineOverview` |
| `onDuty` *(proposed, off)* | **Who is responsible today,** and the fallback, by name or initials | – | *Availability: View* or in the plan | `PlanSnapshot.ResponsibleOn`, as the board's |
| `uplink` *(proposed, off)* | **The uplink:** up or down, since | – | *Monitoring: View* | The uplink's state |
| `problems` *(fifth review, off)* | **The hosts with errors,** as the dashboard lists them: each host, its failing (●, red) and warning (▲, yellow) sensors, since when; across the whole width | Warnings too (on); the sensors' messages (off, cut at 300 characters); at most *n* hosts (10, 1–50) | *Monitoring: View* | The dashboard's snapshot (`DashboardCache`) |
| `cookie` *(fifth review, off)* | **Cookie's and Seraph's summary line,** as on the dashboard: what each says, then the overall state with its reason; across the whole width | – | Everyone, as the dashboard's Cookie card; left out while Cookie is off | `CookieService.StatusAsync`, per person (it says less to whom can't see a case) |
| `text` *(fifth review, up to five)* | **A text in Markdown,** written with the knowledge base's editor, rendered by the boards' renderer (sanitised Vue nodes, never HTML); across the whole width, a heading only when it has a title; an empty text isn't shown | The text (8,000 characters), no uploads | Everyone | The configuration |

- **Numbers, never details** (R3): no sensor or host names, no problem texts, no ticket numbers or subjects, and **nothing to tap through to.** An element is a number, a colour, a word. **The exceptions are asked for** (fifth review): *Hosts with errors* names hosts and sensors (their messages only when switched on), *Cookie and Seraph* quotes them, and a text says what the admin wrote; each is off until an admin switches it on.
- **An element the person lacks the right for isn't shown to them,** and the page doesn't say it exists (§22, 3). With every element hidden: *"Nothing to show for you here. Ask an admin."*
- **A source that can't be read** (Redmine or Zabbix unreachable or stale) shows the last number dimmed, with *"Zabbix can't be reached since 14:01"*, as on boards. **A source not configured** leaves the element out.
- **Colours always come with a word or a symbol** (● ▲ ■ ✓), never alone.

### 7.2 On the server

- **`RoadboardData`** builds a `RoadView` from the configuration and the person's capped rights. **It reads the boards' sources**: the counting moves out of `BoardData` into shared helpers (`Boards/Sources/…`) where it isn't already, so a board and the roadboard count the same thing the same way, and a test says so.
- **The element data are cached for 10 s, once for everybody;** only the cut by rights is per request. Fifty phones cost one build.
- **A device polling counts as a Redmine watcher,** as a board does: the overview refreshes every `RefreshSeconds` while a roadboard with a Redmine element is open. One refresh a minute per project, however many phones.

### 7.3 On the phone

```
┌──────────────────────────────┐
│ PNMT              14:03  ⓘ   │  the name of PNMT (PublicName), the time of the data, Info & settings
├──────────────────────────────┤
│ ▲ Mail server down at the    │  status line: only when set
│   main site, we're on it     │
│   Cookie · since 14:10       │
├──────────────────────────────┤
│  ERRORS            WARNINGS  │
│    3                  7      │  two halves of one row when both are on and next to each other
│  ● 2 hosts         ▲ 4 hosts │
├──────────────────────────────┤
│ ZABBIX                  12   │
│ Disaster 0 · High 2 ·        │
│ Average 10                   │
├──────────────────────────────┤
│ REDMINE                      │
│  Open 84    Urgent 3         │
│  Unassigned 5  Overdue 2     │
│  Today in 14   solved 9      │
│  (yest. 17)    (yest. 11)    │
├──────────────────────────────┤
│   ● Status      ▦ Plan       │  tab bar (Plan only when the page is on)
└──────────────────────────────┘
```

- **`errors` and `warnings` share a row** when they are next to each other in the order; otherwise each takes the width.
- **Pull to refresh,** and a refresh when the app comes back to the front.
- **The page's title and the app's name in the task switcher** carry the worst colour: *🔴 PNMT*.

---

## 8. The status line

### 8.1 What it is

- **One value for the whole roadboard,** in `roadboard_status`:
  - **text:** 1–300 characters, one paragraph, plain text (links are not made clickable);
  - **kind:** *information*, *warning*, *alert*, *maintenance*, *all clear*: the board messages' kinds (`BoardMessageKind`), with their colours and symbols;
  - **until:** optional. After it, the line is empty again by itself;
  - **set by:** a person or Cookie, and when.
- **Shown only when it has text and hasn't ended** (R4). An empty status line leaves no gap.
- **Its place on the page** is its place in the element list, at the top by default.
- **Not on the boards:** boards have their messages. §20 lists sending the same text to both.

### 8.2 Set by a person: *Admin → Roadboard → Status line*

- **With *Roadboard: Message*.** The tab shows the line as the phone does, with the kind's colour, and:
  - ***Set***: text, kind, *until* (none, 1 h, 4 h, end of day, a date and time); ***Clear***.
  - **The last 20 changes**, from the audit log: who, when, the text.
- **"Admin menu, only shown when not empty"** (R4) is read as: the **line** shows on the phones only when set. The **tab** is always there for those with the right, so a line can be set.
- **A person's line replaces any line,** Cookie's included.

### 8.3 Set by Cookie: the action *Road status*

The same shape as Cookie's board message (docs/board-messages-plan.md §8):

- **The gates:** a new `CookieActionKind.RoadStatus` (channel `road-status`). **Cookie's group needs *Roadboard: Message*** (*Admin → Cookie → Rights*). **The level:** *Propose* by default, minimum confidence 0.7. Without the right, or with the roadboard off, the Actions tab shows it as unavailable, with the reason.
- **The brief** tells Cookie the current line (its text, kind, who set it, until) when the action is available.
- **The instructions:** the status line is for **what colleagues on the road should know now:** an outage or incident that affects many, a maintenance as it starts, the all-clear. **Never a single sensor's routine failure. No people's names, customers, addresses or credentials:** it is read on phones in trains.
- **Cookie never replaces a person's line** that hasn't ended. The executor refuses: *"A person's status line is up; Cookie doesn't replace it."* **Cookie may clear or replace its own,** and an *all clear* from the case that set it replaces it, with *until* in one hour.
- **Cookie's lines end by themselves:** *until* is required, 4 h by default, 24 h at most (a setting next to the level).
- **Limits** (`OutputLimits`, ceilings in `.env`): `RoadStatusPerDay` 10 (ceiling 50).
- **In *Auto*, Seraph reviews** every line, with *"read by everyone connected to the roadboard, on their phones"* as its reach, and rejects names, customers, addresses and anything not for now.
- **In *Propose*,** it waits in the decisions inbox at most 60 minutes, for admins.
- **In the lounge:** a tool `set_road_status`, offered to a voice only when the person it answers holds *Roadboard: Message*, the level isn't *Off*, and the roadboard is on. Through the executor, as `send_board_message`.
- **Written:** the line with `Source = Cookie`, the decision and the case; the decision log; the audit log with Cookie as the actor and, when approved, the person who approved.
- **Logic** (docs/logic-plan.md) **doesn't set it in this plan** (§20).

### 8.4 A message to a board, from the phone (fifth review)

- **Allowed by the admin** on *Admin → Roadboard → Settings → Board messages from the roadboard*: on or off (off by default), **which
  boards** (at least one when on), **which kinds** (Information, Warning, Maintenance and All clear by default; Alert only when ticked),
  and **how long at most** (15 minutes by default, 1 up to `Boards__MessageMaxMinutes`).
- **Who:** a person holding *Boards: Message*; the device's cap (§5.6) lets *Boards: Message* through and nothing above it. Of the boards
  chosen, those switched on and showing messages are offered; with none left, the button isn't there.
- **On the phone:** *✉ Message to a board* under the status page opens `/pnmt-road/message`: the boards as big toggles (one board is
  ticked already), the kind, a title (100 characters), a text (1,000, optional), *shown for* as buttons up to the maximum, and *Send*.
  Below, **one's own open messages,** each with *Withdraw*. Sending needs a connection; nothing is queued, so a message can't arrive an
  hour late.
- **On the server:** the board messages' own service (`BoardMessageService.SendAsync`), so its rules hold as from the admin UI (ten open,
  a title on one line, the per-minute limit); the sender is the person, *via* the device in the audit (`BoardMessageSent`,
  `BoardMessageWithdrawn`). Only one's own open messages are listed and withdrawn.

---

## 9. Page 2: Plan

### 9.1 Who sees it, who edits

| Setting | Off | On |
|---|---|---|
| `plan.enabled` | No *Plan* tab; `/pnmt-road/plan` shows *Status*; the plan's API answers 404 | The tab, for whoever may see the plan: *Availability: View* or in the plan (§2.3). Others don't get the tab |
| `plan.edit` | The plan is read-only for everyone on the road | **One's own column from today on, and one's own notes** (add, change, delete), for everyone in the plan |
| `plan.team` (on by default; added in 1.40.2) | *Team* shows one's own column only: the server sends no one else's cells. The people stay in the answer, because the responsible, the fallback and the notes name them anyway | *Team* shows everyone in the plan, one's own column first |

- **Nothing else is editable on the phone,** whatever the person's rights in the admin UI (R6): not other columns, not the past, not the responsible, the fallback or the comments, no *Fill*.
- **`plan.edit` is one switch for cells and notes,** as asked ("if the user can edit it too"). Decision 4.

### 9.2 On the phone: *Mine* and *Team*

A plan is a grid of people × days; a phone is narrow. **Two views,** a segmented control at the top:

```
 Mine                              Team
┌──────────────────────────────┐  ┌──────────────────────────────┐
│ [ Mine | Team ]   Today ↓    │  │ [ Mine | Team ]   Today ↓    │
├──────────────────────────────┤  ├────────┬───┬───┬───┬───┬───┬─┤
│ Mon 14.12.  ● Office      ›  │  │        │PA │AM │JK │LS │RB │…│  own column first, highlighted;
│   R: AM  · 1 note            │  ├────────┼───┼───┼───┼───┼───┼─┤  the rest scroll sideways
│ Tue 15.12.  ● Home        ›  │  │Mo 14.12│ O │ O │ H │ – │ V │ │
│ Wed 16.12.  ○ (not set)   ›  │  │Tu 15.12│ H │ O │ O │ O │ V │ │  date column sticky,
│ Thu 17.12.  ● Holiday     ›  │  │We 16.12│ · │ O │ O │ O │ V │ │  codes in the types' colours
│ Fri 18.12.  ● Holiday     ›  │  │Th 17.12│ V │ – │ O │ H │ O │ │
│ Sat 19.12.  closed           │  │Sa 19.12│ closed            │ │
│ …                            │  │…                             │
├──────────────────────────────┤  ├──────────────────────────────┤
│   ● Status      ▦ Plan       │  │   ● Status      ▦ Plan       │
└──────────────────────────────┘  └──────────────────────────────┘
```

- ***Mine*** is the default when the person is in the plan: **one row per day,** their type with its colour and name, the responsible's code, and the number of notes. Days that aren't filled yet and should be (`missing`) are marked ○.
- ***Team*** is the grid, **read-only**: codes as in the admin UI, a sticky date column, own column first. Tapping a cell opens the day (§9.3).
  **Since 1.40.2, *Team* is the admin's plan table:**
  - the day, the date (with the hours or the holiday), **one's own column**, the responsible, the fallback, the comment, the
    newest note (with *+n* for more), the count columns with their bars and minimums, then everyone else in the plan's order;
  - the day, the date and one's own column **stay in place** while the rest scrolls sideways. The widths are fixed (`table-layout:
    fixed`), so the sticky columns can't drift;
  - **the warnings are the admin plan's:** an empty cell from today on, a responsible who is missing or doesn't work that day, a
    fallback who doesn't work, a count below its minimum;
  - **`plan.team` off** leaves one's own column and the day's columns. The server, not the page, holds back everyone else's cells
    (§9.1).
  - **Since 1.40.3 the plan fills the screen** and the table scrolls inside its box, both ways. The header row stays on top, and
    the day, the date and one's own column stay on the left, in *Mine* and in *Team*. The page itself no longer scrolls, so a
    header that is sticky inside a sideways-scrolling box no longer scrolls away with the page.
- **The range:** `daysBack` before today to `daysAhead` after (7 and 60), with *Earlier* and *Later* at the ends, at most 62 days a request. **Today** is marked, and *Today ↓* scrolls to it.
- **Holidays and closed days** as the admin UI shows them; the day's hours in the day sheet.
- **People's names** follow `look.people` (names or initials); codes are always shown.

### 9.3 A day, and editing

Tapping a day opens **a bottom sheet:**

```
┌──────────────────────────────┐
│ Thursday 17.12.2026     ✕    │
│ 08:00–17:00                  │
│ Responsible: Anna Muster     │
│ Fallback: Jan Keller         │
├──────────────────────────────┤
│ Me                           │  only with plan.edit, today or later, and in the plan
│ [Office] [Home] [Holiday]    │
│ [Sick]   [Away] [ – clear ]  │  the active types, as large buttons
│ [ Several days… ]            │
├──────────────────────────────┤
│ Notes                        │
│ AM: Dentist until 10:00      │
│ PA: Train delayed      ✎ 🗑  │  own notes: change, delete
│ [ + Add a note ]             │
└──────────────────────────────┘
```

- **A tap on a type saves** at once (`PUT /pnmt-road/api/plan/cells`), with an undo for 5 seconds. ***Several days…*** sets one type from one date to another (at most 62 days), for a holiday.
- **Notes:** one line, 1–300 characters, at most 20 a day, as in the admin UI. **One's own can be changed and deleted;** others' are read only.
- **The server's checks, on top of the capped principal** (§5.6): the device's own person only (the request carries no user id), dates from today on, `plan.enabled` and `plan.edit` on, the person in the plan, types that exist and aren't retired. The same errors as the admin UI's, in the sheet.
- **Offline** (§10.4): the sheet shows the day from local storage and *"Offline: changes need a connection."* No edits are queued (§20).
- **Conflicts:** a cell changed in the admin UI at the same time: the last write wins, as in the admin UI today. The plan reloads after each save.

### 9.4 On the server

- **`RoadboardPlan`** calls `AvailabilityService` with the device's principal: `PlanAsync`, `SaveCellsAsync` (with the user id set to the device's person), `AddNoteAsync`, `ChangeNoteAsync`, `DeleteNoteAsync`. **No rule is duplicated.**
- **The answer is shaped for the phone:** people (id, name per `look.people`, code, colour, *me*), active types, days (date, weekday, closed, holiday, hours, responsible's and fallback's ids, cells, notes, *missing* for one's own). **Not** the count columns, the settings, the day comments' editors or anything of *Fill*. **The day's comment** is shown read-only (it is part of the plan everyone in it sees).

---

## 10. The PWA

### 10.1 Installable

- **`manifest.webmanifest`:** `id` and `start_url` `/pnmt-road/`, `scope` `/pnmt-road/`, `display: standalone`, `orientation: portrait` (rotation still works), `name` *PNMT Roadboard*, `short_name` *Roadboard*, `theme_color` PNMT's blue, `background_color` per light and dark, icons 192 and 512 px plus a maskable one, from `docs/logos`. **The name can carry PNMT's `PublicName`** when set (*Roadboard · Muster AG*); the manifest is then served by the server rather than as a static file.
- **iOS:** `apple-touch-icon`, `apple-mobile-web-app-capable`, a status bar style, and the safe areas (`viewport-fit=cover`, `env(safe-area-inset-*)`).
- **Install:** on Android and desktop Chromium, the app catches `beforeinstallprompt` and shows ***Install the app*** once after connecting, and in *Info & settings*. **On iOS**, where there is no prompt, it shows *"Share → Add to Home Screen"* with a picture, once, outside the installed app.
- **HTTPS is required** for service workers, installing and biometrics (localhost excepted). deploy/README says so; PNMT behind a proxy already has it.

### 10.2 The service worker

- **Hand-written, `sw.js`, about 120 lines,** no Workbox or `vite-plugin-pwa`: one file is easier to read than a dependency to vet (GuardDog, see 1.38.3).
- **Precaches the shell:** `index.html`, the hashed assets of the build (a list the build writes into `sw.js`), the icons and the fonts, in a cache named by the version (`pnmt-road-shell-1.40.0`).
- **Cache first for everything of the shell, `index.html` included.** The app starts from the cache, **without waiting for the network,** and a new version comes through the update (§10.5), never through a request at start. This is what makes the start independent of the connection (§10.4).
- **Never touches `/pnmt-road/api`:** requests there go straight to the network. What the phone keeps of the data is the app's business, in local storage (§10.3), so wiping it is certain.
- **Scope `/pnmt-road/`:** it never sees the admin UI or the boards.

### 10.3 Local storage

| Key | What | When it is written |
|---|---|---|
| `pnmt.road.view` | The last `RoadView` (the page's elements, the status line, the numbers) and when it was fetched | After each good poll |
| `pnmt.road.plan` | The last plan window and when | After each load of *Plan* |
| `pnmt.road.prefs` | The last page, *Mine* or *Team*, the install hint shown, *Lock after* | On change |
| `pnmt.road.lock` | The lock's kind, the PIN's PBKDF2 hash and salt, the biometric credential's id, the challenge for offline unlocking, the count of wrong PINs (§5.7) | When the lock is set or used |
| `pnmt.road.pending` | *Disconnect* waiting for a connection (§5.5) | On an offline disconnect |

- **Opened, the app draws from local storage at once** (behind the lock, when there is one), and polls; the header says *as of 14:03* until the answer arrives.
- **Never the secret:** it is in the `HttpOnly` cookie only (§5.4).
- **Old data goes:** data older than `offlineDays` (30, a setting from 1 to 90, §6; decision 16) is deleted when the app opens, so a phone that hasn't reached PNMT for a month shows nothing old.
- **Deleted entirely** when the device is removed or disconnected, when the PIN is wrong ten times, and when the person behind the device changes (§5.5).
- **Small:** a view is a few kB, a plan of 62 days about 50 kB. Local storage, not IndexedDB, keeps the code simple; the 5 MB limit is far away.

### 10.4 Never hang: no connection is a bar, not a wait

**The app must never hang when PNMT can't be reached** (R15): not at start, not while polling, not while saving, not behind a proxy that holds a request open. **Without a connection it shows what it has, and a little bar.**

```
┌──────────────────────────────┐
│ PNMT              14:03  ⓘ   │
│ ⚠ No connection · data 14:03 │  the bar: 28 px, under the header; tap to try now
├──────────────────────────────┤
│  ERRORS            WARNINGS  │  the last numbers, slightly dimmed
│    3                  7      │
```

| Rule | How |
|---|---|
| **The start never waits** | The shell comes from the service worker's cache (§10.2), the data from local storage (§10.3). The first paint needs no request |
| **Every request has a timeout** | **8 s for reads, 15 s for writes,** by `AbortController`. A request that hangs (a proxy that accepts and never answers, a captive portal, a dead mobile network) ends as *no connection* |
| **Nothing blocks the page** | No full-screen spinner, no modal *Loading*. Requests run beside the page; a button shows its own progress. Tabs, scrolling, the day sheet, *Info & settings* and the lock always respond |
| **No connection is a bar** | ***No connection · data 14:03***, in the theme's warning colour, under the header. **Tapping it tries at once.** It goes away by itself with the first good answer |
| **What counts as no connection** | A network error, a timeout, `navigator.onLine` false, 502, 503, 504, and **anything that isn't PNMT's own JSON**: a proxy's error page, a login page of a portal, HTML from a hotel's Wi-Fi |
| **What doesn't** | Only PNMT's own ProblemDetails with `code: device_unknown` disconnects the device (§5.5), and only `device_locked` locks it (§5.7). **A 401 or 403 from anything else is *no connection*:** a proxy in the way never logs a phone out |
| **Trying again** | After 5, 10, 20, 40, then every 60 s; **at once** on the `online` event, when the app comes to the front, and on pull-to-refresh |
| **Old numbers aren't green** | After three intervals without an answer, the numbers dim and the worst colour in the title turns grey: **the roadboard never shows green on old data** (the boards' rule) |
| **Writes without a connection** | The day sheet's buttons say *Needs a connection* and are disabled while the bar shows. A write that times out says ***Not saved: no connection*** and leaves the day as it was. Nothing pretends to be saved |
| **The lock works offline** | §5.7 |
| **Updates never block** | §10.5 |
| **The very first start without a connection** | After connecting there is always a connection; if the installed app then starts offline with nothing stored, it shows the page's frame, the bar, and *"No data yet"* |

- **Polling:** `GET /pnmt-road/api/view` every `refreshSeconds` (60) **while the app is in front;** at once when it comes back; on pull-to-refresh. **No polling in the background:** a phone's battery and data plan matter.
- **Times in PNMT's time zone,** with the zone named when the phone's differs (*14:03 Zurich*): on the road abroad, the phone's zone isn't PNMT's.
- **Tested with a route that never answers** (§18): the page stays usable, and the bar shows within the timeout.

### 10.5 Updates: automatic, and a button

- **Automatic** (R16): the app asks the service worker to look for a new version (`registration.update()`):
  - when it starts and when it comes to the front;
  - every 30 minutes while in front;
  - **at once when the view's `appVersion` differs from the app's** (PNMT was updated).
- **A new version downloads in the background** into a new cache, while the old one keeps running. A failed download (no connection) keeps the old version and tries again later. **Nothing waits for it.**
- **It takes over at a calm moment, by itself:** when the app starts or comes to the front, **unless** a sheet or dialog is open, a save is running, or the lock screen is being typed into. Then the new service worker takes over (`skipWaiting`), the page reloads, the data comes from local storage, and a short note says ***Updated to 1.40.1***. The lock isn't asked again for a reload within its *Lock after*.
- **The button** in *Info & settings → Version* (§11.2):

  | State | Shown |
  |---|---|
  | Up to date | *Roadboard 1.40.0 · PNMT 1.40.0 · Up to date* and ***Check for updates*** |
  | Checking | *Checking…* (the button stays usable; at most 8 s) |
  | Ready | ***Update now (1.40.1)***: takes over and reloads at once |
  | No connection | *Can't check without a connection* |

- **An old app and a newer PNMT:** the app ignores fields and element types it doesn't know. When PNMT changes the view in a way an old app can't read, it answers 409 `app_too_old`, and the app updates at once (the one case where it doesn't wait for a calm moment: an app that can't read PNMT's answers has nothing to show).
- **On iOS,** service worker updates in installed apps work the same way; P0 checks it on the versions in use (§21).

---

## 11. Mobile first

### 11.1 Rules

- **Designed at 360 × 740 px,** checked at 320 × 568 (small phones), 390 × 844, 430 × 932, landscape, and a tablet. **Above 600 px the page is one centred column** of at most 560 px: the roadboard is for phones, and a laptop gets the phone's layout.
- **Touch:** targets of at least 48 × 48 px, nothing on hover, no double tap, the bottom sheet closes by swipe and by ✕.
- **One hand:** the tab bar and the sheets' buttons at the bottom; *Info & settings* (ⓘ) is the only thing at the top right.
- **Text:** 16 px at least (iOS doesn't zoom into inputs), numbers in the elements 40–56 px, the system's text size respected (`rem` throughout, up to 200 %).
- **Light and dark** follow the system (`prefers-color-scheme`). No themes of the boards (§20).
- **Motion:** none beyond the sheet's slide; `prefers-reduced-motion` stops it.
- **Accessibility:** the numbers have labels for screen readers (*"Errors: 3, on 2 hosts"*), the tab bar is a `tablist`, the sheet a `dialog` with focus kept inside, the PIN pad's keys are buttons with their digits.
- **Data:** one view is a few kB; the first load of the app under 150 kB gzipped plus fonts.

### 11.2 The tab bar, and *Info & settings*

- **Tabs:** *Status* always; *Plan* when the page is on and the person may see the plan. With only *Status*, no tab bar.
- ***Info & settings*** (ⓘ, top right; `/pnmt-road/info`): **everything general in one place.**

  ```
  ┌──────────────────────────────┐
  │ ← Info & settings            │
  ├──────────────────────────────┤
  │ VERSION                      │
  │ Roadboard 1.40.0             │
  │ PNMT 1.40.0 · Up to date     │
  │ [ Check for updates ]        │  §10.5
  ├──────────────────────────────┤
  │ CONNECTION                   │
  │ ● Connected · pnmt.example.com│
  │ Last data 14:03:12           │
  │ Time zone Europe/Zurich      │
  ├──────────────────────────────┤
  │ THIS DEVICE                  │
  │ iPhone · Safari        [Edit]│
  │ Philipp Albrecht             │
  │ App lock: PIN + Face ID    › │  §5.7
  │ My devices (2 of 5)        › │  §11.3
  │ Install the app            › │  only when possible
  ├──────────────────────────────┤
  │ ABOUT                        │
  │ What this app keeps on the   │
  │ phone, and how to remove it ›│
  │ [ Disconnect this device ]   │  §5.5
  └──────────────────────────────┘
  ```

- **It works without a connection,** from what is stored: the version, *Last data*, the lock, *Disconnect*. What needs PNMT says so (*My devices* shows the last list with *as of*).
- ***What this app keeps on the phone***: one screen in plain words: the numbers, the plan of a few weeks, the lock's settings; deleted on disconnect, after ten wrong PINs, and after `offlineDays` without a connection.

### 11.3 *My devices*

- **The person's devices:** name, *this device*, connected on, last seen (*2 h ago*, the address), whether it has a lock, and for each other device ***Remove***. ***Rename*** for each.
- ***Connect another device*** only with `devicesConnectDevices` on (§5.3): the same link page as in the admin UI, with the QR code.

### 11.4 The lock screen

```
┌──────────────────────────────┐
│            PNMT              │
│        Roadboard locked      │
│           ● ● ○ ○            │
│                              │
│      1      2      3         │
│      4      5      6         │
│      7      8      9         │
│   [Face ID]  0     ⌫         │
│                              │
│ Forgot the PIN? Disconnect…  │
└──────────────────────────────┘
```

- **Nothing of the data is drawn behind it,** not even blurred: the app doesn't read local storage into the page before it is unlocked.
- **Biometrics start by themselves** when set, once per showing; the PIN pad is always there.
- **No connection needed** (§5.7), and the bar shows here too when there is none.

### 11.5 Unconnected

- **`/pnmt-road/` without a device:** *"This device isn't connected to PNMT's roadboard. Make a link under Your account → Security → Roadboard devices, and open it here."*, with ***Paste a link*** (the installed app on iOS, §5.3). No numbers, no names, nothing about PNMT beyond its name.

---

## 12. The admin UI

### 12.1 *Admin → Roadboard*

**A page of its own under *Admin*,** at `/pnmt-admin/admin/roadboard` (the drawer's rules, docs/menu-proposal.md; moved from *Overview* in review), for *Roadboard: Manage*; the *Status line* tab also for *Message*.

| Tab | What |
|---|---|
| ***Status page*** | **The elements as a list:** a switch, a drag handle (and ↑ ↓ for the keyboard), the title, and the settings in a panel that opens below. The settings' pickers are the boards' (importance, severity, host groups, projects). **Beside it, a phone-sized preview** (360 × 740, light or dark) with live data, drawn by `src/roadboard/` |
| ***Plan page*** | `plan.enabled`, `plan.edit`, `daysBack`, `daysAhead`, `look.people`; a preview of *Mine* and *Team* as the admin would see them |
| ***Status line*** | §8.2 |
| ***Devices*** | **Everyone's devices:** person, name, connected on, last seen and from where, connected by (a link or a device), the lock (off, PIN, PIN and biometrics); ***Remove***, and ***Remove all of a person's***. A filter by person. The counts: *14 devices of 6 people* |
| ***Settings*** | The switch (*The roadboard is off*, with what that means), `refreshSeconds`, `linkMinutes`, `unusedDays`, `offlineDays`, `devicesConnectDevices`, **the lock: optional or required** (§5.7), the devices per person (`Roadboard__MaxDevices`, read-only, from `.env`), the URL people should use (`Roadboard__BaseUrl` / `PublicBaseUrl`, read-only), and the proxy note: *"From outside, the proxy needs to pass /pnmt-road/ only."* |

- **One *Save* for the configuration's tabs,** with the revision (409 `edit_conflict`), as a board's editor.
- **The preview withholds elements the editor lacks the right for,** as the boards' preview does.

### 12.2 *Your account → Security → Roadboard devices*

- **A card under *Passkeys*,** for those with *Roadboard: Use* while the roadboard is on:
  - the person's devices: name, connected on, last seen, the lock, ***Rename***, ***Remove*** (*"The app on it logs out and deletes its data the next time it reaches PNMT."*);
  - ***Connect a device*** → (the password or a passkey after 10 minutes) → the link, *Copy*, *Share*, the QR code, *valid until*, ***Withdraw***;
  - *2 of 5 devices*.
- **Without the right, or with the roadboard off,** the card isn't shown.

### 12.3 Documentation

- **`views/docs/RoadboardDocs.vue`:** what it is, connecting a phone (Android, iOS, with pictures), why scanners can't use a link, what a device can do, the app lock and what it does and doesn't protect against, what stays on the phone, removing a lost phone, updates, the proxy set-up.

---

## 13. Data model and migrations

### 13.1 Tables

**`roadboard_config`** (`RoadboardConfigEntity`, `[Audited]`): one row.

| Column | Type | Notes |
|---|---|---|
| `Id` | int, always 1 | |
| `Document` | jsonb | §6. `[AuditIgnore]`: the audit carries a summary from `RoadboardConfig.Diff` |
| `Revision` | int | |
| `UpdatedAt`, `UpdatedBy`, `UpdatedByName` | | |

**`roadboard_devices`** (`RoadboardDeviceEntity`, `[Audited]`)

| Column | Type | Notes |
|---|---|---|
| `Id` | uuid | |
| `UserId` | uuid | FK to `users`, cascade on delete |
| `Name` | text (40) | |
| `SecretHash` | text (64) | SHA-256, hex; unique. `[AuditIgnore]` |
| `ConnectedAt`, `ConnectedFromAddress`, `ConnectedAgent` | | |
| `ConnectedByDeviceId` | uuid, null | §5.3; FK to itself, cascade on delete (§5.5) |
| `LastSeenAt`, `LastSeenAddress`, `LastSeenAgent`, `CookieRenewedAt` | null | `[AuditIgnore]` |
| `LockKind` | int | Off, Pin, PinAndBiometrics (§5.7) |
| `LockPinHash` | text, null | `PasswordHasher`. `[AuditIgnore]` |
| `LockCredentialId`, `LockPublicKey`, `LockSignCount` | null | The biometric credential (WebAuthn). `[AuditIgnore]` |
| `LockAfterMinutes` | int, default 5 | |
| `LockFailures`, `LockBlockedUntil` | int, null | Wrong PINs in a row. `[AuditIgnore]` |
| `UnlockHash`, `UnlockUntil` | null | The unlock cookie's SHA-256 and its end, written at most once a minute. `[AuditIgnore]` |
| `OfflineChallenge`, `OfflineChallengeUntil` | null | The challenge for unlocking offline (§5.7). `[AuditIgnore]` |

**`roadboard_links`** (`RoadboardLinkEntity`, `[NotAudited("the events are audited: made, used, refused")]`)

| Column | Type | Notes |
|---|---|---|
| `Id` | uuid | |
| `UserId` | uuid | FK, cascade |
| `CodeHash` | text (64) | unique |
| `CreatedAt`, `ExpiresAt` | | |
| `CreatedByDeviceId` | uuid, null | §5.3 |
| `UsedAt`, `UsedByDeviceId`, `WithdrawnAt` | null | |

- **Cleaned daily:** links ended more than 7 days ago.

**`roadboard_status`** (`RoadboardStatusEntity`, `[Audited]`): one row.

| Column | Type | Notes |
|---|---|---|
| `Id` | int, always 1 | |
| `Text` | text (300), null | null: empty |
| `Kind` | int | `BoardMessageKind` |
| `Until` | timestamptz, null | |
| `Source` | int | Person, Cookie |
| `SetAt`, `SetBy`, `SetByName` | | |
| `DecisionId`, `CaseId`, `ApprovedById`, `ApprovedByName` | null | Cookie's, as a board message |

### 13.2 Migrations

| Migration | Phase | Changes |
|---|---|---|
| `Roadboard` | P1 | `roadboard_config` (the row of §6, switched off), `roadboard_devices`, `roadboard_links` |
| `RoadboardStatus` | P4 | `roadboard_status` |
| `RoadboardLock` | P3 | The lock's columns on `roadboard_devices` |

- **New tables only;** `tools/upgrade-test.sh` passes; each migration names this plan; `has-pending-model-changes` stays clean.

### 13.3 Code

- **Namespace `PNMTD.Roadboard`:**
  - `RoadboardService`: the configuration, `Validate`, `Diff`;
  - `RoadboardDevices`: links, connecting, renaming, removing, the daily clean-up (a task in the tasks' list, so *task health* sees it);
  - `RoadboardAccess` (§5.4), `RoadboardGuard`, `RoadboardRights` and `RoadboardPrincipal` (§5.6);
  - `RoadboardLock`: setting, checking and switching off the lock, the unlock cookie, the offline challenge, the count of wrong PINs (§5.7), on `Auth/Passkeys/WebAuthn.cs`;
  - `RoadboardData` (§7.2), `RoadboardPlan` (§9.4), `RoadboardStatusService` (§8);
  - `RoadboardEndpoints` (the minimal API under `/pnmt-road/api`), `RoadboardHosting`, `RoadboardSetup.AddRoadboard`.
- **Contracts** in `Api/V1/Contracts/Roadboard.cs`: `RoadboardConfigDocument` (elements as a union by `type`), `RoadView`, `RoadElementData` (a union by `type`), `RoadPlan`, `RoadDeviceItem`, `RoadLinkItem`, `RoadStatusItem`.
- **Hooks into what exists:** deactivating, locking, deleting a user and an admin's password reset call `RoadboardDevices.RemoveAllAsync(user, why)`; `CookieActionKind.RoadStatus` and its executor; the lounge tool.
- **Settings:**

  | Setting | Default | |
  |---|---|---|
  | `Roadboard__Enabled` | `true` | §4.1: the operator's switch. The admin's is in the configuration, off by default |
  | `Roadboard__BaseUrl` | empty | §5.2 |
  | `Roadboard__RequestsPerMinute` | `60` | §5.4 |
  | `Roadboard__MaxDevices` | `5` | §5.5: 1 to 20 (decision 7) |
  | `Cookie__Limits__RoadStatusPerDayCeiling` | `50` | §8.3 |

---

## 14. API

### 14.1 The admin UI's: `/api/v1/roadboard`

| Endpoint | Right | Audit | |
|---|---|---|---|
| `GET /roadboard/config` | Manage | – | The document, revision, catalog of element types with `available` and the reason |
| `PUT /roadboard/config` | Manage | `RoadboardConfigChanged` | `{ document, revision }`. 409 `edit_conflict`, 400 with paths |
| `POST /roadboard/preview` | Manage | – | `{ document, page: 'status' \| 'plan' }` → `RoadView` or `RoadPlan` as the caller would see it |
| `GET /roadboard/status` | Message | – | The line, and the last 20 changes |
| `PUT /roadboard/status`, `DELETE /roadboard/status` | Message | `RoadboardStatusSet`, `RoadboardStatusCleared` | `{ text, kind, until? }` |
| `GET /roadboard/devices` | Manage | – | Everyone's devices |
| `DELETE /roadboard/devices/{id}` | Manage | `RoadboardDeviceRemoved` | |
| `GET /account/roadboard` | Use | – | One's devices, the open link (without its code), the limit |
| `POST /account/roadboard/link` | Use, recent sign-in | `RoadboardLinkCreated` | → `{ url, validUntil }`, once. 409 `too_many_devices`. 401 `reauth` after 10 minutes, as passkeys |
| `DELETE /account/roadboard/link` | Use | `RoadboardLinkWithdrawn` | |
| `PUT /account/roadboard/devices/{id}`, `DELETE …/{id}` | Use (own) | `RoadboardDeviceRenamed`, `…Removed` | |

### 14.2 The device's: `/pnmt-road/api`

| Endpoint | Access | |
|---|---|---|
| `GET /pnmt-road/api/link/{code}` | Anonymous, guarded | §5.3: `{ person, validUntil }` or 404 / 410 / 403 |
| `POST /pnmt-road/api/connect` | Anonymous, guarded, `X-Roadboard` | `{ code, name }` → the device, and the cookie |
| `GET /pnmt-road/api/view` | Device | `RoadView`: the enabled elements in order with their data (only those the person may see), the status line, `planTab`, `planEdit`, person (name), device (name), `generatedAt`, `timeZone`, `appVersion`, `refreshSeconds` |
| `GET /pnmt-road/api/plan?from&to` | Device, `plan.enabled`, may see the plan | `RoadPlan` (§9.4), at most 62 days |
| `PUT /pnmt-road/api/plan/cells` | Device, `plan.edit`, in the plan | `{ cells: [{ date, typeId \| null }] }`, at most 62, own column, from today |
| `POST /pnmt-road/api/plan/notes`, `PUT …/{id}`, `DELETE …/{id}` | Device, `plan.edit`, in the plan | Own notes |
| `GET /pnmt-road/api/devices`, `PUT …/{id}`, `DELETE …/{id}` | Device | The person's devices (§11.3); `DELETE` of its own id disconnects, and the answer expires both cookies (§5.5) |
| `GET /pnmt-road/api/lock` | Device (also while locked) | The lock's kind, *Lock after*, whether the admin requires it, a challenge for biometrics, the offline challenge |
| `POST /pnmt-road/api/unlock` | Device (also while locked) | `{ pin }` or `{ assertion }` → the unlock cookie; 403 `pin_wrong` with the attempts left, 429 `pin_wait` with the seconds; the tenth wrong one removes the device and answers 401 `device_unknown` |
| `PUT /pnmt-road/api/lock` | Device, unlocked | `{ kind, pin, currentPin?, lockAfterMinutes }`; for biometrics, after `POST /pnmt-road/api/lock/biometrics/options` the attestation. 400 `pin_too_common` |
| `DELETE /pnmt-road/api/lock` | Device, unlocked | `{ currentPin }`. 409 `lock_required` while the admin requires it |
| `POST /pnmt-road/api/devices/link` | Device, `devicesConnectDevices` | §5.3, `RoadboardLinkCreated` with the device |
| `GET /pnmt-road/api/messages` | Device, messages allowed (§8.4) | One's own open board messages; 403 `messages_off` otherwise |
| `POST /pnmt-road/api/messages` | Device, messages allowed | `{ boardIds, kind, title, text, minutes }`, checked against the allowed boards, kinds and minutes, then the board messages' rules |
| `POST /pnmt-road/api/messages/{id}/withdraw` | Device, messages allowed | One's own message only, else 404 |

- **The answers:** ProblemDetails with `code`: `roadboard_off`, `device_unknown`, `device_locked` (423), `lock_required`, `pin_wrong`, `pin_wait`, `pin_too_common`, `no_right`, `csrf`, `link_unknown`, `link_used`, `link_expired`, `too_many_devices`, `plan_off`, `plan_read_only`, `app_too_old`, 429.
- **The view carries `appVersion`** (§10.5) and, with a lock, the next offline challenge (§5.7).
- **`EndpointAuditTests.AnonymousAllowlist` gains the link's two,** naming this plan. **A test checks that every other `/pnmt-road/api` endpoint goes through `RoadboardAccess`.**
- **In `openapi.json`;** the app uses the types only, through its own small client.

---

## 15. Rights and audit

### 15.1 Rights

- **`Area.Roadboard`,** appended, with `Use`, `Message` and `Manage` in `RightsCatalog`:
  - *Use:* "Connect up to five devices to the roadboard and use it: its numbers within one's other rights, and the plan as the roadboard's settings allow."
  - *Message:* "Use, plus setting and clearing the roadboard's status line."
  - *Manage:* "Message, plus Admin → Roadboard: switching it on, its elements and plan page, its limits, and removing anyone's devices."
- **No migration grants it;** admins hold it at once. **So nobody but admins uses the roadboard until an admin gives a group *Use*** and switches the roadboard on.
- **`levelOrder`** in `api/rights.ts` gains the area; `GroupsTests`' count of areas goes up by one; `Rights.cs`'s comment is corrected (§2.2).
- **MCP:** nothing in this plan; the ceiling stays without *Roadboard*.
- **Cookie:** *Roadboard: Message* for its group, to set the line (§8.3).

### 15.2 Audit

- **A new `AuditCategory.Roadboard`,** targets `RoadboardDevice` and `Roadboard`.
- **Events:**
  - **`RoadboardLinkCreated`** (by the person, or from a device), **`RoadboardLinkWithdrawn`**;
  - **`RoadboardDeviceConnected`:** the device's name, address, user agent, the link;
  - **`RoadboardLinkRefused`:** a *Connect* with a used or expired link, with the address, at most once an hour per link. **Reading a link is never audited** (scanners, §5.3); unknown codes are counted by the guard;
  - **`RoadboardDeviceRenamed`**, **`RoadboardDeviceRemoved`** (with why, §5.5, ten wrong PINs among them);
  - **`RoadboardLockSet`**, **`RoadboardLockChanged`**, **`RoadboardLockRemoved`** (the kind, never the PIN); wrong PINs are counted, not audited one by one;
  - **`RoadboardConfigChanged`,** with the summary: *"Status page: Zabbix moved above Errors; Redmine: tile Overdue removed; plan page: editing off"*;
  - **`RoadboardStatusSet`**, **`RoadboardStatusCleared`,** with the text, kind, until, and the actor (a person or Cookie);
  - **the plan's own entries,** as today, with the device (§5.6).
- **Views aren't audited.** `LastSeen*` shows them.

---

## 16. Privacy and security

**The roadboard is PNMT's first credential that lives on phones.** This section collects what keeps it safe.

| Threat | Answer |
|---|---|
| **The link leaks** (a forwarded mail, a screenshot, a chat) | One use, 60 minutes, one open link per person. **The question names whose link it is.** A second *Connect* is refused and audited. The person sees the device appear on their list |
| **A scanner or preview opens the link** (Microsoft Safe Links, mail gateways, messengers) | No GET changes anything; only the POST from the tap on *Connect* connects; reads cost nothing and aren't audited (§5.3) |
| **A phone is lost or stolen** | **The phone's own lock, then the app lock** (§5.7). **Removed from any other device of the person, from the admin UI, or by an admin;** at its next contact the app logs out and deletes all its local data. Offline, its data goes after `offlineDays` |
| **Someone holds the phone while it is unlocked** | **The app lock:** a PIN or biometrics at start and after *Lock after* in the background; the page covered in the app switcher; ten wrong PINs delete everything. PNMT enforces it too: a locked device gets 423 (§5.7) |
| **The PIN is guessed** | 10,000 PINs, the 20 most common refused; waits from the fifth wrong one; deleted after ten, counted by the app and by PNMT. Against the local hash with developer tools, a 4-digit PIN doesn't hold: said in the documentation, and PNMT's data stays locked |
| **The device secret is stolen** (malware on the phone, a backup) | `HttpOnly`, so no script reads it. A device seen from a new address and agent is visible on the lists. Removing it ends it. 256 random bits, stored as a hash |
| **Someone guesses a code or a secret** | 256 bits each. The guard blocks an address after 10 unknown codes. A budget per device and address |
| **Cross-site requests** | `SameSite=Strict`, the `X-Roadboard` header, `Origin` checked, JSON only (§5.4) |
| **The roadboard shows more than intended** | **Numbers only,** by design. **Each element only for those who hold its area's right.** Rights capped (§5.6). The plan as everyone in it already sees it, without the count columns or settings |
| **A device does more than intended** | The capped principal; the endpoints' own checks (own column, own notes, from today); no endpoint that writes anything else |
| **A session leaks into the roadboard, or a phone keeps a session alive** | The admin UI's cookie authentication doesn't run on `/pnmt-road` (§4.2) |
| **The admin UI is reached through the roadboard's path** | `/pnmt-road` serves only the app and its endpoints. A test requests `/pnmt-road/../api/v1/…` and encoded variants |
| **What stays on a phone** | The last numbers, a plan window, the lock's settings; behind the app lock when there is one; deleted on removal, on disconnect, after ten wrong PINs and after `offlineDays`. Explained in *Info & settings*. **The plan names people and their absences:** the release notes and the documentation say so, and the page can be switched off (§9.1) |
| **Clickjacking** | `frame-ancestors 'none'`, `X-Frame-Options: DENY` |
| **The status line says too much** | Seraph's review for Cookie's lines; the instructions; the person's own judgement for theirs. The audit keeps every text |
| **A forged `X-Forwarded-For`** | Only trusted proxies' headers count (`Proxy`), as everywhere |

---

## 17. Compatibility: what must not break

| What | How it stays | Checked by |
|---|---|---|
| **The admin UI and `/api`** | Unchanged paths, headers, build; one card on *Security*, one page under *Admin* | `e2e/pages.spec.ts`, `HostingTests` |
| **The boards** | Untouched, except the counting moved into shared helpers, which count exactly as before | `BoardDataTests` unchanged and green |
| **Sign-in and sessions** | The session cookie never counts on `/pnmt-road`. Password and passkey changes leave devices alone (§5.5) | A test: a signed-in browser without a device gets 401 on `/pnmt-road/api/view` |
| **The availability plan** | Its rules unchanged; the roadboard calls the same service | `AvailabilityTests` unchanged; new tests for the roadboard's calls |
| **The sensor API, agents, connectors** | Untouched | The golden contract |
| **The rights catalog** | One area appended | `GroupsTests`, `rights.test.ts` |
| **Anonymous endpoints** | Two, listed | `EndpointAuditTests` |
| **Upgrades** | New tables; the roadboard off after the upgrade | `tools/upgrade-test.sh` |
| **The seed** | The roadboard on, `Use` for the seed's staff group, one device for the seed's admin (its cookie printed by `start.sh`), a status line | `DevSeedTests` |

---

## 18. Testing

As before: **few tests, where they protect something.**

| What | How |
|---|---|
| **Links and connecting** (`RoadboardDeviceTests`) | Made only with *Use* and the roadboard on; asks again after 10 minutes; one open link (a new one withdraws the old); **scanners:** the shell and the read fetched twenty times by GET and HEAD from several addresses, then connected by the POST: works, and the link is used only then, with no audit entry and no guard count for the reads; a POST without `X-Roadboard` → 403 and the link still open; connect once, the second *Connect* → 410 and audited once an hour; expired → 410; the sixth device → 409, also when two links race; a link of a deactivated person → refused; the cookie's attributes (`HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/pnmt-road`) |
| **Access** (`RoadboardAccessTests`) | No cookie → 401; unknown → 401; removed → 401 at once despite the cache; person deactivated → 401 and the device gone; right taken → 403 and the device kept; operator's switch → bare 404; admin's switch → 403; a write without `X-Roadboard` or with a foreign `Origin` → 403; the budget → 429; the guard after 10 unknown codes; the cookie renewed once a day, not on every request; the admin session cookie alone → 401 |
| **Rights** | The capped principal: an admin's device has no admin flag and *Availability: View* only; an element without its area's right is left out of the view |
| **Data** (`RoadboardDataTests`) | Each element for a seeded state, counted as the board counts it (one test per shared helper); ignored and disabled sensors never counted; a source not configured leaves its element out; the order and switches of the configuration |
| **Plan** (`RoadboardPlanTests`) | Read with and without being in the plan; own cells from today → saved, yesterday → 403, another's → 403 even for an admin's device; *Several days* over 62 → 400; own note added, changed, deleted; another's note can't be changed or deleted even with *Edit*; `plan.enabled` off → 404, `plan.edit` off → 403 |
| **Status line** | Set, cleared, ended by *until* (a fake clock on whole seconds, test-clock precision); Cookie refused over a person's line; Cookie's *all clear* replaces its own; the limit per day; Seraph's evidence names the reach |
| **Removal** | By owner, by admin, unused for 90 days (the task), with the person deactivated, after ten wrong PINs, cascade from a connecting device; each audited with why; the answer expires both cookies |
| **Lock** (`RoadboardLockTests`) | PIN set, common PINs refused; locked → 423 on data and writes, `GET /lock` and `/unlock` still answer; the unlock cookie slides and ends *Lock after* minutes after the last request (a fake clock); 5 wrong → wait, 10 → device removed; a correct PIN resets the count; the offline challenge used once, refused after 24 h; biometrics with a recorded WebAuthn assertion (the passkeys' fixtures); switching off with the wrong PIN → 403, while required → 409; required and no lock → 403 `lock_required` |
| **Configuration** | Validation with paths; edit conflict; the audit's summary; a new element type appended switched off when an older document is read |
| **Hosting** | `/pnmt-road` → 301; the shell anonymous with the CSP's `worker-src` and `manifest-src`, `noindex`; `sw.js` and the manifest `no-cache`; `/pnmt-road/api/x` → ProblemDetails 404; no admin endpoint under `/pnmt-road`, encoded paths included |
| **Web** (Vitest) | The app's page switch; local storage written, read and **deleted on PNMT's `device_unknown` only** (a proxy's 401, a 502 and an HTML page leave it and show the bar); data older than `offlineDays` deleted at start; the timeouts; *as of*; the element order; the day sheet's checks (past days read-only, writes disabled without a connection); the lock: local PIN check, the waits, the wipe after ten, nothing drawn before unlocking; the update's calm moment (not with a sheet open or a save running); `sw.js`'s cache lists from the build |
| **The bundle** | The build check: nothing from `views/`, no PrimeVue, under 150 kB gzipped |
| **End to end** (`e2e/roadboard.spec.ts`, Playwright with a phone's viewport and touch) | An admin switches the roadboard on, sorts and switches elements, sets a status line. A user makes a link, a second browser context opens it, connects, sees the numbers and the line; the link opened again → refused. The user sets their own day and adds a note on *Plan*, and can't touch another column. The user removes the device from the admin UI → the phone shows *not connected*, its local storage is empty and its cookies are gone. **Never hang:** offline (`setOffline`) → the last numbers and the bar; **a route that never answers** (`page.route` holding the request) → the page stays usable (tabs, *Info & settings*, the day sheet respond within 1 s) and the bar shows within 8 s; a proxy's HTML 401 → the bar, not a logout. **Updates:** a second build served → the update is found, taken over at the next start, *Updated to …* shown; *Update now* in *Info & settings*. **Lock:** set a PIN, the app locks after the background time, unlocks offline and then gets the unlock cookie online. The manifest is valid, and the service worker serves the shell offline |
| **On real phones** (P0 and before the release, by hand) | Android Chrome and iOS Safari: install, open from the home screen without the link, offline start, a dead network (airplane mode on a train, a captive portal), update of the service worker, the lock with fingerprint and face, the app switcher's picture, the safe areas |

---

## 19. Risks

| Risk | Answer |
|---|---|
| **iOS doesn't carry the cookie from Safari into the installed app** | P0 checks it. The flow works either way: *Paste a link* in the installed app, and the link used only by *Connect* (§5.3) |
| **iOS or a browser clears the app's storage** | The cookie (server-set, `HttpOnly`) isn't subject to Safari's seven-day rule for script-written storage, and installed apps are exempt from it anyway. Local storage is only a copy: lost, the app fetches again |
| **A scanner runs the page's script and presses buttons** | Not what Safe Links and gateways do on pages they check; P0 confirms it with Exchange Online and Teams. If one ever did, the connected device would show on the person's list and could be removed; a second confirmation (a code shown next to the QR code, typed on the phone) is the fallback |
| **A proxy or portal answers in PNMT's place** | Only PNMT's own JSON counts; anything else is *no connection*, never a logout (§10.4) |
| **Biometrics in installed apps** | WebAuthn with a platform authenticator works in installed apps on current iOS and Android; P0 checks it. Without it, the choice offers the PIN only |
| **A person forgets the PIN** | Disconnect on the lock screen and a new link: two minutes, no admin needed |
| **People forget lost phones** | Unused devices go after 90 days; the lists show *last seen* and the address; admins see everyone's |
| **The roadboard's numbers differ from a board's** | One set of counting helpers for both, and a test per helper (§7.2) |
| **A status line stays up long after it matters** | *until* for persons (proposed: 4 h preselected), required for Cookie; the line shows *since* |
| **The plan grid is unreadable with many people** | *Mine* as the default; *Team* scrolls sideways with one's own column first and a sticky date column; codes of 2–3 characters |
| **Polling drains batteries** | Only in front, 60 s, a few kB; no background sync |
| **A proxy passes `/pnmt-road/` but not `/pnmt-road/api/`, or rewrites the path** | deploy/README: *all of `/pnmt-road/`*. The app shows *"PNMT can't be reached at /pnmt-road/api"* with the status it got, not a blank page |
| **The service worker serves an old app forever** | `sw.js` is `no-cache`; looked for at start, in front, every 30 minutes and on a new `appVersion`; *Update now*; `app_too_old` forces it (§10.5) |
| **An update interrupts someone** | Taken over only at a calm moment: no sheet open, no save running, not on the lock screen (§10.5) |

---

## 20. Later (not in this plan)

| What | Note |
|---|---|
| **Push notifications** (Web Push: iOS 16.4+ in installed apps) | When the status line is set, or errors cross a threshold. Needs VAPID keys, a subscription per device, and the notification rules' thinking: a plan of its own |
| **The app icon's badge** (Badging API) | The number of errors on the icon; on iOS it needs the notification permission |
| **Offline edits** of one's own days and notes | A queue in local storage, sent when online, with conflicts shown |
| **A person's own order** of the elements on their phone | Stored per device or per person, over the admin's configuration |
| **The status line on the boards too,** and set by logic | A target *roadboard* for board messages, and a logic action |
| **Pairing by passkey** instead of a link | Sign in to the roadboard with one's passkey on the phone |
| **More elements:** checklist runs due today, OS updates waiting, certificates expiring | Each a number, as the requirement says |
| **Themes** from the boards | Light and dark from the system are enough for a phone now |
| **MCP tools** for the status line | `roadboard_status_get`, `roadboard_status_set` |

---

## 21. Phases

| Phase | Content | Size |
|---|---|---|
| **P0** | **Checks, no product code:** on iOS (17 and 18, the versions in use) and Android Chrome: installing from `/pnmt-road/`, whether a cookie set in Safari reaches the installed app, `SameSite=Strict` on opening from the home screen, a service worker scoped to `/pnmt-road/` behind the lab's proxy, local storage in the installed app; service worker updates in the installed app; WebAuthn with the platform authenticator (fingerprint, face) in the installed app; the app switcher's picture after covering the page; **what Microsoft's Safe Links (Exchange Online, Teams) and the messengers (Signal, WhatsApp, iMessage, Threema) do with a link:** how often they fetch it, whether they run its script, and that the link is still open afterwards; a third Vite build next to the two | small |
| **P1** | **The foundation:** the area, the migration `Roadboard`, `RoadboardHosting`, the auth skip, the third build and the Dockerfile, the lint rule and the bundle check, links and connecting, the cookie, `RoadboardAccess`, the guard, the capped principal, removal (by owner, admin, unused, deactivation) **with the phone's logout and deletion**, *Your account → Security → Roadboard devices*, *Admin → Roadboard* with *Settings* and *Devices*, the app's shell: unconnected page, *Status* with `errors` and `warnings`, *My devices*, the audit, the seed | large |
| **P2** | **The PWA:** manifest, icons, service worker, install prompt and iOS hint, local storage and `offlineDays`, **never hang** (timeouts, the bar, what counts as no connection), **updates** (automatic and *Update now*), ***Info & settings*** | medium |
| **P3** | **The app lock:** `RoadboardLock`, the columns, the PIN pad, biometrics through WebAuthn, the unlock cookie and 423, offline unlocking, the waits and the wipe after ten, *lock required* | medium |
| **P4** | **The status line and the remaining elements:** the migration `RoadboardStatus`, the *Status line* tab, the element; Cookie's *Road status* (gate, level, executor, Seraph, inbox, lounge tool); `zabbix`, `redmine`, `onDuty`, `uplink`; the *Status page* editor with sorting, switches and the preview; the counting helpers shared with the boards | medium |
| **P5** | **The plan page:** `RoadboardPlan`, *Mine*, *Team*, the day sheet, editing own cells and notes, the *Plan page* tab and its preview | medium |
| **P6** | **Release:** `RoadboardDocs.vue`, deploy/README (*Behind a reverse proxy*: `/pnmt-road/`; HTTPS for installing), docs/release-notes-1.40.md, the README's features, this plan's *As built*, the release recipe | small |

- **Each phase** is one or more commits on master, with `./run-tests.sh` green before the next starts, and goes into an *As built* section.
- **P1 alone is already useful:** a phone that shows the errors and warnings, connected by a link, removable.
- **P2 to P5 need P1; P3 needs P2 (the lock lives in *Info & settings*); the others don't need each other.**

---

## 22. Decisions (review of revision 1, 2026-12-14)

| # | Question | Decision | Where |
|---|---|---|---|
| 1 | **The path** | **`/pnmt-road/`,** like `/pnmt-admin/` and `/pnmt-board/` | §4.1 |
| 2 | **One configuration, or one per person?** | **As proposed:** one for everyone, set by *Roadboard: Manage*. A person's own order later (§20) | §6 |
| 3 | **An element for someone without its area's right** | **As proposed:** not shown to them | §7.1 |
| 4 | **Editing the plan: one switch or two?** | **As proposed:** one (`plan.edit`: own cells and own notes) | §9.1 |
| 5 | **Connecting a device from another device** | **As proposed:** a setting, off | §5.3 |
| 6 | **Who may use the roadboard** | **As proposed:** the right *Roadboard: Use*, and the admin's switch, off after the upgrade | §6, §15.1 |
| 7 | **Five devices** | **5 by default, 1 to 20, in `.env`** (`Roadboard__MaxDevices`), not in the admin UI | §5.5 |
| 8 | **Where the device keeps its credential** | **As proposed:** an `HttpOnly` cookie; local storage for data only | §5.4, §10.3 |
| 9 | **Do password and passkey changes remove devices?** | **No.** But **a person can remove their devices, and a removed device logs out and deletes all its local data** | §5.5 |
| 10 | **Cookie and a person's status line** | **As proposed:** Cookie never replaces a person's line that hasn't ended; its own lines end within 24 h | §8.3 |
| 11 | **The two proposed elements** | **As proposed:** *on duty today* and *the uplink*, both off by default | §7.1 |
| 12 | **"Open" errors** | **As proposed:** the sensors failing now, as the dashboard counts them | §7.1 |

**Asked for in the review, and added in revision 2:**

| What | Where |
|---|---|
| **The app never hangs without a connection to PNMT;** it shows a little bar | §10.4 |
| **It updates itself,** with an *Update* button in *Info & settings*, where the other general information is | §10.5, §11.2 |
| **An app lock** with a 4-digit PIN, or the device's fingerprint, face or own code | §5.7, §11.4 |
| **Opening the link doesn't connect the device:** Microsoft and others call every URL, several times | §5.3 |

**Proposed by revision 2, decided in its review (2026-12-14):**

| # | Question | Decision | Where |
|---|---|---|---|
| 13 | **Can the admin require the lock?** | **Yes:** `lock` *optional* (default) or *required*. Required, a device shows nothing until it has a PIN | §5.7 |
| 14 | **Is the lock enforced by PNMT too, or only by the app?** | **Both:** an unlock cookie that ends *Lock after* minutes after the last request, so a copied device cookie reads nothing from a locked device; offline, the app checks alone | §5.7 |
| 15 | **Ten wrong PINs** | **Delete everything and remove the device;** after 5, waits that double from 30 s | §5.7 |
| 16 | **Old data on a phone that stays offline** | **Deleted after `offlineDays`: 30 days** by default, a setting from 1 to 90 | §10.3 |

---

## 23. As built

**P1–P6 are built** (2026-12-14) and, after five reviews, **released in 1.40.0** (2026-12-15). **P0's
checks on real phones are not done** (see the end of this section). Where the code differs from the sections above, this section says
so; the rest is as planned.

### Where the build differs

- **One migration, `Roadboard`,** with all four tables and the lock's columns: everything was built at once, so the three planned
  migrations (§13.2) would only have been steps nobody runs apart.
- **The plan's request** takes up to 124 days (twice 62): the default window, 7 days back and 60 ahead, is already 67. A write still
  takes at most 62 days.
- **Elements are sorted with ↑ and ↓,** not by dragging (§12.1); that works by keyboard and touch alike. **The admin preview shows page 1
  only;** the plan page's tab has no preview.
- **The step-up before a link** asks for the password or the 2FA code, as the passkey card does; a passkey isn't offered there (§5.2).
- **Removal (§5.5)** happens on deactivation, deletion and an admin's password reset. **A sign-in lockout** (wrong passwords) **removes
  nothing:** it is temporary, and the phones aren't the ones guessing.
- **A device's rights** are its person's from the session cache (as a session's would be), capped by `RoadboardRights`, and put on the
  request as the usual claims.
- **The unlock window on the server** is *Lock after*, but at least two polls (with 60 s polls: 2 minutes), so a phone in front isn't
  locked between polls; the app locks itself at once when set to *At once*.
- **One challenge per device** (24 hours, one use) serves biometric registration, online unlocking and offline unlocking alike. The
  relying party is `Roadboard__BaseUrl`'s host when set, else the passkeys' (`PublicBaseUrl` or `Auth__Passkeys__RpId`); without one, the
  app offers the PIN only.
- **Errors and warnings** count sensors or hosts (`countBy`), the other number small below. **Redmine's labels** are shortened for a phone
  (*Unassigned*, *In today*, *Solved today*).
- **The app's pages** are `/pnmt-road/`, `/pnmt-road/plan`, `/pnmt-road/info`, `/pnmt-road/devices`, `/pnmt-road/lock` and
  `/pnmt-road/stored` (*What this app keeps*), switched without a router library.
- **The header** names PNMT as *PNMT · Identity* (the `Identity` setting); PNMT has no `PublicName`.
- **The icons** are PNMT's mark in white on its blue, made from `favicon.svg` (192, 512, a maskable 512, Apple's 180, a 32 px favicon).
- **Cookie in the lounge:** the board message's handler became one for both (`HandleLoungeActionAsync`), so a status line from the lounge
  goes through exactly the same level, checks, review and inbox. *Admin → Cookie → Actions* has the new row, its hours and its limit.
- **The seed** switches the roadboard on with every element, gives the Operators *Roadboard: Use* and sets a status line; it seeds no
  device (a cookie printed by `start.sh` can't be put into a phone's browser): connect one from the account page.
- **The configuration page is under *Admin*** (`/pnmt-admin/admin/roadboard`; `/roadboard` redirects), moved from *Overview* in review.
  Its tabs follow Admin's other settings: panels with headers, labelled fields with their ranges as hints, the server's messages at
  their fields, and *Save* / *Undo changes* at the bottom (`SectionActions`), shared by the three tabs of the one document.
- **The account card shows for everyone signed in:** when the roadboard can't be used it says why (switched off, or the right
  missing), with the way to *Admin → Roadboard → Settings* for those with *Manage*; one's devices stay listed and removable. A new
  link also offers *Open it in this browser*, to use the roadboard on the computer itself.
- **After the second review (2026-12-14):**
  - **The near past:** one's own column can be changed back `plan.pastDays` days (14 by default, 0–31, on the *Plan page* tab); before
    that it stays the admin UI's, with *Availability: Edit*. The plan shows 14 days back by default, and its answer names `editFrom`.
  - **Notes and comments are marked** in both views of the plan: 🗨 with the number of notes on the day, explained above the plan.
  - **Lock now** in *Info & settings*: the app locks at once, and `POST /pnmt-road/api/lock/now` ends the unlock on PNMT too.
  - **A first visit is a 404:** the page is given only to a link (`/pnmt-road/pnmr_…`), a browser with a device cookie, or the installed
    app, whose start URL is `/pnmt-road/?app=1`; the service worker caches the page under that address. Anyone else gets a bare 404, as an
    unknown path. A phone that had the app, once disconnected, still shows its *not connected* page from its own cache.
  - **Desktop:** the app takes the whole width. The status page lays itself out by its own width (a container query): 2 columns on a
    phone, 4 from 720 px, 6 from 1200 px, so the admin's phone-sized preview stays a phone. On a wide window the tabs sit at the top, a
    day opens as a dialog in the middle, *Info & settings* takes columns, and the team's grid is as wide as its people.
- **After the third review (2026-12-14):**
  - **Designs:** the admin UI's twenty designs, chosen in *Info & settings → Design* and stored in this browser (`pnmt-road-design`,
    outside the app's data, so a disconnect keeps it). The catalogue moved to `design/catalogue.ts` (data only, without PrimeVue), which
    the admin UI's `designs.ts` re-exports; `roadboard/designs.ts` turns a design into the roadboard's variables: page, panels, text,
    lines, accent, status colours, corners, font, and the header in the design's app bar with its stripe. The decorations that variables
    can't say (bevels, gloss) stay the admin UI's.
  - **Default has higher contrast:** darker text and lines, stronger status colours, in light and dark.
  - **The logo:** the icons are the PNMT mark above its wordmark, in PNMT blue on white (the mark alone at 32 px); the wide logo shows on
    the link page, the *not connected* page and the lock screen, and is cached for offline.
  - ***Earlier* and *Later*** are at the top and the bottom of the plan.
  - **The unicorn:** after a change that went through (`saving()`), and after a new design, one time in two a unicorn runs across the
    screen with a pride rainbow behind it; never with `prefers-reduced-motion`, never in the way of the pointer.
- **After the fourth review (2026-12-15):**
  - **As the admin UI looks, by finger:** the default is the admin's (slate, PNMT blue, 6 px corners) with stronger lines; cards are
    panels with a header row; targets stay at least 44 px. The header shows the main app's logo (the mark and the wordmark) and **who is
    signed in**: the plan's code, else the username (`RoadView.personCode`). The link, *not connected* and lock pages show the logo too.
  - **The plan:** *Mine* and *Team* are one table: a month's row (dark) and a year's (the accent) as in the admin's plan, **today** in
    the accent's tint with a thick bar, lines above and below and a *Today* badge; 🗨 in its own column on *Mine*.
  - **The GitHub repository** is linked from *Info & settings → About* and the link and *not connected* pages.
  - **The unicorn** is a drawn horse (SVG): a white body, four galloping legs, a golden spiral horn, a big rainbow mane and tail that
    move, and rainbow glitter (stars and dots) falling behind it; it rises from the lower left to the upper right at about 25°, 60 % of
    the screen wide.
  - **Info & settings:** every box as wide as the others (the status page's card span leaked into its grid; a test measures them now).
- **After the fifth review (2026-12-15):**
  - **New elements** (§7.1): *Hosts with errors* (as the dashboard's list), *Cookie and Seraph* (the dashboard's summary line, read per
    person) and up to five **texts** in Markdown. Texts have ids of their own (`text-` and six hex digits); the other types stay once each.
    The three take the whole width of the status page. The Markdown renderer moved from `boards/boardMarkdown.ts` to
    `shared/markdownNodes.ts` (the board app re-exports it) and is loaded with the first text, in its own chunk that the service
    worker keeps for offline use; the bundle stays at about 53 kB gzipped, the Markdown chunk 41 kB.
  - **Messages to boards from the phone** (§8.4), with the board messages' kinds moved to `shared/messageKinds.ts`.
  - **The plan's cells** take their type's colour from edge to edge, as in the admin's plan (`chipStyle` on the cell), in *Mine* and
    *Team*.
- **`./start.sh` with `WEB=dev`** runs a third Vite on port 5175 (`ROAD_WEB_PORT`), without a service worker.

### Tests

- **`RoadboardTests`** (16): links read by scanners twenty times without effect and used once by the tap's POST; unknown codes blocking
  an address; the account page's step-up and the device limit; every device endpoint refusing without a device, a session never
  counting; removal from another device and the cookies expired; a right taken (refused, kept) and a person deactivated (gone);
  writes without the header; the switch; the PIN, the lock, ten wrong PINs; a required lock and the waits; elements by right, the status
  line, Cookie never over a person's line; the cap; the plan's own column and notes, another's refused, the audit naming the device;
  the configuration's validation and conflicts; the hosting and its headers; texts (ids kept, empty ones hidden, five at most, 8,000
  characters), hosts with errors (warnings and messages only when on, not without *Monitoring: View*) and Cookie left out while off; board
  messages (off refuses, only the allowed boards that show messages, kinds and minutes checked, the right needed, one's own withdrawn,
  another's 404).
- **The catalogs:** `EndpointAuditTests` (the device API as anonymous for ASP.NET, the admin API in the matrix), the area counts in
  `GroupsTests` and `LicenseFeatureTests`, Cookie's limits.
- **Vitest:** the request classification (a proxy's HTML 401, a portal's 200, a 502 and a hung request are *offline*; only PNMT's
  `device_unknown` logs out), local storage (only its own keys deleted, old data dropped), the lock's local PIN check.
- **`e2e/roadboard.spec.ts`:** the admin page, the link, the phone connecting by the tap, the plan's own day, a request that never answers
  and the offline start, the PIN lock, and the removal that empties the phone's storage; the text editor, a Markdown text, Cookie and
  Seraph, the hosts with errors, a board message sent and withdrawn, and a filled plan cell.

### Not done

- **P0 on real phones:** installing on iOS and Android, whether Safari's cookie reaches the home-screen app, the app switcher's picture,
  biometrics in the installed app, service worker updates there. Nor **Microsoft's Safe Links and the messengers' previews** (§5.3): the
  tests show that no GET changes anything, and that a POST without the app's header is refused, which covers what those scanners do; a
  look with a real tenant is still worth it.
