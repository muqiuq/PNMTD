# PNMT's features in detail

What each part of PNMT does, a section per feature. The [README](../README.md) has the short list. Each section ends with
where to read more: the setup in [deploy/README.md](../deploy/README.md), and the design with its decisions in a plan in
`docs/`. The release notes ([docs/release-notes-1.33.md](release-notes-1.33.md) and older) say what came when.

**Contents**

- [Monitoring](#monitoring): [sensors](#sensors), [advanced sensors](#advanced-sensors), [SSL certificates](#ssl-certificates),
  [DNS zones](#dns-zones), [e-mail input](#e-mail-input), [IoT nodes over UDP](#iot-nodes-over-udp),
  [PNMT's own condition](#pnmts-own-condition), [notifications](#notifications), [logic](#logic)
- [Servers and the network](#servers-and-the-network): [Windows servers](#windows-servers-and-pcs),
  [Linux servers](#linux-servers), [OS updates](#os-updates-on-linux-servers), [the SSH key manager](#the-ssh-key-manager),
  [the agents' versions](#the-agents-versions), [MikroTik routers](#mikrotik-routers), [the network map](#the-network-map)
- [Knowledge and the team](#knowledge-and-the-team): [locations](#locations), [the knowledge base](#the-knowledge-base),
  [responsibilities](#responsibilities), [the availability plan](#the-availability-plan), [checklists](#checklists),
  [licences & services](#licences--services), [boards](#boards)
- [AI, optional](#ai-optional): [AI proposals](#ai-proposals), [Cookie](#cookie-the-assistant),
  [the access watch](#the-access-watch), [the lounge](#the-lounge), [the MCP server](#the-mcp-server)
- [Integrations](#integrations): [Redmine](#redmine), [Zabbix](#zabbix), [3rd Party Connectors](#3rd-party-connectors)
- [Administration](#administration): [the admin UI](#the-admin-ui), [users and rights](#users-and-rights),
  [the audit log](#the-audit-log), [the outbound log](#the-outbound-log), [operations](#operations)

---

## Monitoring

### Sensors

Sensors are grouped in hosts. A host and each of its sensors have an importance, which notification rules can select by.

- **Scripts and devices report over plain HTTP:** `/event/<token>/<code>/<message>`, a code from 0 to 399 for success, from 900 to
  999 for a warning, and any other for a failure. The [README](../README.md#-reporting-to-pnmt) has examples.
- **A warning** shows amber on the dashboard, hosts and boards, and counts as up. Only notification rules with *Warnings* on send it.
- **Heartbeats** that must arrive in time, and **ping checks**.
- **Value checks** with regular expressions, and **several values in one JSON report**.
- **Timespan conditions** such as "one success daily at 8".
- **Acknowledging:** a plain sensor, a value check or a heartbeat can be set to be acknowledgeable. *Acknowledge…* on its page, after
  a confirmation, writes an OK code (201 *Acknowledged* by default) with the person's name and an optional note. The sensor is OK
  until its next event.
- Every sensor has a write token and a read token, and its page shows copyable examples. The sensor API answers exactly as it did
  in v0.12, which a recorded contract checks on every build. The UI's *Documentation* page lists every status code and sensor type.

### Advanced sensors

- **An app, a script or a service POSTs any JSON object** (up to 256 KiB) with the sensor's token, as often as it likes.
- **Shown readably with no setup:** lists of objects as tables, times in your zone, health words coloured. A history with a
  comparison, and charts of the values a person picks.
- **Rules decide whether all is well, without code:** `disk.free_gb` at least 5, none of `jobs[*].state` is `failed`,
  `backup.finished` newer than 26 h, the app's own `status` healthy.
- **Health formats work as they are:** the IETF health format, and Spring Boot's and ASP.NET's health endpoints.
- One evaluator judges every report in order and writes an event only when the verdict changes. An app that goes silent fails
  after its interval.

More: [docs/advanced-report.md](advanced-report.md) (the format) ·
[deploy/README.md](../deploy/README.md#advanced-sensors) · [docs/advanced-sensor-plan.md](advanced-sensor-plan.md)

### SSL certificates

- **A sensor reads the certificate of any `host:port`** and stores everything it says: names, issuer, key, fingerprints,
  extensions and the chain.
- **It fails days before expiry** and once expired. Where a sensor says so, it also fails when the certificate, its key or its
  issuer changes, until a person accepts the change.
- **Public CAs, private CAs added in PNMT, and self-signed certificates** pinned on first sight.
- PNMT reads only what the server sends: it never fetches a URL a certificate names.

More: [deploy/README.md](../deploy/README.md#ssl-certificates) · [docs/ssl-certificate-plan.md](ssl-certificate-plan.md)

### DNS zones

- **A zone file is the reference,** and every record is compared with what the resolvers answer, MX priorities included.
- **The mismatches come first,** then the answers the zone file lacks (*Not in the zone file*), and all records folded below.
- **Fixed where they show,** with *Monitoring: Edit*:
  - a record's TTL and value edited in its row, or the record deleted;
  - *Add record*, with *Look up* to fill in what the resolvers answer;
  - the resolvers' answer accepted as the reference for a name and type, or an answer the zone file lacks added. Both take the last
    check's answer, after a warning and a checkbox.
- **PNMT changes its own copy of the zone file,** never the zone at your DNS provider. It reads BIND's syntax (`$ORIGIN`, `$TTL`,
  `@`, relative names, comments, TXT in several strings), keeps comments and layout, and raises the SOA serial. Every change is in the
  audit log.

More: [docs/fix-run1-plan.md](fix-run1-plan.md) (§10)

### E-mail input

- **Reports from other tools become sensor events:** Synology HyperBackup, Veeam, Zabbix and the like. Mails are matched by
  sender, subject and body.
- **A rule can also ignore or delete mails.** With AI on, PNMT proposes rules for mails no rule handles, and a rule can be
  set to *AI every time*.
- The *Mail log* shows every mail and what became of it.

### IoT nodes over UDP

PNMT-UDP, on port 5028/udp, for devices with a radio budget.

- **A signed heartbeat in 9 bytes,** instead of about 1 KB of HTTP.
- **Signatures** from a static token to HMAC (SHA-256, SHA-1, MD5) and AES-CMAC, and **AES-CCM encryption**.
- **Commands** are delivered with the node's next packet, and **firmware updates** come from an uploaded `.bin`.
- **A device can set its own state:** with *EVENT packets* set to Direct, an EVENT's code and message are the node's event until the next one, and heartbeats keep it alive without changing it.
- The protocol is documented with live examples in the UI, and `pnmtd udp node` simulates a node.

More: [docs/udp-protocol.md](udp-protocol.md) (the protocol) · [deploy/README.md](../deploy/README.md#udp-nodes) ·
[docs/udp-iot-plan.md](udp-iot-plan.md)

### PNMT's own condition

These are sensors too, notified like any other:

- the uplink, with its history on its own page;
- the AI and its budget;
- the RouterOS and OS advisories;
- Redmine and Zabbix;
- the [rollouts](#the-agents-versions) that paused or stopped and wait for a person.

The uplink check needs a remote endpoint. [examples/digitalocean_function.py](../examples/digitalocean_function.py) is one, for a
[DigitalOcean Function](https://www.digitalocean.com/products/functions).

### Notifications

- **By e-mail, Pushover or webhook:** always, on a change, on failures, or on failures and the way back to OK.
- **To an address, a user, a group, or the responsible of the day:**
  - a user is reached at the e-mail address and Pushover key of their account, and a group at each member's;
  - the responsible comes from the [availability plan](#the-availability-plan) at the moment of the send, then the fallback, then a
    stand-in;
  - the message says why the person got it.
- **What a rule covers:** everything of at least one importance, or a host, with exclusions.
- **Warnings** (900–999) are sent only by rules with *Warnings* on, which is off by default, with the subject *Warning*. For the
  other rules a warning counts as OK, so a failure that turns into a warning is its end.
- **The Notification manager** shows what nothing covers, the rules that reach nobody right now, and the sensors whose warnings no
  rule sends.
- **Pushover's priorities are a setting:** what a Low, Normal and High message is on the phone, up to Emergency, which repeats
  until it is acknowledged.

More: [deploy/README.md](../deploy/README.md#notifications-to-people) ·
[docs/notification-recipients-plan.md](notification-recipients-plan.md) · [docs/fix-run1-plan.md](fix-run1-plan.md) (§3)

### Logic

What PNMT does by itself when an event comes in, beyond notifying, under *Alerts → Logic*. A logic is *when → only if → then*,
and *when it's over*. There can be many, each on or off, run in the page's order.

- **After the notification rules:** the notification task hands each event over once it has decided every rule, so an alert never
  waits for a logic. A board shows a logic's box within about 16 seconds of the event.
- **When:** sensors, hosts or everything from an importance up, with exclusions; codes and ranges (`471, 473-479`) or a kind (not
  OK, failure, warning); when it starts or every event; text in the message; and whether a notification rule reached anybody.
- **Only if:** working hours, outside them, a closed day, weekdays and times; another sensor's state; *N times within M minutes*;
  *at least N of these sensors* failing now.
- **Then:**
  - a box on chosen boards, withdrawn when it's over;
  - a notice in the lounge, which the voices leave alone or may take up;
  - Pushover or e-mail to the day's responsible, a responsibility's owner, a person or a group. **With *fallbacks* on**, the
    plan's next steps and a stand-in are asked when nobody is available; with it off, only the first;
  - a notification address or webhook, an event on a Simple sensor, acknowledging the sensor, a checklist run, a Redmine ticket.
- **While it lasts** (the default): one problem is one box and one push. The sensor's next event that no longer matches closes it,
  withdraws the box and tells the same people it's resolved. A wait (*only if it lasts 5 minutes*) keeps flapping quiet, and
  escalation tells the next one in the chain every N minutes until someone acknowledges.
- **Each time:** every match acts, with a cooldown.
- **Chains:** an event a logic writes reaches other logics only with *pass through* on. A circle is refused when saving, a logic
  never runs twice in one chain, and chains stop at three.
- **Every run is kept,** with why: who got the push and as what, which condition didn't hold, why nobody was reached. *Test* runs
  a logic against a past or a sample event without sending anything, or sends it for real with *[Test]*.
- **Safe by default:** at most 30 runs an hour per logic, six lounge notices an hour, and the system sensor *Logic* warns (939)
  when a logic reached nobody, failed, was throttled or looped. Saving a logic needs each of its actions' own rights.
- **Read over MCP and by Cookie;** neither changes a logic.

More: [docs/logic-plan.md](logic-plan.md)

---

## Servers and the network

### Windows servers and PCs

For Windows Server 2016 to 2025, and Windows 10 Pro and 11.

- **One executable, joined with a token from the UI.** It reports over a WebSocket on PNMT's own port, so there is nothing to open.
- **What it reports:**
  - the system, hardware and network in detail;
  - services, grouped by who signed them;
  - every way in (RDP, WinRM, SMB, SSH, remote tools and so on), with the firewall;
  - every admin login and the failed ones;
  - the event log's errors;
  - changes, in readable form.
- **Diagnostics** (ping and DNS sets) run on the servers on a schedule or by hand. Each assignment is a sensor of its own.
- **PowerShell scripts from PNMT** run only where a local administrator allowed them. They run as accounts whose passwords never
  reach PNMT, or reach it only encrypted to the server.
- **Conditions, on the server's *Settings* tab:** bursts of failed logins (454 / 954), critical event log entries (453 / 953) and
  logins (455 / 955) are each off, a warning or a failure.
- **Alarms last until acknowledged:** what a condition raises keeps the sensor bad until someone with *Monitoring: Acknowledge*
  acknowledges it, on the server's *Overview* or *Events* tab. A repeat adds to the open alarm.
- **Login warnings** (off by default): successful or failed logins, of chosen kinds (remote, console, network), by every account or
  admins only, except named accounts and source networks. PNMT's own script runs never raise one.
- **Defaults for new servers** on *Admin → Servers → Defaults*, copied at the join. *Apply to existing servers…* previews each change
  first.
- **Reboots from PNMT,** where the agent's window allows them (off by default): at the server's next allowed time, or within a
  minute. A reboot that waits can be cancelled in PNMT or on the server.

More: [deploy/README.md](../deploy/README.md#windows) · [docs/windows-sensor-plan.md](windows-sensor-plan.md) ·
[docs/fix-run1-plan.md](fix-run1-plan.md) (§5, §7)

### Linux servers

For Debian 12 and 13, and also Proxmox VE and Ubuntu LTS.

- **One binary, installed with one line copied from PNMT.** It is downloaded from PNMT itself and checked by its SHA-256, and runs
  as a systemd service with a command line.
- **What it reports,** in Linux terms:
  - updates;
  - services, with timers and cron;
  - sshd and every other way in;
  - logins and sudo, from the journal;
  - the journal's errors.
- **Every `authorized_keys` file,** watched within seconds (see [the SSH key manager](#the-ssh-key-manager)).
- **Bash scripts** run as named accounts, only where root allowed them.
- **Conditions, alarms, login warnings and defaults** as on Windows (464 / 964, 463 / 963, 468 / 968; logins remote, console,
  sudo and su, SFTP), plus unregistered SSH keys (465 / 965) and security updates pending for more than N days (462 / 962), which
  last while they are pending.
- **Reboots from PNMT,** as `config.yaml` allows them: **on by default, at 04:00 server time,** or at other times and days, or at any
  time. A reboot that waits can be cancelled in PNMT or on the server.

More: [deploy/README.md](../deploy/README.md#linux) · [docs/linux-sensor-plan.md](linux-sensor-plan.md) ·
[docs/fix-run1-plan.md](fix-run1-plan.md) (§5, §7)

### OS updates on Linux servers

- **A daily `apt-get update`** runs at a fixed time per server inside a window, also while PNMT is unreachable. Each server then
  reports every pending package, with its versions, its origin, and whether it is a security update.
- **Installing from PNMT:** `apt-get upgrade --with-new-pkgs` or `apt-get full-upgrade`, run non-interactively and keeping your
  configuration files.
  - The dialog lists what would be removed, and the server refuses if that changed since you looked.
  - PNMT sends only the kind and the mode, and the agent builds every command line itself.
- **A run can't be broken:** it runs in a systemd unit of its own and is never killed midway, also when the agent restarts or the
  connection is lost.
  - Every run has its full log, live and downloadable.
  - Upgrades someone ran on the server show up too.
- **The high-risk check** (optional) flags pending updates that fix vulnerabilities exploited in the wild, among the top 1 % of
  EPSS, or rated critical by the distribution.
  - It downloads the public sources whole: Debian's and Ubuntu's trackers, CISA's KEV and FIRST's EPSS. Nothing about the fleet
    leaves PNMT.
  - A finding turns the server's sensor bad until the update is installed, or someone acknowledges it for 1, 7 or 30 days.
- **The switches** (OS updates, high-risk alerts, failed-upgrade alerts) are on the server's *Settings* tab, with what `config.yaml`
  allows. *Admin → Servers → Defaults* sets them for new servers.
- **A reboot the upgrade needs** can be asked for on the tab, for the server's next allowed time. PNMT restarts no service.
- **Rollouts over many servers** (*Servers: Run*), on *Admin → Servers → Rollouts*: an upgrade or a full upgrade in waves, after a
  preview of each server's packages and removals.
  - A canary first, then waves; each server is checked after its run (it ended, it stays stable, its state, its services).
  - The rollout pauses at the first failure by default, and reboots only the servers that need it, at their next allowed time.
  - Never together with an agent update on the same server.
- **The dashboard's *OS updates* card** sums it up: the servers with updates, the security updates, the high-risk ones, failed runs
  and stale lists.

More: [deploy/README.md](../deploy/README.md#os-updates-on-linux-servers) · [docs/linux-os-updates-plan.md](linux-os-updates-plan.md) ·
[docs/fix-run1-plan.md](fix-run1-plan.md) (§8.4)

### The SSH key manager

- **Each key has a name and belongs to a user,** so PNMT shows whose key let whom in.
- **A key nobody registered** raises an alarm, which lasts until someone acknowledges it.
- **A departing colleague's keys** are removed from every server in one step, wherever the server's own
  `/etc/pnmt-agent/config.yaml` allows it.

### The agents' versions

- **PNMT chooses which version each platform's agents get:** its own by default, or another release, which can be fetched from
  GitHub or uploaded for a PNMT without internet.
- **Both agents update from PNMT** with `update`. The download is checked against PNMT's signed manifest.
- **They roll back automatically** when the new version doesn't run within 30 seconds, and by hand with `update --rollback`.
- **Updates from PNMT, only where the server allows them:** `agent_update.remote` in Linux's `config.yaml`, or the *Remote* tab of
  the Windows window, both off by default.
  - ***Update to x.y.z*** on the server's *Agent* tab (*Servers: Manage*) starts a rollout of that one server, and shows its steps
    and outcome.
  - **Rollouts** update many servers' agents in waves, on *Admin → Servers → Rollouts* or from a selection in the servers list: a
    canary, then waves of 5 with 2 at a time, each server back on the new version and stable for 10 minutes before the next. The
    version is pinned at the start; by default the rollout pauses at the first failure or rollback.
  - **A rollout is one kind,** agent updates or OS updates, and a server is in one running rollout at a time. Its page shows the
    waves, each server's state and the timeline, live.
- **Elsewhere only the server starts an update.** Choosing a version only changes what the next update installs.

More: [docs/agent-update-plan.md](agent-update-plan.md) · [docs/fix-run1-plan.md](fix-run1-plan.md) (§8)

### MikroTik routers

For RouterOS 7.13 or later.

- **Status and events from a read-only user.** One pasted join script creates the `pnmt` user, which may read but not change
  anything.
- **Polled every 5 minutes by default:** *Poll every* takes 1, 5, 15 or 60 minutes, or anything up to 24 hours. Each poll opens one
  SSH session and closes it (*WireGuard only* routers have none). The *Setup* tab and the status strip show how long the last one took and when the next comes.
- **Configuration backups with diffs:**
  - on a schedule of their own, or off;
  - optionally encrypted one way with an age key that never reaches PNMT.
- **Updates and remote commands:**
  - updates: download and reboot, or RouterOS's own install;
  - both run over SSH, or through PNMT's own WireGuard tunnel for routers behind NAT (`./init.sh --wireguard`);
  - the router admin's password is typed only for an update or a command run as the admin, and is never stored.
- **Security advisories:** MikroTik's release feed is read hourly. A router running a release older than one that fixes a critical
  security issue raises an alert.
- **Custom WireGuard tunnels** give technicians WinBox and SSH access to the routers.
- **Logins:** WinBox, WebFig, the API, SSH and the console, on the router's *Access* tab and watched by
  [the access watch](#the-access-watch).
- **Login warnings** (off by default), in the router's settings: successful or failed logins, by way, except named accounts and
  source networks, raise a warning (944) or a failure (444). The alarm lasts until someone acknowledges it on the router's *Events*
  tab. PNMT's own logins never raise one, and *WireGuard only* routers have no log to read.

More: [deploy/README.md](../deploy/README.md#mikrotik-routers-and-wireguard) · [docs/mikrotik-plan.md](mikrotik-plan.md) ·
[docs/mikrotik-backup-plan.md](mikrotik-backup-plan.md) · [docs/mikrotik-join-options-plan.md](mikrotik-join-options-plan.md) ·
[docs/fix-run1-plan.md](fix-run1-plan.md) (§6)

### The network map

How the MikroTik routers, the hosts and the servers are connected, under *Monitoring → Network map*.

- **A scan reads what the routers see,** one router at a time, as the read-only `pnmt` user. It reads the interfaces with their
  links and SFP modules, the bridges and VLANs, the MAC table, the neighbors (MNDP, CDP, LLDP), ARP, the DHCP leases, the tunnels
  and the Wi-Fi clients. Nothing on a router changes.
- **Scheduling:** scans start by hand, for all routers, a location or one router, or on a schedule (every 14 days by default, once
  turned on).
- **PNMT suggests connections,** each with its evidence and a confidence:
  - routers that see each other;
  - WireGuard peers and tunnels between routers;
  - a server's MAC alone on a port;
  - Wi-Fi clients;
  - hosts behind a switch.
- **One cable is one suggestion,** however many VLANs run over it: VLAN interfaces and bridges count for their physical port.
- **Skip rules** leave rows out of the suggestions: by router or location, interface, type, VLAN, evidence or MAC prefix. Before
  saving, the form previews what a rule would change.
- **A person makes a suggestion a connection,** with a type (*BASE-T 1G*, *DAC 10G*, *Fiber SMF 10G*, *WireGuard* and so on). A
  connection the scans no longer see is marked, not deleted.
- **The map:**
  - the routers, and the hosts of chosen locations;
  - top-level locations as circles;
  - lines that grow with the speed;
  - routers stay where someone placed them.
- **Network interfaces:** the MACs the routers see, where each is attached, and the server adapter, router port or host each is
  matched to. PNMT discovers interfaces, not hosts.
- **Over MCP,** an AI client can ask for the path between two devices, its slowest hop and its single points of failure.

More: [deploy/README.md](../deploy/README.md#mikrotik-routers-and-wireguard) · [docs/network-map-plan.md](network-map-plan.md) ·
[docs/network-map-positions-plan.md](network-map-positions-plan.md) ·
[docs/network-suggestion-rules-plan.md](network-suggestion-rules-plan.md)

---

## Knowledge and the team

The team's own pages are in the menu group *Operations*, directly after *Overview*: *Checklists*, the *Availability plan* and
*Responsibilities*.

### Locations

- **Locations nest:** a site, its rooms, a rack. Each location gathers its hosts, on a page of its own.
- **Fields an Admin defines:** Markdown above all. A field can be inherited by sub-locations or marked sensitive.

More: [docs/locations-knowledge-plan.md](locations-knowledge-plan.md)

### The knowledge base

- **Pages** (`KB-42`) have tags, a status, and an edit history with diffs.
- **Folders and books, if you want them:** folders with subfolders and colours in a column beside the pages, and books with
  folders of their own. Pages move by drag and drop. Search always looks in all of them.
- **Linked to the rest of PNMT:** pages link to locations, hosts and sensors, and to each other, both ways. A map shows how pages,
  locations, hosts and sensors are connected.
- **Found** by the global search and a full-text search.
- **One editor for both pages and location fields:**
  - a visual editor, with VS Code's behind a switch;
  - images and files pasted in;
  - Mermaid diagrams and charts.
- **Social:**
  - the newest changes of two weeks are on top;
  - people like pages, and record that a page solved their problem;
  - a page's authors hear of it by e-mail if they want.
- **Marks:** a page says when it was written mostly with AI. A page marked sensitive never reaches any AI.
- **AI suggests tags,** only for pages a person declared free of credentials and personal data.
- **The files** lie in a folder on the Docker host, and are in the backups.

More: [deploy/README.md](../deploy/README.md#uploaded-files) · [docs/locations-knowledge-plan.md](locations-knowledge-plan.md) ·
[docs/knowledge-base-extensions-plan.md](knowledge-base-extensions-plan.md)

### Git repositories

Repositories of any git host, fetched into PNMT, browsed there, and Markdown files that become knowledge base pages. It is off until
the git service runs: `./init.sh --repositories`, then `docker compose up -d`. *Admin → Git repositories*.

- **SSH or HTTPS:**
  - SSH with a key pair per repository, made by PNMT; you add its public key as a read-only deploy key;
  - HTTPS public, or with a user name and a password or token;
  - for a server of your own, certificate verification can be skipped per repository.
- **Host keys:** GitHub's, GitLab.com's and Bitbucket's are built in. Any other host's key is shown with its fingerprint and trusted by
  a person.
- **Fetched every 24 hours** by default, every 5 minutes at the shortest, and *Fetch now*. A repository can also fetch only by hand.
- **Its own container:** git runs in `pnmtd-git`, which has no database, no key ring and no `.env`. Its volume holds the copies and the
  credentials, and the list shows how much it uses and how much is free.
- **Browse:** folders, files, a folder's README, Markdown rendered, code highlighted, images shown.
- **Linked pages:** a knowledge base page whose content is a Markdown file, and whose title is its first heading.
  - Both follow the file on every change, as a revision by the repository, and can't be edited in PNMT.
  - Tags, the summary, the status and links stay editable. Unlinking makes it an ordinary page again.
  - A file that goes leaves the page with its text, set to *Needs review*. Credentials in a file mark the page sensitive.
- **Alarms:** the system sensor *Git repositories* (431 when fetches keep failing, 432 when the git service doesn't answer or its volume
  is nearly full).

More: [deploy/README.md](../deploy/README.md#git-repositories-optional-off-by-default) · [docs/git-repositories-plan.md](git-repositories-plan.md)

### Responsibilities

Who owns which area of work, under *Operations → Responsibilities*. They are information only: nothing in PNMT changes because of
them, unless a [checklist](#checklists) is assigned to one.

- **Each responsibility has:**
  - a responsible and a deputy;
  - a long description, written as a knowledge base page is;
  - links to pages, locations and hosts, which then show it;
  - with Redmine, the projects and trackers each person handles.
- **A global responsible and deputy** cover what nothing else does.
- **The escalation order:** responsible, deputy, global responsible, global deputy. When someone is missing, the next one moves up.
- **The list:** a colour each, sortable by any column. A *Links* tab shows every link, the hosts and locations nobody owns, and
  changes many links at once.
- **The Overview** draws them on a map with their people and what they link. It is arranged by hand or with *Arrange* (a circle,
  clusters, a grid) for everyone, with notes.
- **Read over MCP and by Cookie.** Over MCP, everything *Responsibilities: Edit* can change on the page can be changed too.

More: [docs/responsibilities-plan.md](responsibilities-plan.md) ·
[docs/responsibilities-extensions-plan.md](responsibilities-extensions-plan.md) ·
[docs/responsibilities-mcp-and-map-plan.md](responsibilities-mcp-and-map-plan.md)

### The availability plan

It works like a team's Excel plan, under *Operations → Availability plan*.

- **A row per day,** with the responsible, the fallback, a comment and notes, and a mark for each of the day's responsible's
  checklist runs.
- **Count columns** such as *On site* and *Remote*, red below their minimum.
- **A column per person,** with the types you define: on site, home office, vacation, holiday, work travel, compensation.
- **Editing:** everyone in the plan edits their own column. *Fill* writes each person's usual week ahead, and a nightly fill keeps
  it filled.
- **The Status tab:**
  - days without a working responsible, and days below a minimum;
  - vacation days, and the share of days on site;
  - each person's days as responsible against their share;
  - a year calendar of the office, and who is away in the next 14 days;
  - CSV downloads for Excel;
  - the day's responsible's [checklists](#checklists) done, late and missed.
- **It routes messages:** notification rules to *the responsible* and Cookie's reminders follow it. Outside working hours, Cookie
  reaches nobody. The working hours and holidays live here.
- The day's responsible can have a name of your own, such as *Hero*.

More: [docs/cookie-plan.md](cookie-plan.md) (where it began) · [docs/availability-extensions-plan.md](availability-extensions-plan.md)

### Checklists

Routines that are set up once and done often, such as the day's responsible's morning and evening checks, under
*Operations → Checklists*. Every fill-out is a *run*, kept with who ticked what and when.

- **A checklist is sections of items.** An item is a *Check*, a *Value* (a number with a unit and a range: outside it is a
  problem) or a *Text*. Each has help, a knowledge base page beside it, *required*, *N/A allowed*, and a photo (none, optional or
  required).
- **Every save is a revision.** A run keeps the one it started with, and a reworded item keeps its history.
- **Making them:** an editor with a preview, *Duplicate*, *Import from a page* (its headings and task lists), *Archive* (and
  restore), and *Print* for a clipboard in the server room.
- **Linked** to pages, hosts, locations and responsibilities, whose *Checklists* panels offer *Start*.
- **Filling one,** on a phone first, saved at once. Several people can fill one run, and each tick names its person.
  - Each item is done, N/A with a reason, or a problem with a note, and takes a one-line comment and a photo.
  - Required items block *Complete…*, which shows a summary first and takes a handover note for whoever is next.
  - Completed after its deadline, a run is *late*; a missed run can still be completed.
- **Assignments say who fills it and when:**
  - the day's responsible from the availability plan (then its fallbacks), a responsibility (its escalation order), a person, a
    group's members who work that day, or anyone; a stand-in when nobody is there;
  - at the start or the end of the working day, at a time on chosen weekdays, weekly, monthly, or when needed;
  - no run on closed days, unless the assignment says *also on closed days*.
- **When a run isn't done,** its person gets an e-mail before the deadline and at it, and the next one in the chain is told after
  30 minutes by default, one at a time, in working hours. The checklist's owner hears of problems.
- **A sensor per scheduled assignment,** a warning by default or a failure: overdue, missed, done with problems, through the team's
  notification rules. *Acknowledge* closes it with a note.
- **Seeing it:**
  - *Today*: your runs, everyone's, and *Start*;
  - every run, filtered and as CSV, and a checklist's history of revisions;
  - a checklist's calendar of its runs (morning and evening as two rows), and each item's history: a value as a line with its range,
    a check as a row of outcomes;
  - the shift log: a day per row, with the day's responsible, its runs and the handover notes. The last handover note shows at the
    top of the next run;
  - a line on your dashboard and in Cookie's *Needs you*, the board element *Checklists today*, and the knowledge map;
  - the search, for checklists and for a day's runs (`morning 28.11.`, `yesterday`).
- **Without a right,** a run's assignee (or a member of its group) sees and fills it, and sees *Checklists* in the menu while a run of theirs is due today.
- **Read over MCP and by Cookie.** Over MCP, *Checklists: Edit* changes checklists and assignments too. No tool fills a run: a
  checklist's worth is that a person looked.

More: [deploy/README.md](../deploy/README.md#checklists) · [docs/checklists-plan.md](checklists-plan.md)

### Licences & services

What IT pays for. It is off by default and turned on with `Licenses__Enabled=true`.

- **Licences, services and hardware.** Services include cloud, hosting, internet lines, phones, support contracts and domains.
- **What each item records:**
  - keys, encrypted and shown on request;
  - seats, prices, billing and terms;
  - ends of life and reviews;
  - owners, cost centres, locations and documents.
- **Sensors:**
  - an item on a host is a sensor there;
  - an item on no host needs none, and its owner is told by e-mail when it goes bad, before its date, when it renews by itself,
    and when a review is due.
- **Costs:**
  - each billing period's charge is recorded, and the coming months are forecast;
  - costs by category, provider, cost centre, location, host or owner;
  - what comes up, month by month.
- **Linked sensors** show a service's support details where its outage is handled.
- **Read over MCP and by Cookie,** but never the keys or the documents.

More: [deploy/README.md](../deploy/README.md#licences--services-optional-off-by-default) · [docs/licences-plan.md](licences-plan.md)

### Boards

Monitoring dashboards for a wall.

- **A URL of their own** under `/pnmt-board/`, which a reverse proxy can expose without the admin UI, or the other way round.
- **Who sees a board:** anyone, without signing in, from the IPv4 and IPv6 networks it names; signed-in users from anywhere.
- **1 to 4 columns of elements,** for example:
  - failing sensors and hosts;
  - Redmine's overview, the newest tickets, and the tickets received and solved today;
  - Zabbix's problems and their history, and the open problems of chosen severities, worst first, with Disaster blinking;
  - the lounge, a clock, a note, who is on duty, today's checklists, expiring certificates;
  - a sensor's last message as large as fits;
  - an uploaded image or animated GIF.
- **A status bar** turns green, yellow or red by the board's own rules, and grey when it can't tell.
- **Fifteen themes,** picked from tiles. A board is set up on a full page with a live preview.
- **Messages:** a large message box (alert, warning, maintenance, information, all clear) goes to one or more boards, from
  *Admin → Debug* or from Cookie.

More: [deploy/README.md](../deploy/README.md#boards) · [docs/boards-plan.md](boards-plan.md) ·
[docs/board-messages-plan.md](board-messages-plan.md) · [docs/zabbix-open-problems-plan.md](zabbix-open-problems-plan.md)

### Roadboard

PNMT on the phone, for people on the road.

- **Its own path,** `/pnmt-road/`, which a reverse proxy can expose alone, with the admin UI internal.
- **An installable app** (PWA): it opens at once with the last data, never waits for a connection (a bar says *No connection*), and
  updates itself.
- **Page 1:** errors, warnings, Zabbix's open problems, Redmine's counts, who is on duty, the uplink, the hosts with errors, Cookie's
  and Seraph's summary line, and up to five Markdown texts; each switched on or off and sorted under *Admin → Roadboard*, each shown
  only with its area's right.
- **One status line** for everyone on the road, set by a person or by Cookie, and shown only while it is set.
- **A message to a board** from the phone, to the boards and of the kinds the admin allows, for people with *Boards: Message*.
- **Page 2, the availability plan:** the whole team read-only; one's own days (and the near past) and one's own notes editable, if
  allowed.
- **Connected by a one-time link** with a QR code; mail scanners and previews can't use it up. Up to five devices per person, each
  removable; a removed phone logs out and deletes its data.
- **An app lock:** a 4-digit PIN, or the phone's fingerprint or face; the admin can require it.

More: [deploy/README.md](../deploy/README.md#roadboard) · [docs/roadboard-plan.md](roadboard-plan.md)

---

## AI, optional

All AI goes through [OpenRouter](https://openrouter.ai) with one key. Each part has a budget of its own, and every request is
logged with its cost. Outside text is screened for prompt injection first.

### AI proposals

- **Rules** for mails that no rule handles.
- **Ratings** of RouterOS releases.
- **Waiting for a person:** every proposal waits under *Decisions*.

More: [deploy/README.md](../deploy/README.md#ai-optional) · [docs/ai-operations-plan.md](ai-operations-plan.md)

### Cookie, the assistant

Cookie is off until `Cookie__Enabled=true`, and stays stopped until an admin starts it on *Admin → Cookie*.

- **The case book:**
  - a host's bad sensors and Zabbix problems are one case;
  - each watched Redmine ticket is a case too, with its timeline, deadlines and comments;
  - code keeps the ticket deadlines (a first answer within 4 working hours, an update every 14 days), with reminders and
    escalations. Every duty is off until it is switched on.
- **Cookie proposes, code decides:**
  - Cookie proposes Pushover messages and e-mails to people, tickets, notes on tickets, and notes on hosts and sensors;
  - code checks rights, limits, duplicates, mutes and suppressions;
  - **Seraph**, a second model, reviews everything that leaves PNMT or reaches people;
  - every action starts at *Propose* and waits for a person, until an admin sets it to *Auto*.
- **On the dashboard:** the overall state, and your personal summary of what needs you first.
- **The chat:**
  - ask Cookie or Seraph about what you may see;
  - with *Cookie: Instruct*, mute a host or suppress a kind of message;
  - an admin can give one message *powers*: Cookie then does what it asks, and Seraph can still stop it.
- **Learning from people:** people rate Cookie's decisions as *right* or *wrong*. Once a day, the ratings become lessons, and a
  lesson like "no e-mail about toner" becomes a rule that code enforces.
- **The big brother:** two strong models propose a fix for a problem nobody fixed for a working day. It is off until switched on.
- **The away watch:** a comment on a ticket whose assignee is away goes to the day's responsible or a chosen person, when Cookie
  judges that someone should act before the assignee is back.
- **Reads only,** through tools that check rights in code. It never reads a page or field marked sensitive.
- **Privacy:**
  - names, e-mail addresses and phone numbers become placeholders before anything leaves PNMT;
  - requests go only to zero-data-retention endpoints.
- **A budget of its own:** 30 USD a month by default. A round in which nothing changed costs nothing.

More: [deploy/README.md](../deploy/README.md#cookie-optional) · [docs/cookie-plan.md](cookie-plan.md) ·
[docs/cookie-powers-plan.md](cookie-powers-plan.md) · [docs/cookie-object-notes-plan.md](cookie-object-notes-plan.md)

### The access watch

It is off until an admin switches it on under *Admin → Cookie → Access*.

- **What is watched:**
  - the logins on servers with the agent, and sudo and su;
  - the logins on MikroTik routers;
  - sign-ins to PNMT, and MCP tokens.
- **Code compares each new login with the target's last 90 days.** What it has seen before stays quiet. What is new goes to
  Cookie, which judges it *normal*, *unusual*, *suspicious* or *alarming*, and code holds the verdict to the signals.
- **The contacts are told,** per verdict, by e-mail or Pushover, also outside working hours for what is alarming.
- ***Was this you?*** The account's owner gets an e-mail with a link. *No* makes the case alarming at once.
- **When Cookie can't judge,** code sends its own notice for a strong signal after 10 minutes.

More: [docs/cookie-access-plan.md](cookie-access-plan.md)

### The lounge

Cookie and Seraph, off duty, in one conversation that every signed-in user reads.

- **Two voices, each on its own model.** They talk about what happened lately, joke, disagree, and look things up when they argue.
- **Each has a conviction:** Cookie that a reboot is a fix, Seraph that nothing should change on a Friday.
- **Memory:** they remember and forget, with a half-life.
- **People join in** with *Lounge: Use*. Everyone can opt out of being talked about or e-mailed.
- **Running it:** it has Start and Stop of its own, a rhythm and a budget (10 USD a month by default).

More: [deploy/README.md](../deploy/README.md#cookie-optional) · [docs/lounge-plan.md](lounge-plan.md)

### The MCP server

It is off until `Mcp__Enabled=true`, at `/mcp`.

- **Your own AI client** (Claude Code, VS Code, Cursor) reads and works in PNMT with your rights, capped: never the admin flag, a
  *Manage* level, approvals or PNMT's settings.
- **Two tokens per person:**
  - read-only;
  - read & write, which lasts 12 hours and needs 2FA.
- **The tools** cover hosts, sensors, locations, the knowledge base, rules, mails, Redmine, Zabbix, routers, servers, the network
  map, responsibilities, checklists, licences and Cookie.
- **Deleting needs you each time:** a 10-minute window for at most 20 objects.
- **Nothing secret comes out:** no tokens, keys or passwords, and no page or field marked sensitive.
- **Everything is logged,** and 3 refused requests in 24 hours block the token and alert the admins.

More: [deploy/README.md](../deploy/README.md#mcp-optional) · [docs/mcp-plan.md](mcp-plan.md) ·
[docs/mcp-extensions-plan.md](mcp-extensions-plan.md)

---

## Integrations

### Redmine

- **The tickets of chosen projects in PNMT:**
  - an overview of the most important ones: urgent, unassigned, overdue, or linked to a failing sensor;
  - a search, and a page per ticket;
  - pages that open at once, from what PNMT read last, refreshed in the background.
- **Links:** tickets link to hosts, sensors, locations and knowledge base pages, whose panels list them. A failing sensor shows
  that someone is on it.
- **Read-only,** through one API key. Cookie's tickets and notes need a second key.

More: [deploy/README.md](../deploy/README.md#redmine-optional) · [docs/redmine-queue-outbound-plan.md](redmine-queue-outbound-plan.md)

### Zabbix

For Zabbix 6.0 or later.

- **What PNMT shows:**
  - the open problems, by severity and by host group or tag;
  - the hosts, and a page per host.
- **Zabbix hosts as sensors** of PNMT's hosts:
  - one fails from a chosen severity up, and notifies like any other sensor;
  - they are attached by hand, or in bulk from suggestions matched by name and address.
- **Read-only,** through an API token of a role that may call five methods.

More: [deploy/README.md](../deploy/README.md#zabbix-optional) · [docs/audit-redmine-zabbix-plan.md](audit-redmine-zabbix-plan.md) ·
[docs/zabbix-hidden-problems-plan.md](zabbix-hidden-problems-plan.md)

### 3rd Party Connectors

An outside system, such as a shop's back office, a ticketing system or a scheduler, runs one script (or one function in it) on one
server, with `POST /connector/v1/<slug>` and its key.

- **Arguments:** the admin exposes or fixes each argument, with patterns that must match the whole value.
- **Calling:**
  - the caller waits for the outcome, or takes a ticket;
  - each caller has one key, which can be shown again, and the networks it may call from.
- **Review:** the typesafe model can review every call against the connector's purpose and the admin's own questions.
- **Running:** calls are queued, one run per script and server at a time.
- ***Calls*** shows every call with its arguments, review, run and output.
- **The server's own policy stays final.**

More: [docs/connectors-api.md](connectors-api.md) (the API) ·
[deploy/README.md](../deploy/README.md#3rd-party-connectors) · [docs/connectors-plan.md](connectors-plan.md)

---

## Administration

### The admin UI

At `/pnmt-admin/`:

- **A dashboard** that answers "is anything wrong, and what exactly?" at a glance, with uptime bars for every host;
- **compact pages** for everything else, in light and dark, on a phone too;
- **a global search,** and the *Documentation* page: the sensor API, every status code and sensor type, and a guide per feature.

More: [docs/webui-migration-plan.md](webui-migration-plan.md)

### Users and rights

- **Groups and rights:** a level per area (such as *View*, *Edit* and *Manage*), or the admin flag.
- ***Monitoring: Acknowledge*** lets the people on call acknowledge sensors and alarms without changing them. *Edit* includes it.
- ***Checklists*** has *View*, *Run* (start and fill any run), *Edit* (checklists and assignments) and *Manage* (archive, delete,
  reopen, the settings). A run's assignee fills it without any right. The update gives it to no group.
- **Two-factor authentication** with any authenticator app.
- **Signing in:** the password at least every 30 days and the 2FA code once a day, both adjustable.
- **Lockout,** and recovery scripts on the server.

### The audit log

- **Every change, sign-in and refusal:** who, when, from where, and each field's old and new value.
- **Changes over MCP** are marked as such.
- **A *History* tab** on hosts and sensors, and a CSV export.

More: [docs/audit-redmine-zabbix-plan.md](audit-redmine-zabbix-plan.md)

### The outbound log

Everything PNMT sends, under *System health → Outbound*.

- **Notifications:** every e-mail, Pushover message and webhook, with what it was for.
- **Redmine calls,** and what is going out right now.
- **Details:** each record opens with the request and the answer. PNMT's own secrets are masked.

More: [docs/redmine-queue-outbound-plan.md](redmine-queue-outbound-plan.md)

### Operations

- **One image and PostgreSQL,** run with Docker compose from the `deploy/` folder.
- **Scripts** for backup, restore, update and users.
- **Behind a reverse proxy:** Caddy, nginx or Traefik.

More: [deploy/README.md](../deploy/README.md) · [deploy/UPGRADING-1.0.md](../deploy/UPGRADING-1.0.md) (from v0.12)
