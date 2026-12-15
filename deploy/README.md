# Deploying PNMTD

The production stack: the published image `uisach/pnmtd` and PostgreSQL, in two containers with named volumes, and a folder on this host for uploaded files. Hundreds of applications report to it, so the address they use must stay the same across updates.

Nothing here builds from source. To debug on a laptop, use `../start.sh` instead.

**Upgrading from v0.12 (two containers, SQLite)?** Read [UPGRADING-1.0.md](UPGRADING-1.0.md) first: `./init.sh`, then `./upgrade-1.0.sh --legacy <old folder>` instead of `docker compose up`.

## First run

```sh
git clone https://github.com/muqiuq/PNMTD.git /srv/pnmtd
cd /srv/pnmtd/deploy

./init.sh --url https://pnmt.example.com   # writes .env with generated secrets
docker compose up -d
./info.sh
```

`init.sh` writes `.env` with mode `0600`. It contains every setting from [.env.example](.env.example), a generated database password, and the password of the first admin, which `init.sh` prints once. It also creates the folder for uploaded files, `files/` ([Uploaded files](#uploaded-files)).

`init.sh` refuses to overwrite an existing `.env` unless you pass `--force`:

- The secrets exist only in that file.
- The admin password is read only once, while the database has no users.
- `--force` keeps `PNMTD_DB_PASSWORD`, because the database keeps the password it was created with.

## The stack

| Container | What | Published |
|---|---|---|
| `db` | PostgreSQL 18 | nothing |
| `pnmtd` | the sensor API, the monitoring tasks and the admin UI | `PNMTD_PORT` (5001) → 8080, on `PNMTD_BIND_ADDRESS` (0.0.0.0) |
| | the UDP listener for IoT nodes | `PNMTD_UDP_PORT` (5028/udp), on `PNMTD_UDP_BIND_ADDRESS` (0.0.0.0) |
| `pnmtd-wg` | the WireGuard gateway for MikroTik routers, only with `COMPOSE_PROFILES=wireguard` | `PNMTD_WG_PORT` (51820/udp), on `PNMTD_WG_BIND_ADDRESS` (0.0.0.0) |
| `pnmtd-git` | the git service for Git repositories, only with `COMPOSE_PROFILES=repositories` | nothing: port 8081 on the `git` network only |

`pnmtd` runs hardened:

- As a non-root user, with a read-only root filesystem and every capability dropped.
- PING sensors use unprivileged ICMP sockets (`net.ipv4.ping_group_range`), so no capability is needed.

Startup and migrations:

- `pnmtd` starts once `db` is healthy.
- `pnmtd-wg` is healthy once `wg0` is up and its SOCKS port answers; it waits for the app's migrations first.
- A new release applies its own database migrations as it starts.
- It refuses to start on a database that a newer release has migrated.

Local changes to the stack go into `docker-compose.override.yml`. Git ignores that file, so `git pull` can replace `docker-compose.yml`.

## Everyday operation

| Command | What it does |
|---|---|
| `./info.sh` | Shows whether it is running and healthy, what it runs, how it is reached, and what needs attention |
| `./info.sh --quiet` | Exits 0 when it is running and healthy, for monitoring |
| `./update.sh` | Takes a backup, then pulls and recreates the containers; creates the files folder if it is missing |
| `./update.sh --tag v1.0.1` | Pins another release first |
| `./backup.sh` | Writes a backup folder to `backups/` |
| `./backup.sh --keep 14` | …and deletes all but the newest 14 |
| `./backup.sh --no-files` | …without the uploaded files, for a host that backs up their folder itself |
| `./restore.sh <folder>` | Restores a backup, here or into a fresh deployment |
| `./restore.sh <folder> --force` | …and replaces what the files folder holds |
| `./add-user.sh <name> [--groups <group,group>] [--admin]` | Adds a user, and shows a temporary password once. The rights come from the groups (*Operators* and *Viewers* to start with), or every right with `--admin` |
| `./list-users.sh` | Lists the users: admin or their groups, state, 2FA, passkeys, lockout, last sign-in |
| `./reset-password.sh <name>` | Gives a user a new temporary password, ends their sessions and lifts a lockout |
| `./reset-password.sh <name> --unlock-only` | Only lifts a lockout |
| `./reset-totp.sh <name>` | Turns a user's 2FA off (a lost authenticator), ends their sessions and lifts a lockout |
| `./reset-passkeys.sh <name>` | Removes all of a user's passkeys and security keys (a lost key or phone), ends their sessions and lifts a lockout |
| `./upgrade-1.0.sh --legacy <dir>` | Moves a v0.12 installation here, once ([UPGRADING-1.0.md](UPGRADING-1.0.md)) |
| `docker compose logs -f pnmtd` | Shows the app's log |
| `docker compose exec pnmtd pnmtd help` | Shows the app's command line (database, import, users) |

**Users** sign in at `/pnmt-admin/`:

- **Rights:** a user is an admin, with every right and alone managing users and groups, or has what their groups give: a level in each area (Monitoring *View*, *Acknowledge* or *Edit*, Mail *Read*, Redmine *View* or *Link*, Zabbix *View* or *Details*, Servers *Manage*, Checklists *Run*, …), listed with what each allows under *Documentation → Groups and rights*. The update to 1.4 made the old roles into the groups *Operators* (what *User* could do) and *Viewers* (what *Viewer* could). *Admin → Groups* changes them or adds others.
- **What PNMT sent** (*Admin → System health → Outbound*): every e-mail, Pushover message and webhook, simulated ones too, with its headers, its body, the provider's answer and an e-mail's SMTP conversation; and every call to Redmine. Two logs, the newest `Outbound__KeepNotifications` (10,000) notifications and `Outbound__KeepRedmine` (1,000) Redmine calls, each body cut at `Outbound__MaxBodyKiB` (256). PNMT's own keys are masked (Redmine's keys, Pushover's app token, the SMTP password, a Pushover user key but for its last 4 characters); webhook URLs are kept as they are. Admins only (*System: Manage*). They are in the backups.
- **The audit log** (*Admin → Audit log*) records every change, sign-in and refusal: who, when, from where, and each field's old and new value (never a secret's). It keeps `Audit__KeepDays` (400) days and at most `Audit__MaxEntries` (500,000) entries; *Download CSV* exports what the filters show. A host's or sensor's *History* tab shows its own.
- **Temporary passwords:** a password from `add-user.sh` or `reset-password.sh` is valid for 7 days and must be changed at the first sign-in. With `--password-stdin`, the first line of standard input is a permanent password of your choice.
- **Two-factor authentication (TOTP):** every user can turn it on under their account, with any authenticator app (Aegis, Google or Microsoft Authenticator, Bitwarden, 1Password, …). The app shows the instance as `PNMT (<Identity>)`, or as `Auth__TotpIssuer`.
  - `Auth__TotpPolicy=Optional` (the default) suggests it after each sign-in without it. `RequiredForAdmins` and `Required` allow nothing else until it is set up, from the next request on, sessions that are already open included.
  - `./info.sh` warns about admins without it.
  - There are no recovery codes. Someone who lost their authenticator asks an admin, who uses *Reset 2FA* in the user list or `./reset-totp.sh <name>` on the server.
- **Passkeys and security keys** (YubiKeys and other FIDO2 keys, phones, Windows Hello, Touch ID): every user can add up to `Auth__MaxPasskeys` (5) under *Account → Security*. They need PNMT's address: `PublicBaseUrl` with https (or `Auth__Passkeys__RpId` and `Auth__Passkeys__Origins`). A passkey is bound to that host name, so changing it later makes the passkeys unusable (they must be added again). Without either, passkeys work only on `localhost`.
  - `Auth__SignInFactors` says how the factors combine: `PasswordAndOtpOrPasskey` (the default: the password, then the code or a passkey), `PasswordAndOtpAndPasskey` (all three), `PasskeyAndOtp` (a passkey and the code; the password only until the first passkey is added), `PasswordAndOtpOrPasskeyOnly` (the password and the code, or a passkey alone). A factor a user hasn't set up isn't asked for, unless a policy requires it.
  - `Auth__PasskeyPolicy` (`Optional`, `RequiredForAdmins`, `Required`) works like `Auth__TotpPolicy`: a required passkey must be added before anything else.
  - A passkey alone (the first factor) must verify the user with a PIN or biometrics. A security key without a PIN (or an old U2F key) works as the step after the password only.
  - Someone who lost their key asks an admin, who uses *Reset passkeys* in the user list or `./reset-passkeys.sh <name>` on the server.
- **Lockout:** 5 failures in a row, wrong passwords, wrong 2FA codes and failed passkeys alike, lock an account for 5 minutes, then 10, 20, 40 and at most 60. An admin unlocks it in the UI, or anyone on the server with `./reset-password.sh <name> --unlock-only`.
- **A lost admin password, authenticator or passkey:** `./reset-password.sh <name>`, `./reset-totp.sh <name>` or `./reset-passkeys.sh <name>` on the server.

**Scheduled backups** (cron, daily at 03:30):

```
30 3 * * * /srv/pnmtd/deploy/backup.sh --quiet --keep 14 >>/srv/pnmtd/deploy/logs/backup.log 2>&1
```

A backup folder holds three files, and a fourth with Git repositories:

- `database.pgdump`, made with `pg_dump --format=custom`.
- `keys.tar.gz`, the Data Protection keys. Without them, sessions end and the 2FA secrets can no longer be read.
- `files.tar`, the folder of uploaded files, taken after the database and uncompressed (images and documents are compressed already). Uploads in between are only extra files, listed as unknown after a restore. A file the daily cleanup (7 days after it was marked deleted) or an Admin removes while the backup runs may be named by the dump and missing from the tar: the cleanup's are marked deleted and expected; an Admin's delete of those minutes shows as missing until it is deleted again. `--no-files` leaves it out.
- `git-secrets.tar.gz`, when the git service's volume exists: its `secrets/` folder, each repository's SSH key pair, password and pinned host key (*Git repositories* below). The copies of the repositories are not in it; the next fetches clone them again.

The folder is `0700` and its files are `0600`, because they hold password hashes. A backup does not include `.env`; keep a copy of that somewhere else.

`./restore.sh` puts `files.tar` into the files folder as the app's user. The folder must be empty, or `--force` replaces its contents; it refuses before it changes anything else. A backup without `files.tar` (an older one, or `--no-files`) leaves the folder as it is.

A **new PostgreSQL major version** means `./backup.sh`, the new image in `docker-compose.yml`, then `./restore.sh`. Never just change the tag on the old volume.

## Behind a reverse proxy

- **Path prefixes:** forward every path unchanged, with no prefix stripped or added. The app needs `/event/`, `/read/`, `/api/` and `/pnmt-admin/` at the root of its host, `/pnmt-board/` for boards, and `/pnmt-road/` for the roadboard.
- **Settings:**
  - Set `Proxy=docker` in `.env` if the proxy runs in a Docker network, or else set it to the proxy's address. Without it, lockout, the audit log and the connectors' networks see the proxy's address instead of the client's.
  - `Proxy` takes a list too, comma-separated, of `docker`, addresses and networks (`Proxy=docker,10.0.0.5`). Each entry is checked at the start, and a bad one stops it with a message naming the entry.
  - **What a trusted range means:** `docker` trusts all of 172.16.0.0/12. A client that reaches PNMT's port directly from that range, not through the proxy, can claim any address in `X-Forwarded-For`, and with it pass a connector caller's networks. Behind a proxy on the same host, bind PNMT to `127.0.0.1` (below), or name the proxy's own address instead of `docker`.
  - With the proxy on the same host, set `PNMTD_BIND_ADDRESS=127.0.0.1`.
- **Sensor URLs:** they stay plain HTTP if they were before. The app never redirects them.
- **Restricting paths:** the app enforces sign-in itself. If you restrict paths at the proxy anyway, keep `/event/` and `/read/` open, and match them case-insensitively, because the app accepts `/EVENT/` too. The agents of servers (Windows and Linux) need `/agent/` as well.
- **Uploads:** pages and locations take images up to 2 MB and attachments up to 25 MB, and firmware images are uploaded too. A proxy needs a body limit above them: `client_max_body_size 32m;` (nginx, in the example below), `request_body { max_size 32MB }` (Caddy); Traefik has no limit by default. A proxy's own 413 is named as such in the UI. Admins can also upload an agent's file on *Admin → Servers → Versions* (up to 300 MB, for a PNMT without internet): only if you use that, raise the limit to `310m` for `/api/v1/agents/versions/`.
- **WebSockets:** the agents keep a WebSocket open on `/agent/v1/ws`, on the same address and port. Caddy and Traefik pass them as they are; nginx needs the `Upgrade` lines below and a `proxy_read_timeout` above the agents' 30 s ping. Pass the `Host` header on: agents sign the address they use, and PNMTD checks it against `PublicBaseUrl` or that header.

Each example below forwards one hostname to the app. For a proxy on the same host, set `PNMTD_BIND_ADDRESS=127.0.0.1` and `Proxy=docker`. Through the published port, the app sees requests coming from Docker's bridge, which `docker` trusts (172.16.0.0/12).

**Caddy:**

```
pnmt.example.com {
    request_body {
        max_size 32MB
    }
    reverse_proxy 127.0.0.1:5001
}
```

**nginx:**

```nginx
# The agents' WebSocket (map goes in the http block).
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

server {
    listen 443 ssl;
    server_name pnmt.example.com;
    # ssl_certificate …; ssl_certificate_key …;
    location / {
        proxy_pass http://127.0.0.1:5001;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_read_timeout 120s;
        client_max_body_size 32m;
    }
}
```

**Traefik:** add the labels to the `pnmtd` service in `docker-compose.override.yml`, and join Traefik's network:

```yaml
services:
  pnmtd:
    labels:
      - traefik.enable=true
      - traefik.http.routers.pnmtd.rule=Host(`pnmt.example.com`)
      - traefik.http.routers.pnmtd.entrypoints=websecure
      - traefik.http.routers.pnmtd.tls.certresolver=letsencrypt
      - traefik.http.services.pnmtd.loadbalancer.server.port=8080
    networks: [default, traefik]
networks:
  traefik:
    external: true
```

With Traefik, set `Proxy=docker`. The sensors' old `:5001` URLs keep working on the published port as long as `PNMTD_BIND_ADDRESS` is not `127.0.0.1`.

## UDP nodes

Small devices report over PNMT-UDP, a very low-data protocol on 5028/udp ([docs/udp-protocol.md](../docs/udp-protocol.md); the admin UI has the same documentation with live examples under *Admin → UDP nodes → Protocol* and on every node).

- **On by default.** The listener answers only valid packets from nodes defined in PNMT, so with no nodes it never answers anything. `Udp__Enabled=false` in `.env` turns it off; the port then stays published but closed.
- **The port.** `PNMTD_UDP_PORT=5029` in `.env` moves the published port and the listening port together. `PNMTD_UDP_BIND_ADDRESS` is separate from HTTP's bind address: HTTP is often bound to 127.0.0.1 behind a reverse proxy, UDP must be reachable from the devices.
- **Device ids.** A new node gets a random free id of 2 header bytes (1–65,535) unless one is entered. `Udp__DeviceIdBytes=1` in `.env` keeps ids at one byte (at most 255 nodes, the smallest packets); `4` uses the full 32-bit range.
- **No reverse proxy is involved.** Caddy, nginx and Traefik proxy HTTP; devices send straight to the published UDP port. Nothing needs TLS: every keyed suite authenticates.
- **Firewalls.** Docker's published ports bypass `ufw`, so 5028/udp is usually reachable as soon as the stack runs. A cloud security group still needs a rule for it.
- **Firmware uploads** go through the UI (Admin): images are stored in PostgreSQL and in every `./backup.sh`. A reverse proxy in front of the UI needs a body limit above the image size: the 32 MB of [Behind a reverse proxy](#behind-a-reverse-proxy) cover them.
- **Device keys are stored in plaintext**, like the sensor tokens: treat every backup as a credential. `./backup.sh` writes its folder 0700 and its files 0600. If a backup leaks, regenerate the nodes' keys in the UI.
- **Rootless Podman** with slirp4netns hides the devices' addresses (answers still arrive); pasta keeps them.
- `./info.sh` shows the listener's port; `docker compose exec pnmtd pnmtd udp node --server 127.0.0.1:5028 --id <id> --key <key>` runs a simulated device next to the server.

## MikroTik routers and WireGuard

PNMTD monitors MikroTik routers (RouterOS 7.13 or later) and backs up their configuration ([docs/mikrotik-plan.md](../docs/mikrotik-plan.md)). A router is added as a sensor of the type *MikroTik router*; its *Setup* tab shows a join script, which the router's admin pastes once. PNMTD then logs in as `pnmt`, a user that may read but not change anything.

- **Direct SSH works without any change here**: PNMTD connects to an address it can reach, as the read-only user. Enter PNMTD's address as the router sees it, so `pnmt` may log in from nowhere else.
- **WireGuard** lets routers behind NAT dial PNMTD; nothing has to be opened on them. It is off by default, because it needs a second service, a capability and an open port:
  - `./init.sh --wireguard` (or in `.env`: `COMPOSE_PROFILES=wireguard` and `WireGuard__Enabled=true`), then `docker compose up -d`.
  - The service `pnmtd-wg` is the same image, run as root with `NET_ADMIN` and `DAC_READ_SEARCH` only: it owns the interface `wg0` and its firewall, and reads the key ring (mounted read-only) to decrypt the tunnel keys. The app stays non-root, read-only and without capabilities.
  - It needs the WireGuard kernel module, built into Linux from 5.6 (`modprobe wireguard` on older kernels; rootless Podman needs it loaded on the host). Hosts without it (Synology DSM, some NAS) use Direct SSH.
- **Behind NAT or a router:** forward the external UDP port on the upstream router to `PNMTD_WG_PORT` on this host, and set `PNMTD_WG_EXTERNAL_HOST` (a DNS name is best) and `PNMTD_WG_EXTERNAL_PORT` in `.env`. Set there, they win over the admin page; *Admin → MikroTik & WireGuard* shows the endpoint in effect and where each part came from.
- **Firewalls:** the external port must be reachable from the routers. Docker's published ports bypass `ufw`; a cloud security group needs a rule.
- **The tunnel network** (default 10.253.0.0/16), the keepalive, the MTU and the management ports are set on the admin page. A change applies to new join scripts; the page lists the routers that need theirs pasted again.
- **Backups are credentials.** The database holds the routers' configurations (without secrets unless a router opts in) and the tunnel keys, encrypted with the key ring on `pnmtd-keys`. `./backup.sh` covers both, so a restored installation works with every router's old script.
- **The routers' configuration backups** ([docs/mikrotik-backup-plan.md](../docs/mikrotik-backup-plan.md)):
  - **Schedule:** each router exports on a schedule of its own: off, every few hours, daily (the default), weekly, monthly, or up to once a year. *Admin → MikroTik & WireGuard → Backups* sets what new routers start with, and *Routers → Backup settings…* changes many at once. With the schedule off, *Back up now* and the exports of updates and commands still take one.
  - **Encryption, one way, per router:** with a backup key set up once on the *Backups* tab, a router's backups are stored in the [age](https://age-encryption.org) format, which PNMT can write but not read. Only the public key (`age1…`) is on the server, so a copy of the database, or of a `./backup.sh` folder, reveals no encrypted configuration. A PNMT that is taken over can still read the routers' current configuration live; only their history is protected.
  - **The private key is yours alone:** keep two copies. Losing it loses every backup encrypted with it, and PNMT cannot help. Setting the key needs HTTPS.
  - **Reading encrypted backups:** in a router's *Backups* tab with *Load key…* (the key stays in that browser tab, for 15 minutes without use, and is never sent), or offline with the age tool (`apt install age`, Homebrew, or Windows builds from its site):

    ```sh
    age -d -i pnmt-backups.age-key router-20261113-0300-v12.rsc.gz.age | gunzip > router.rsc
    age -d -i pnmt-backups.age-key router-20261113-0300-v13.backup.age > router.backup
    ```

  - **Change detection** compares keyed digests, under a key in the key ring on `pnmtd-keys`. Restored without that volume, each router's next export counts as a change once.
- **The poll** (docs/fix-run1-plan.md §6.1): a router's *Poll every* is its sensor's interval, 5 minutes by default, from 1 minute to 24 hours. A stable offset of up to 10 % of it per router keeps routers added together from polling in the same tick. Each poll opens one SSH session (directly or through the tunnel) and closes it; nothing but the WireGuard tunnel stays up. The *Setup* tab and the status strip show the last poll's SSH time and the next poll.
- **Login warnings** (docs/fix-run1-plan.md §6.2), off by default, are set per router in its settings (*Monitoring: Edit*): Off, Warning (944) or Failure (444); successful and failed logins; the ways (all, once switched on); except accounts and source networks. Each outcome, account and source is one alarm, which lasts until someone with *Monitoring: Acknowledge* acknowledges it on the router's *Events* tab. **Never raised:** PNMT's own logins (`pnmt` from PNMT's address, succeeded or failed, and PNMT's admin jobs while they run), the log's first read, which is history, and a login read more than 24 hours (or two poll intervals) late. A login shows up to one poll late, and RouterOS's memory log holds 1,000 lines and loses them at a reboot, so a busy router can drop one. *WireGuard only* routers have no log: the setting is greyed out.
- **Updates and commands that change a router** take the router admin's password, typed for each run: PNMTD keeps it in memory while the run lasts and never stores it, so it can change no router on its own. The password is accepted over HTTPS only (`Proxy` in `.env` when a reverse proxy terminates TLS). Commands as `pnmt` (read-only) need no password; their text and output are kept as the router's history. From the server: `docker compose exec -T pnmtd pnmtd mikrotik run <router> --command '/ip address print'` (add `--admin admin --password-stdin` and the password on standard input to run as the admin).
- **Security advisories:** PNMTD reads MikroTik's release feed every hour (`Mikrotik__Advisories__*` in `.env`). A release whose changelog mentions a CVE or an exploit is assessed, by the AI too when it is on; when one rated critical is newer than a router's version on the same channel, the *RouterOS advisories* sensor reports 422 with the routers behind. *Admin → MikroTik & WireGuard* lists the releases, the *Routers* tab marks the routers, and a router's *Updates* tab highlights the security lines in the changelog.
- **The network map** (*Monitoring → Network map*, [docs/network-map-plan.md](../docs/network-map-plan.md)): a scan logs in to each router as `pnmt`, one at a time, and reads its interfaces, MAC tables, neighbors, ARP, DHCP leases, tunnels and Wi-Fi clients; nothing on a router changes. The schedule is off until someone turns it on in the *Scans* tab (then every 14 days at 02:00 server time by default). `NetworkMap__Enabled=false` stops all scans; `NetworkMap__Scan__*` sets each table's time and size limits and how long a scan waits for a busy router (see `.env.example`). From the server: `docker compose exec -T pnmtd pnmtd network scan <router> --raw` prints what a router returns, `pnmtd network status` the running and queued scans and the schedule.
- `./info.sh` shows the gateway's state and the endpoint; `docker compose exec pnmtd pnmtd wireguard status` the tunnels, `pnmtd mikrotik list` the routers.

## Servers with an agent

Servers report through PNMT's agent, on PNMT's address and port, and are managed on *Admin → Servers*. **Windows** servers and PCs run the PNMT sensor service ([docs/windows-sensor-plan.md](../docs/windows-sensor-plan.md)); **Linux** servers (Debian 12 and 13, also Proxmox VE and Ubuntu LTS) run the PNMT agent for Linux ([docs/linux-sensor-plan.md](../docs/linux-sensor-plan.md)). The settings are `Agents__*` in `.env` (`deploy/.env.example`).

- **The agents' files come from PNMT itself** (`/agent/v1/download/…`), so a server needs to reach only PNMT: PNMTD fetches the files of the version the agents get from the GitHub release `sensor-{version}` when first asked for, checks each against its `.sha256`, and keeps them in the volume `pnmtd-downloads` (in `sensor-{version}/`). GitHub's links, with the same hashes, are offered next to PNMT's.
- **Which version the agents get** is chosen per platform on *Admin → Servers → Versions* (docs/agent-update-plan.md): PNMT's own version by default, or another one, here or in GitHub's list of releases; one newer than PNMT after a warning. The tab also shows each file's state, fetches a version, deletes one, and lets admins upload a file. **Choosing starts nothing:** a server gets the version when its admin runs the update there, or, where the server allows updates from PNMT (*Windows* and *Linux* below), when someone with *Servers: Manage* presses *Update to x.y.z* on its *Agent* tab or a rollout takes it. Otherwise PNMT can start an update only through a script the server lets it run (`pnmt-agent update` in a script that runs as root does update the agent).
- **What the download folder keeps:** the chosen versions, PNMT's own, versions with an uploaded file (until deleted), and the newest `Agents__KeepVersions` (2) others; older ones are deleted and can be fetched again. GitHub's list comes from `Agents__ReleasesApiUrl`, derived from `Agents__AgentDownloadBaseUrl` for GitHub; set it empty for a mirror, and fetch a version by its number instead.
- **A PNMT without internet:** put the release's files (`pnmt-agent-linux-x64`, `pnmt-agent-linux-arm64`, `pnmt-sensor-x64.exe`, `pnmt-sensor-arm64.exe`, each with its `.sha256`) into a folder on the host and mount it instead of the volume, in `docker-compose.override.yml`:

  ```yaml
  services:
    pnmtd:
      volumes:
        - /srv/pnmt-agent-files:/var/lib/pnmtd/downloads:ro
  ```

  PNMTD serves only files that match their `.sha256`. `Agents__ServeDownloads=false` turns the download paths off (the dialogs then offer GitHub only).
- **Conditions and alarms** (docs/fix-run1-plan.md §5): a server's *Settings* tab sets each condition (bursts of failed logins, critical log entries, logins, and on Linux unregistered SSH keys and pending security updates) to off, a warning or a failure; a warning's code is the failure's plus 500 (454 → 954). What they raise is an alarm that keeps the sensor bad until someone with *Monitoring: Acknowledge* acknowledges it on the server's *Overview* or *Events* tab; only pending security updates (462/962) end by themselves, once installed. Ended alarms are kept `Agents__KeepAlarmsDays` (180) days. **Updating PNMT keeps each server's switches, *on* becoming *Failure*;** what changes is that 453/463, 454/464 and 465 no longer turn OK at the next heartbeat.
- **Defaults for new servers:** *Admin → Servers → Defaults* (*Servers: Manage*) holds, per platform, the conditions, the login warnings and, for Linux, the OS update switches that a joining server gets, copied. *Apply to existing servers…* sets the chosen panels on all of a platform's servers, a location's, or chosen ones, after a preview of each server's change; it is audited.
- **Reboots and agent updates from PNMT** (docs/fix-run1-plan.md §7, §8): PNMT asks, the server decides, as with scripts. *Reboot…* (*Servers: Run*) waits for the server's next allowed time, then `shutdown` gives the people logged on a minute's notice; a time missed by more than an hour waits for the next one, and a reboot that waits can be cancelled in PNMT or on the server. *Update to x.y.z* (*Servers: Manage*) runs the command line's updater outside the service, with the signed manifest and the 30-second rollback; the *Agent* tab shows its steps and outcome. Both are audited and in the agent log. An agent that doesn't announce them (`reboot.v1`, `update.remote.v1`) gets neither, and the buttons say why.
- **Rollouts** (docs/fix-run1-plan.md §8.4), on *Admin → Servers → Rollouts*, update many servers in waves: their agents or their Linux packages, never both in one rollout, and a server in one running rollout at a time.
  - **Who:** every rollout needs *Servers: Run*, as installing OS updates on one server; agent-update rollouts and their presets need *Servers: Manage* too. People with *Servers: Run* alone see only the *Rollouts* tab (`/admin/servers/rollouts`). Starting, pausing, resuming, stopping and changing presets are audited.
  - **Starting one:** from a selection in the servers list, or a filter; a preset (each kind has *Default*) fills in the options. A preview shows the waves, the skipped servers and why, the estimate and, for OS updates, each server's packages and removals. A single server's *Update to x.y.z* is an agent-update rollout of one, with *Default*.
  - **Running:** a canary, then waves, each server checked after its update. The window, if one is set, is in each server's own time zone. An agent update and an OS update never run on a server at once: a rollout waits for the other, and a person's request is refused (409) while it runs. After a restart, PNMTD goes on where it stopped, 90 seconds after the start, and doesn't count its own downtime against a server.
  - **Problems:** by default a rollout pauses at the first failure. The system sensor *Rollouts* reports 935 while one waits for a person and 435 once one stopped after failures, until someone retries the failed servers or marks it handled with *Stop*. While a rollout updates a server, notifications for its sensor are held back (30 minutes for agent updates, 120 for OS updates, by default); the events are still written.

### Windows

One executable, `pnmt-sensor-x64.exe` or `pnmt-sensor-arm64.exe`, from the GitHub release `sensor-{version}` of PNMT's own version (*Admin → Servers → Download* links it with its SHA-256).

- **Nothing to open.** The agents connect to PNMT's existing address and port over HTTPS, with a WebSocket on `/agent/v1/ws`. Behind nginx, add the WebSocket lines above. Without a reverse proxy, the published port works as it is. Plain http:// works too, after a confirmation on the server (the window shows PNMT's key to compare with the *Add server* dialog; the command line needs `--allow-http`); it is not encrypted, so use it only on a network you trust.
- **Adding a server:** *Add server…* in a host's menu (Admin), with *Windows* as the platform, gives a token, `xxxx-xxxx`, valid 24 hours and once. On the server, run the executable as an administrator, enter PNMT's URL and the token. Unattended: `pnmt-sensor-x64.exe join --url https://pnmt.example.com --token xxxx-xxxx --quiet` (exit 0 when connected).
- **Unsigned.** The executable has no code signature: compare `Get-FileHash .\pnmt-sensor-x64.exe` with the SHA-256 PNMT shows; SmartScreen asks (*More info → Run anyway*); for scripts, `Unblock-File`.
- **Trust.** Each agent has a key in the server's machine store; PNMTD's signing key is under Data Protection in the keys volume, which `./backup.sh` includes. A restore without the keys volume means every server must re-join.
- **Updating:** run the newer executable on the server: its window offers *Update*, or `pnmt-sensor.exe update` on the command line. The identity and key stay. PNMT can start it too where the *Remote* tab allows it (below).
- **Reboots and updates from PNMT are off** until an administrator allows them, in the window's *Remote* tab (between *Scripts* and *WMI*) or on the command line. Both write `C:\ProgramData\PNMT Sensor\state\remote-policy.json`; the service notices it within seconds and tells PNMT, without a restart. Allowed, a reboot waits for 04:00 every day unless other times, days or *at any time* are set, and runs `shutdown /r /t 60`; an update runs as a one-time scheduled task as SYSTEM. The *Status* tab's *Update* card says whether PNMT may start updates.

  ```
  pnmt-sensor.exe config                                          # what this computer allows PNMT
  pnmt-sensor.exe config reboot on|off|anytime
  pnmt-sensor.exe config reboot at 04:00[,22:30] [--days sat,sun]
  pnmt-sensor.exe config remote-update on|off
  pnmt-sensor.exe reboot [status|cancel]                          # the reboot PNMT asked for
  ```

- **Logins** need the audit policy: the server's *Access* tab lists what is missing, with the `auditpol` lines to fix it. The agent changes nothing itself.
- `docker compose exec pnmtd pnmtd agent simulate --url https://pnmt.example.com --token xxxx-xxxx` runs a fake Windows agent next to the server, for a look without Windows (`--platform linux` for a Linux one); `pnmtd agent tokens` lists the join tokens.

### Linux

One binary, `pnmt-agent`, with .NET included, a systemd service and a command line; no GUI.

- **Adding a server:** *Add server…* in a host's menu (Admin), with *Linux* as the platform, shows the token and **one line** to run as root on the server: it downloads the binary from PNMT, checks its SHA-256 with `sha256sum -c`, installs it to `/usr/local/sbin`, and runs `pnmt-agent join --url … --token …`, which writes the unit `pnmt-agent.service`, starts it, and exits 0 when connected. Toggles choose x64 or arm64, `wget` or `curl`, root or `sudo`, and PNMT or GitHub as the source. Over plain http:// the line has `--allow-http`, and `join` prints PNMT's key to compare.
- **What PNMT may change is decided on the server**, in `/etc/pnmt-agent/config.yaml` (root's, 0600): removing SSH keys (per account, with protected break-glass keys) and running bash scripts (as named accounts), both off by default; OS updates, reboots and updates of the agent from PNMT (below). `pnmt-agent config check` shows the effective rights. A file not owned by root, writable by others or broken grants nothing. PNMT can't write it.
- **SSH keys:** the agent reports every `authorized_keys` file sshd uses and which key each SSH login used. *Admin → SSH keys* names each key and assigns it to a user; a key nobody registered raises 465 (or 965, as the server's *Settings* tab chooses) until someone acknowledges it. Removing a key needs `ssh_keys.remove: true` on that server; a backup is kept there, and `pnmt-agent keys restore` puts it back. PNMT can never add a key.
- **Logins** come from the journal. Debian 12 and later and Ubuntu keep it persistently; the server's *Access* tab lists what is missing (a volatile journal, sshd's `LogLevel` below `VERBOSE`, which hides SFTP sessions and refused keys) with the commands that fix it.
- **Updating:** `pnmt-agent update` on the server, after PNMT's update: it downloads the version Linux agents get from PNMT and checks it against a manifest PNMTD signed with the key pinned at the join. It exits 0 when there is nothing newer, so a schedule of your own on the server (cron, a systemd timer) can run it; PNMT doesn't, unless `agent_update.remote` allows it (below).
- **Linux servers can be rebooted from PNMT by default, at 04:00 server time,** once they run an agent that announces reboots (`reboot.v1`): a `config.yaml` without a `reboot` block, or no `config.yaml`, allows it. Anyone with *Servers: Run* can then ask for a reboot, which waits for the next 04:00. **To turn it off,** run `pnmt-agent config reboot off` as root, or write `reboot: {allowed: false}` into `config.yaml`, before or after the agent's update.
- **Reboots and updates from PNMT** are two blocks of `config.yaml`, in the template a join writes:

  ```yaml
  reboot:                         # on unless set to false here (docs/fix-run1-plan.md §7)
    allowed: true                 # PNMT may reboot this server
    anytime: false                # true: right away, with a minute's notice; false: only at the times below
    at: ["04:00"]                 # local times a reboot PNMT asks for waits for
    days: []                      # only on these days, e.g. [sat, sun]; empty: every day

  agent_update:                   # off unless set to true here (docs/fix-run1-plan.md §8)
    remote: false                 # PNMT may update this agent to the version it offers: signed with PNMT's key from the join,
                                  # and rolled back if it doesn't run within 30 seconds. pnmt-agent update works either way
  ```

  - **The defaults** apply where a block is missing: reboots at 04:00 every day, no updates from PNMT. A refused `config.yaml` allows neither, and a time or a day that can't be read turns reboots off.
  - **The command line** edits one block and keeps every comment; an existing file gets a block from the first command that sets it. The service applies the change within seconds and tells PNMT:

    ```
    pnmt-agent config reboot on|off|anytime
    pnmt-agent config reboot at 04:00[,22:30] [--days sat,sun]
    pnmt-agent config remote-update on|off
    pnmt-agent reboot [status|cancel]          # the reboot PNMT asked for
    ```

  - **`config check` and `status`** show both. A reboot runs `shutdown -r +1`. An update from PNMT runs in a transient unit, `pnmt-agent-update-<id>`, whose output is in the journal.
- **Uninstalling:** `pnmt-agent uninstall` (`config.yaml` and the logs stay; `--purge` deletes them too). PNMT keeps the server and its history, marked uninstalled.
- **Scripts need D-Bus** on the server (`systemd-run` starts them in a unit of their own): Debian's and Ubuntu's standard installations have it; a minimal one may need `apt install dbus`.

### OS updates on Linux servers

The agent refreshes the package lists once a day and installs updates when a person asks ([docs/linux-os-updates-plan.md](../docs/linux-os-updates-plan.md)). The settings are `OsUpdates__*` in `.env`.

- **On by default, on both sides.** In PNMT: `OsUpdates__Enabled`, and a switch per server on its *Settings* tab (new servers get those of *Admin → Servers → Defaults*). On the server: the `os_updates:` block of `/etc/pnmt-agent/config.yaml`, where a missing setting means on. **To turn it off on a server**, root writes `os_updates: {update: false, upgrade: false, full_upgrade: false}` there; `pnmt-agent config check` shows what applies. A broken or unsafe `config.yaml` grants nothing, OS updates included.
- **The daily `apt-get update`** runs at a fixed time per server inside `OsUpdates__WindowStart` (04:00, the server's time) plus `OsUpdates__WindowMinutes` (120). It also runs while PNMT is unreachable; a missed day runs at the next start.
- **Installing:** *Install updates…* on a server's *OS updates* tab (the right *Servers: Run*) runs `apt-get upgrade --with-new-pkgs` or `apt-get full-upgrade` (the default on Proxmox VE), non-interactively and keeping local configuration files. PNMT sends only the kind and the mode; the agent builds the command itself. The run is a systemd unit of its own, so an agent restart or a lost connection doesn't interrupt dpkg. PNMT restarts no service; it shows what needrestart lists. It reboots only when someone asks (*Reboot at the next allowed time* on the tab, when a reboot is required), at a time `config.yaml` allows (*Linux* above). Many servers at once: an OS-update rollout (*Servers with an agent* above).
- **Logs:** every run's full log is in the tab, live while it runs. PNMT keeps the newest `OsUpdates__KeepUpdateLogs` (50) update runs and `OsUpdates__KeepUpgradeLogs` (200) upgrade runs per server, each log up to `OsUpdates__MaxLogBytes` (8 MiB, the start and end kept). Upgrades someone ran on the server (unattended-upgrades, `apt`) appear too, from `/var/log/apt/history.log`.
- **Events:** 265 after a successful upgrade, 467 for a failed upgrade (until one succeeds or someone marks it handled), interrupted dpkg, or lists not refreshed for `OsUpdates__ListsStaleDays` (3).
- **The high-risk check** (off by default; `OsUpdates__Advisories__Enabled=true`) downloads public vulnerability data: the Debian Security Tracker, Ubuntu's security notices, CISA's Known Exploited Vulnerabilities and FIRST's EPSS scores. It matches them to the pending updates, and a server whose pending update fixes a high-risk CVE reports 466 until the update is installed or someone acknowledges the finding (with a reason, at most `OsUpdates__Advisories__AcknowledgeMaxDays` (30) days, in the audit log). The sources are on *Admin → Servers → Advisories*; the system sensor *OS advisories* reports 434 when a source fails for `OsUpdates__Advisories__StaleHours` (36). Nothing about the servers leaves PNMT. Outbound: `security-tracker.debian.org`, `ubuntu.com`, `www.cisa.gov` and `epss.empiricalsecurity.com` (https). Each server also fetches its pending packages' changelogs from its own mirrors (`os_updates.changelogs` in `config.yaml`).
- **AI for advisory texts** (optional: `OsUpdates__Advisories__Ai=true` and the AI on) reads RSS sources such as Debian's DSA list for "exploited in the wild". It only sees the public texts, and its claims raise a finding only when the verification model agrees.

## SSL certificates

A sensor of the type *SSL certificate* reads the TLS certificate of `host:port` (docs/ssl-certificate-plan.md): it fails a set number of days before expiry and once expired, and, as each sensor says, when the certificate, its key or its issuer changes, until a person accepts the change. Certificates of public CAs, of private CAs added on *Admin → Certificates*, and self-signed ones (*pinned*) are checked alike.

- **Who:** the rights area *Certificates*. *View* sees a sensor's *Certificate* tab and the private CAs, *Edit* creates and changes certificate sensors (with Monitoring *Edit*), checks now and accepts a change, *Manage* adds and removes private CAs. **The update grants it to no group:** admins have it, and give *Edit* to whoever sets up certificate sensors.
- **What leaves PNMT:** a TCP connection to the sensor's endpoint and a TLS handshake, nothing else. PNMT never fetches a URL a certificate names (no AIA, OCSP or CRL downloads), so a server can't make it call an internal address.
- **The trust store** is the image's (Debian's `ca-certificates`): a new public root arrives with an image update. An internal CA needs no update: add its root on *Admin → Certificates*.
- **Old devices:** endpoints that speak only TLS 1.0 or 1.1, or present keys weaker than OpenSSL's security level, fail the handshake and turn *unreachable*; the message says so.
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Certificates__Enabled` | `true` | `false`: no checks and no evaluations; the sensors keep their states. |
  | `Certificates__WarnDays` | `14` | The warning's default for new sensors. |
  | `Certificates__TimeoutSeconds` | `15` | The connection and the handshake together. |
  | `Certificates__RetryMinutes` | `15` | The next check after a failed one. |
  | `Certificates__FailuresBeforeUnreachable` | `2` | Failed checks in a row before *unreachable* (489). |
  | `Certificates__FailingCheckMinutes` | `60` | The check's rhythm while a certificate's verdict fails. |
  | `Certificates__MaxConcurrent` | `8` | Checks at once. |
  | `Certificates__KeepVersions` | `50` | Certificates kept per sensor (the current and the accepted one always). |

## Advanced sensors

A sensor of the type *Advanced* takes a JSON object that an app POSTs to `/report` with the sensor's write token (docs/advanced-sensor-plan.md, docs/advanced-report.md). PNMT stores it, and one evaluator judges every report by the sensor's rules within a second; an event is written when the verdict changes.

- **The path:** `/report` is on PNMT's address and port, next to `/event`. A reverse proxy that passes only `/event` and `/read` to PNMT needs `/report` too (POST, bodies up to `Advanced__MaxReportBytes`; gzip is accepted). Like `/event`, it needs no sign-in and sets no cookie.
- **The token** travels in `Authorization: Bearer`, so it stays out of access logs; `/report/<token>` exists for tools that can't set a header, as on `/event`.
- **Who:** Monitoring's rights. *View* sees the reports, *Details* also those of sensors marked *names people*, *Edit* changes rules and fields and deletes reports (audited).
- **The reports are in the backups** (`pg_dump`). A report that carried a secret can be deleted on the sensor's *Data* tab, one or all.
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Advanced__MaxReportBytes` | `262144` | The largest report, decompressed; a larger one is refused (413) and fails the sensor (496). |
  | `Advanced__MinSecondsBetweenReports` | `5` | One report per sensor in this many seconds; a sooner one gets 429. `0`: no limit. |
  | `Advanced__KeepReports` | `500` | Reports kept per sensor (identical ones count once). |
  | `Advanced__KeepDays` | `30` | Reports older than this go, hourly. |
  | `Advanced__MaxBytesPerSensor` | `52428800` | At most this many bytes of reports per sensor. The newest two reports always stay. |
  | `Advanced__SampleDays` | `30` | Days of charted values. |
  | `Advanced__EvaluateSeconds` | `30` | The evaluator's timer: missing reports and age rules. Reports wake it at once. |

## 3rd Party Connectors

A connector lets an outside system (a ticketing system, a shop's back office, a scheduler) run one script, or one function in it, on one server with an agent, through PNMT and nothing else (docs/connectors-plan.md; for the callers' developers, docs/connectors-api.md, also on the area's *Documentation* tab).

- **The path:** `/connector/v1/<slug>` is on PNMT's address and port, next to `/event`. A reverse proxy that passes only some paths needs `/connector/` too (POST and GET, bodies up to `Connectors__MaxBodyBytes`), and a read timeout above `Connectors__MaxWaitSeconds` (110 s): a caller in wait mode waits that long for the outcome. It needs no sign-in and sets no cookie.
- **Callers:** each outside system is a *caller*, with one key (`pnmt_cx_…`, shown again on its page, each display in the audit log), the networks it calls from (at least one; anywhere is `0.0.0.0/0` and `::/0`), and the connectors granted to it.
- **A caller's networks are only as good as `Proxy`.** Behind a reverse proxy, without `Proxy` every call seems to come from the proxy; with `Proxy=docker`, anything that reaches PNMT's port from 172.16.0.0/12 directly can claim an address (see *Behind a reverse proxy*). The caller's page shows the address PNMT sees for your browser.
- **The server decides last:** a connector can't run what the agent's window (Windows) or `/etc/pnmt-agent/config.yaml` (Linux) refuses. A function in a script needs an agent of 1.15 or later.
- **Who:** the rights area *3rd Party Connectors*, which the update gives no group: *View* sees every call and its output, *Manage* makes connectors and callers and shows their keys. *Manage* is as strong as running scripts on servers, for the callers it lets in.
- **The review:** a connector can have each call checked by the typesafe model (Jev, `Ai__*`), and decides itself whether a call is refused or runs unreviewed when the review can't run.
- **What is kept:** the newest `Connectors__KeepCalls` calls of all connectors, with their arguments (never a secret one), their review, and the runs they started with their output; they are in the backups (`pg_dump`). The keys: their hashes are in the database, their copies for display under Data Protection in the `pnmtd-keys` volume. A restore without that volume leaves the keys working, but they can't be shown: rotate them then.
- **The system sensor** *3rd Party Connectors* (created with the first connector) fails with 433 when a valid key calls from outside its networks, the review refuses a call, or an address is blocked for wrong keys; it is OK again (233) after `Connectors__QuietMinutes`.
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Connectors__Enabled` | `true` | `false`: `/connector` answers 404, and nothing is queued. |
  | `Connectors__MaxBodyBytes` | `65536` | The largest call. |
  | `Connectors__MaxValueChars` | `4000` | The longest value of an argument. |
  | `Connectors__MaxWaitSeconds` | `110` | The longest a connector may let a caller wait; keep it under the proxy's read timeout. |
  | `Connectors__PatternTimeoutMs` | `100` | For patterns that need backtracking. |
  | `Connectors__ReviewTimeoutSeconds` | `15` | The review's answer within this, or it couldn't run. |
  | `Connectors__WorkerParallelism` | `4` | Reviews at once. |
  | `Connectors__MaxRunningCalls` | `10` | Connector calls running at once over all connectors, 1 to 100; more wait in the queue, oldest first. Runs started in PNMT don't count. |
  | `Connectors__FailedKeysPerAddress` | `20` | Wrong keys from one address within 10 minutes before it is blocked. |
  | `Connectors__BlockMinutes` | `15` | How long. |
  | `Connectors__IdempotencyHours` | `24` | How long an `Idempotency-Key` answers its first call. |
  | `Connectors__QuietMinutes` | `60` | 433 → 233 after this long without another refusal of those kinds. |
  | `Connectors__KeepCalls` | `100000` | The newest calls kept, with their runs; active calls always. At 100 000 calls with small outputs a few hundred MB; large outputs (up to 1 MiB each) are what grows. |

## Boards

A board is a monitoring dashboard for a wall, at a URL of its own: `https://pnmt.example.com/pnmt-board/<token>` (docs/boards-plan.md). They are set up under *Boards* in the admin UI.

- **Its own path:** everything of a board is under `/pnmt-board/`: the board app's files and its data (`/pnmt-board/api/`). A reverse proxy can pass `/pnmt-board/` without `/pnmt-admin/` and `/api/`, so that the screens reach the boards and the admin UI stays internal, or the other way round. Nothing else is needed for a board.
- **Who opens it:** anyone with the URL, from the board's networks (IPv4 and IPv6; none means from anywhere), and a signed-in PNMT user from any address, in the browser they signed in with. The session belongs to the host name: screens that open the boards at another name than the admin UI's are judged by the networks only. Don't sign in to PNMT in a wall's browser.
- **The networks are only as good as `Proxy`:** behind a reverse proxy, without `Proxy` every screen seems to come from the proxy (see *Behind a reverse proxy*). A board's *Access* tab shows the address PNMT sees for your browser.
- **The URL:** its token is shown again on the board's *Access* tab (each display in the audit log), with a QR code for a TV, and *Renew URL* stops the old one at once. Its copy for display is under Data Protection in the `pnmtd-keys` volume: a restore without that volume leaves the URL working, but it can't be shown: renew it then. `Boards__BaseUrl` names the address the screens use when it isn't `PublicBaseUrl`.
- **Who sets them up:** the rights area *Boards*, which the update gives no group: *View* sees boards and their preview, *Message* sends message boxes to boards from *Admin → Debug*, *Manage* changes them and shows their URLs. Adding a Redmine or Zabbix element needs that area's right too.
- **Messages** (1.24, docs/board-messages-plan.md): a large message box over a board, sent from *Admin → Debug* to one or more boards for 10 s to `Boards__MessageMaxMinutes`, and withdrawn there. Each board fetches its messages every 5 s; while nothing changed the answer is a tiny *304* without a database read. A board shows them unless its *Look → Messages* is off. Cookie sends them too when an admin picks boards for it under *Admin → Cookie → Actions* and its group holds *Boards: Message*. A board open from anywhere is read by anyone with its URL: the message panel says which boards are.
- **Images** (1.24): an image element shows an uploaded PNG, JPEG, WebP or GIF, animations included, up to `Boards__MaxImageBytes`. Images lie in the files folder with the knowledge base's (*Uploaded files* above): without it, uploads answer 503. A proxy's body limit must allow the size (`client_max_body_size 32m` for nginx covers both).
- **The rate limit counts per address and board** (1.24; before, per address across all boards): screens behind one NAT or proxy address share one board's `Boards__RequestsPerMinute`. A board's screen asks about 14 times a minute (the view, the messages every 5 s), up to 44 with the lounge while a voice types: 600 covers some 13 screens of one board behind one address.
- **Kiosk browsers:** the board keeps the screen awake where the browser allows it (HTTPS), hides the cursor, and toggles full screen on `F`. Chromium's `--kiosk --noerrdialogs --disable-session-crashed-bubble <url>` opens it full screen at start. After an update of PNMT, the screens reload themselves within a minute.
- **Zabbix's history of problems** (the board's *Latest Zabbix problems*) comes from the poll, which asks for the problems resolved within Zabbix's *Display OK triggers for* (*Administration → General → Trigger displaying options*, 5 minutes by default). Keep it longer than `Zabbix__PollSeconds`, or recoveries are only estimated. What opened and closed while PNMT was down isn't seen. `Zabbix__HistoryDays` (7) keeps resolved problems.
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Boards__Enabled` | `true` | `false`: all of `/pnmt-board` answers 404. |
  | `Boards__BaseUrl` | empty | The address screens open boards at, when it isn't `PublicBaseUrl`. |
  | `Boards__RequestsPerMinute` | `600` | Requests per address and board a minute on `/pnmt-board/api` (`120` per address before 1.24; a value set in `.env` stays, and now counts per board); ten unknown URLs within 10 minutes block an address for 10 minutes. |
  | `Boards__MessageMaxMinutes` | `60` | The longest a message shows, at most 1440. Cookie's show at most 10 minutes. |
  | `Boards__MessageHistoryDays` | `30` | How long ended messages are kept for *Admin → Debug*'s list. |
  | `Boards__MaxImageBytes` | `10485760` | The largest image an image element takes (10 MB); a page's images keep `KnowledgeBase__MaxImageBytes` (2 MB). |

## Roadboard

The roadboard is PNMT on the phone, at `https://pnmt.example.com/pnmt-road/` (docs/roadboard-plan.md): the numbers (errors, warnings, Zabbix,
Redmine), one status line, and the availability plan. It is an installable app (PWA) that keeps its last data on the phone.

- **Its own path:** everything a connected phone needs is under `/pnmt-road/`: the app, its manifest and service worker, and its data
  (`/pnmt-road/api/`). **From outside, the proxy needs to pass `/pnmt-road/` only** (all of it, unchanged), not `/pnmt-admin/` or `/api/`.
  Connecting a phone needs the admin UI once (in the office or over the VPN), unless *Admin → Roadboard → Settings* lets devices connect
  further devices.
- **HTTPS is required** for installing the app, its offline start and the fingerprint lock (localhost excepted).
- **Switched off after the update:** an admin switches it on under *Admin → Roadboard → Settings*, and gives a group the rights area
  *Roadboard*: *Use* connects devices and uses it, *Message* also sets the status line, *Manage* configures it and removes anyone's
  devices. No group has it after the update.
- **Connecting a phone:** *Your account → Security → Roadboard devices → Connect a device* makes a one-time link with a QR code. Opening
  the link connects nothing (mail scanners such as Microsoft's Safe Links and messenger previews may open it as often as they like); the
  phone asks, and only the tap on *Connect this device* connects it. From then on the phone keeps an `HttpOnly` cookie for
  `/pnmt-road`, and `/pnmt-road/` is all it needs.
- **Removing a phone:** on the person's account page, on another of their phones, or by an admin under *Admin → Roadboard → Devices*. At
  its next contact the app logs out and deletes all its data. Unused devices go after 90 days (a setting); a deactivated person's,
  and those of a person whose password an admin reset, go at once.
- **The app lock:** each phone can have a 4-digit PIN, or the PIN and its fingerprint or face (WebAuthn, the phone's own authenticator; not
  a passkey for signing in). The admin can require it. PNMT checks the unlock too; ten wrong PINs disconnect the device.
- **Board messages from a phone** are off until allowed under *Admin → Roadboard → Settings*, for chosen boards and kinds; the sender needs
  *Boards: Message*, and `Boards__MessageMaxMinutes` stays the upper limit.
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Roadboard__Enabled` | `true` | `false`: all of `/pnmt-road` answers 404. The everyday switch is the admin's, on the roadboard's page. |
  | `Roadboard__BaseUrl` | empty | The address phones open the roadboard at, when it isn't `PublicBaseUrl`. The fingerprint lock uses its host too. |
  | `Roadboard__MaxDevices` | `5` | Devices per person, 1 to 20. |
  | `Roadboard__RequestsPerMinute` | `60` | Requests per device a minute, and per address without a known device; ten unknown links or cookies within 10 minutes block an address for 10 minutes. |
  | `Cookie__Ceilings__RoadStatusPerDay` | `50` | The most status lines Cookie may set in a day (its own limit is 10 by default). |

## Licences & services (optional, off by default)

What IT pays for: licences, services and hardware, with their hosts, dates, seats, costs and documents (docs/licences-plan.md). **Off
until `.env` has `Licenses__Enabled=true`:** while it is off, nothing of it is usable or visible (no menu entry, page, API, rights
area, sensors, panels, e-mails or MCP tools), and an update adds only its empty tables.

- **Turning it on:** set `Licenses__Enabled=true`, restart (`docker compose up -d`), and grant the rights area *Licences & services*
  to the groups that need it: *View* (everything but keys and documents, the costs included), *Details* (keys and documents),
  *Edit*, *Manage* (templates, categories, deleting). No group has it after the update.
- **Turning it off** keeps every item, charge, document, key, grant and choice. Only the item sensors on hosts are removed, with their
  events, at the next start; they are made again from the assignments when it is turned on. A rule or board element made for one
  single item sensor goes with it.
- **The owner's e-mails** are notifications to people (*Notifications to people* below): they need the `Smtp__*` settings and an
  address on the owner's account. Each person chooses on *Account → Notifications*.
- **Keys and documents:** the keys are encrypted with Data Protection (the `pnmtd-keys` volume, `keys.tar.gz` in the backups): a
  restore without it leaves the keys unreadable, to be entered again. The documents are files in the files folder (*Uploaded files*
  below) and in `files.tar`: **licence and key files may contain keys; keep the backups as safe as the database dump.**
- **The settings,** all optional:

  | Setting | Default | |
  |---|---|---|
  | `Licenses__Enabled` | `false` | **The switch.** Off: nothing of the feature is usable or visible; its data stays. Read at start. |
  | `Licenses__WarnDays` | `30` | New items warn this many days before their expiry. |
  | `Licenses__EolWarnDays` | `90` | New items warn this many days before their end of life. |
  | `Licenses__RemindDays` | `7` | The owner's reminder this many days before a warning's date; `0` is none. |
  | `Licenses__ReviewMonths` | `12` | The review rhythm of new items; `0` is none. |
  | `Licenses__Currency` | `EUR` | The currency of new prices, and the overview's main one. Nothing is converted. |
  | `Licenses__RecordCharges` | `true` | New items have PNMT record each billing period's charge. |
  | `Licenses__EstimateDays` | `45` | An estimated charge older than this without an invoice is *worth a look*. |
  | `Licenses__MaxAssignments` | `1000` | Hosts per item: each is a sensor. |

## Checklists

Routines the team fills out, such as the day's responsible's morning and evening checks, each fill-out kept as a *run*
(docs/checklists-plan.md). They are under *Operations → Checklists*, and need nothing in `.env`.

- **The menu group *Operations*,** directly after *Overview*, holds *Checklists*, and the *Availability plan* and
  *Responsibilities*, which moved there from *Admin*. Their pages moved to `/pnmt-admin/operations/availability…` and
  `/pnmt-admin/operations/responsibilities…`. **The old `/pnmt-admin/admin/availability…` and `/pnmt-admin/admin/responsibilities…`
  addresses redirect**, with their tab, id, query and hash, so bookmarks and links in e-mails keep working. A reverse proxy needs
  nothing new: it is all still under `/pnmt-admin/` and `/api/`.
- **Who:** the rights area *Checklists*. *View* sees checklists, runs, the shift log and the history; *Run* starts checklists and
  fills any run; *Edit* changes checklists, assignments and links, imports from a page and skips an occurrence; *Manage* archives
  and deletes checklists, reopens and deletes runs, and keeps the settings. **The update grants it to no group:** admins have it.
  Give *Run* to the people who fill checklists and *Edit* to whoever sets them up. A run's assignee sees and fills that run without
  any right, and sees *Checklists* in the menu while a run of theirs is due today.
- **The scheduler** runs every minute with the other background tasks, and at once after an assignment changes. It makes today's and
  tomorrow's runs, opens them, sends the reminders, marks the missed ones and writes the sensors. The times come from the
  availability plan's working hours and holidays, in PNMT's time zone (`TZ`; empty is UTC).
- **The e-mails** to the people who fill a run, and to a checklist's owner, are notifications to people (*Notifications to people*
  below).
- **The sensors:** each scheduled assignment has one (*Checklist*), on the host *PNMT* or the host the assignment or *Settings*
  chooses, at *Warning* by default, or *Failure*, or *Off*. It reports 236 done, 436/936 overdue, 437/937 done with problems and
  438/938 missed. The assignment makes and keeps it: it can't be edited by hand, and `/event` answers 409 for it.
  *Acknowledge…* (*Monitoring: Acknowledge*) writes 236 with the person's name.
- **Photos and files** of runs lie in the files folder (*Uploaded files* below) and in `files.tar`, and are served only through
  their run, with its rights. Images lose their metadata, the phone's location included. **An item's photo is an image (PNG, JPEG,
  GIF or WebP; not HEIC) up to `KnowledgeBase__MaxImageBytes` (2 MB),** as a page's images are. The browser redraws a larger photo
  at 2,048 px before it goes up, so a phone's photo fits. The proxy's 32 MB of *Behind a reverse proxy* cover that.
- **The settings:**

  | Setting | Default | |
  |---|---|---|
  | `Checklists__KeepRunsYears` | `0` | Runs kept for this many years; `0` keeps them for good. Older runs and their files are deleted every night. *Settings* shows it. |

## Logic

What PNMT does by itself when an event comes in: a box on a board, a notice in the lounge, Pushover or e-mail to the day's responsible
with or without the fallbacks, a webhook, an event on a sensor, acknowledging, a checklist run or a Redmine ticket (docs/logic-plan.md).
Logics are under *Alerts → Logic*, and need nothing in `.env`.

- **Who:** the rights area *Logic*. *View* sees the logics, their runs, the test's dry run and who an action reaches today; *Edit*
  creates, changes, switches and deletes them, sends a test for real and ends a run. **Saving a logic also needs each of its actions'
  own rights:** *Boards: Message* for a board message, *Lounge: Use* for a lounge notice, *Monitoring: Edit* for an event on a sensor,
  *Monitoring: Acknowledge* for acknowledging, *Checklists: Edit* for a checklist run, *Redmine: Manage* for a ticket. Pushover, e-mail
  and webhooks need *Logic: Edit* only. **The update grants *Logic* to no group:** admins have it.
- **After the notification rules:** the notification task hands each event over once it has decided every rule for it, and wakes the
  logic task. A logic never delays an alert. When the notification task is slow or stalled, so is logic: *System → Task health* shows
  both, as *Notifications* and *Logic*.
- **Nothing is handed over while no logic is on,** so the feature costs nothing until it is used.
- **The system sensor *Logic*,** on the host *PNMT*, made with the first logic: 220 while every logic's last run went well, 939 when one
  reached nobody, failed, was throttled, looped or got events too late, 439 for a logic set to *fail* when nobody is available. A
  notification rule on it tells someone that a logic didn't do its job.
- **The settings:**

  | Setting | Default | |
  |---|---|---|
  | `Logic__IntervalSeconds` | `5` | The logic task's tick (2 to 60); the notification task's hand-overs wake it in between. |
  | `Logic__MaxEventAgeMinutes` | `30` | Events older than this when logic gets to them are dropped as *too old*, after a long stop for example. |
  | `Logic__MaxRunsPerHour` | `30` | Per logic: above it, its matches are *throttled* and do nothing until the hour's count drops. |
  | `Logic__MaxOpenHours` | `24` | A logic open for a sensor this long ends, with its end actions. |
  | `Logic__KeepRunsDays` | `90` | Runs older than this are deleted every night. |
  | `Logic__MaxChainDepth` | `3` | The most logics in one chain through *pass through* (1 to 5). |
  | `Logic__MaxLoungePerHour` | `6` | Lounge notices an hour, all logics together. |
  | `Logic__LoungeTakeUpMinutes` | `60` | How long the lounge's voices may still take up a notice. |

  The defaults of new assignments (deadline, reminder, escalation, the sensor's level and host) are on *Operations → Checklists →
  Settings* (*Manage*), not in `.env`.

## Git repositories (optional, off by default)

Git repositories, fetched by PNMT and browsed under *Admin → Git repositories*, and knowledge base pages that follow a Markdown file
of one ([docs/git-repositories-plan.md](../docs/git-repositories-plan.md)). **Off until the git service is configured:** without it
there is no menu entry, rights area or API, and nothing new runs.

- **Turning it on:** `./init.sh --repositories` (on an existing `.env` it only adds the profile `repositories` to `COMPOSE_PROFILES`
  and writes `PNMTD_GIT_KEY`, the key between the app and the git service), then `docker compose up -d`. Grant the rights area *Git
  repositories* to the groups that need it: *View* (browse every file, *Fetch now*), *Manage* (add, change and remove repositories,
  their keys, passwords and host keys). Linking a page to a file also needs *Knowledge base: Edit*. No group has it after the update.
- **The git service `pnmtd-git`** is the app's image run as `pnmtd repositories service`: the app's user, a read-only root
  filesystem, no capability, at most 256 processes and 1 GB of memory. It runs git and ssh for the app, which never does. It is on
  the network `git` with the app only: **it reaches neither the database nor the key ring, and gets no `.env`**, only its key and its
  own settings. A flaw in git or ssh reaches the repositories and nothing else of PNMT. Its port 8081 is never published.
- **Its volume `pnmtd-git`:** `repos/`, the copies (bare clones of one branch each, not backed up), and `secrets/`, each repository's
  credentials (backed up as `git-secrets.tar.gz`). *Admin → Git repositories* shows each copy's size and the volume's free space;
  `Repositories__MaxRepositoryMb` (1024) refuses larger copies, and less than `Repositories__MinFreeMb` (2048) free raises 432 on the
  system sensor *Git repositories*. Three failed fetches in a row of a repository raise 431.
- **SSH:** each repository gets a key pair of its own, made in the git service; the private key never leaves its volume. Add the
  public key (shown when the repository is added) as a **read-only deploy key**: GitHub *Settings → Deploy keys*, GitLab *Settings →
  Repository → Deploy keys*, Gitea *Settings → Deploy keys*, Bitbucket *Repository settings → Access keys*. The host keys of
  github.com (also `ssh.github.com:443`, for networks that block port 22), gitlab.com and bitbucket.org are built in; any other host's
  key is shown with its fingerprint and trusted by a person: compare it with what the server's administrators publish. A changed host
  key fails until it is trusted again.
- **HTTPS:** public, or a user name and password; GitHub, GitLab, Gitea and Bitbucket want a token as the password (read-only, for
  that repository). The password is kept in the git service's volume and never shown again. Redirects aren't followed: a host that
  redirects is refused with the address to use. **Skip certificate verification** (per repository, for a server with a self-signed
  certificate or a private CA) lets anyone between PNMT and that server read and change what PNMT fetches, and read its password:
  use it only on a network you trust. Every other repository still verifies.
- **Hosts:** any, unless `Repositories__AllowedHosts` lists them (`github.com gitea.lan`); the git service enforces it. Only `ssh://`,
  `user@host:path` and `https://` URLs are accepted.
- **Checks:** `docker compose exec pnmtd pnmtd repositories status` shows the git service's versions, its volume and its copies as the
  app reaches them; `docker compose logs -f pnmtd-git` its log, which never holds a key or password.
- **Turning it off:** remove `repositories` from `COMPOSE_PROFILES` and `PNMTD_GIT_KEY`, then `docker compose up -d --remove-orphans`.
  Pages linked to files keep their text; the volume stays until `docker volume rm pnmtd_pnmtd-git`.
- **The settings,** all optional, in `.env` (see `.env.example`): `Repositories__AllowedHosts`, `Repositories__MaxRepositoryMb`,
  `Repositories__CloneTimeoutSeconds` (900), `Repositories__FetchTimeoutSeconds` (300), `Repositories__ReadTimeoutSeconds` (30),
  `Repositories__MaxGitProcesses` (8) for the git service; `Repositories__MinFreeMb`, `Repositories__MaxRepositories` (50),
  `Repositories__MaxParallelFetches` (2), `Repositories__MaxBrowseFileBytes` (5 MB), `Repositories__FailuresBeforeAlarm` (3),
  `Repositories__FetchLogDays` (30) for the app.

## AI (optional)

PNMT can use AI models through [OpenRouter](https://openrouter.ai): to propose rules for mails no rule handles and to rate RouterOS releases (docs/ai-operations-plan.md). Cookie, the assistant, uses the same key (see *Cookie* below). It is off until `.env` has `Ai__Enabled=true` and `Ai__ApiKey`.

- **The models:** a main model and a verification model from another vendor (by default `deepseek/deepseek-v4.1-flash-1017` and `z-ai/glm-5.3-flashx`), and TypeSafe's Jev (`typesafe/jev-1.14`), which screens outside text for prompt injection before any other model sees it. All three come through OpenRouter, with one key.
- **What is sent:** for mail analysis, the mail and the names of the sensors a rule could feed; for Cookie, the case book's texts (tickets, mails, notes, pages not marked sensitive) with people, e-mail addresses and phone numbers replaced by placeholders and host names kept (docs/cookie-plan.md §13.2); for the access watch, each login's time, way, device family, whether the account is an admin, the host, and the account and source address as placeholders (docs/cookie-access-plan.md §9). *Admin → AI* keeps every request as it went out. OpenRouter is asked to use only providers that neither store nor train on prompts (`data_collection: deny`).
- **What it costs:** every request is in *Admin → AI*, with its tokens and cost. `Ai__Budget__Usd` (30 by default) limits each month; at 80 % and 90 % the *AI budget* sensor warns, and at 100 % AI work waits for the next month.
- **When it fails:** a request is retried every minute 5 times, then after 1 hour, 3 hours and every 24 hours. The *AI* sensor turns red (421) while requests keep failing; a notification rule on it tells you.
- **The situation analysis is gone since 1.5:** Cookie's status replaces it (docs/cookie-plan.md §12).
- **The token limits:** each kind of request has the most tokens its answer may have, `Ai__Tokens__*` in `.env` (deploy/.env.example lists them with their defaults). On a reasoning model the reasoning counts too; a request that runs out ends as *invalid output* with "no message content" in *Admin → AI*.
- **Turning it off:** `Ai__Enabled=false`, or the mail analysis alone with `Ai__Mail__Enabled=false`. *Admin → Debug → Test the AI* checks the key and every model.

## Redmine (optional)

PNMT shows the tickets of chosen Redmine projects (5.1 or later; docs/audit-redmine-zabbix-plan.md §6): an overview of the most important ones, a search, a page per ticket, and links from tickets to hosts, sensors, locations and knowledge base pages, with their panels there. It changes nothing in Redmine.

- **An account of its own:** a Redmine user *pnmt* with a role that may only *View issues* (and *View private notes* only if `Redmine__ShowPrivateNotes=true`), member of the projects PNMT shows. *Administration → Settings → API* enables the REST API; the user's API key (*My account → API access key*) goes into `Redmine__ApiKey`. It is sent only as a header, never in a URL, and never shown.
- **The settings:** `Redmine__Url`, `Redmine__ApiKey` and `Redmine__Projects` (ids or identifiers) turn it on; `Redmine__PublicUrl` when browsers reach Redmine at another address; `Redmine__TextFormatting` as in Redmine's settings, so descriptions render right.
- **Who sees it:** groups with Redmine *View* (tickets) or *Link* (linking them). *Viewers* get neither: tickets hold customers' and colleagues' text.
- **A copy of the linked tickets** (number, subject, status, assignee) is refreshed every `Redmine__SyncMinutes`, so panels work when Redmine is slow or down. When it doesn't answer, or refuses the key, twice in a row, the system sensor *Redmine* writes 429.
- **One queue, and pages that answer at once** (docs/redmine-queue-outbound-plan.md): every read and write goes through one background task, at most `Redmine__Parallelism` (4) calls at once, a button a person pressed first, then Cookie's writes, then pages someone waits for, then the rest. What it read is kept: a Redmine page opens at once from it, says *Refreshed 2 min ago*, and is read again behind the page; ⟳ reads it now. A page someone has open stays at most `Redmine__RefreshSeconds` (60) old; the overview of all projects is read every `Redmine__SyncMinutes` anyway, other pages again when someone opens them. Nothing of it survives a restart: the overview is read first after a start.
- **Checking it:** *Admin → System health → Integrations → Test* signs in with the key and looks for every project. *System health → Outbound → Redmine* shows every call to Redmine: what for, who asked, how long it waited in the queue and took, the headers (the key masked) and the answer.
- **Without the menu entry:** `Redmine__HideMenu=true` leaves *Redmine* out of the drawer. The tickets panels, chips and ticket pages keep working.

## Zabbix (optional)

PNMT reads Zabbix (6.0 or later; docs/audit-redmine-zabbix-plan.md §7): the open problems by severity and category, the hosts, a page per host, and **Zabbix sensors**: a Zabbix host attached to a PNMT host fails it from a severity up, with notifications as for any sensor. It changes nothing in Zabbix.

- **An account of its own,** with the least it needs:
  - a **user role** *PNMT API* of type *User*, with *API access* on and the *API methods* limited to an **allow list**: `hostgroup.get`, `host.get`, `problem.get`, `trigger.get`, `item.get`, and no frontend sections;
  - a **user group** *PNMT readers* with *Frontend access: Disabled* and **read** permission on the host groups PNMT should see;
  - a **user** *pnmt* in that group with that role, and an **API token** for it (*Users → API tokens*), without expiry or with a reminder to renew it. The token goes into `Zabbix__ApiToken`; PNMT sends it the way the version wants (in the request up to 6.2, as a header from 6.4), never in a URL, and never shows it.
- **The settings:** `Zabbix__Url` (the frontend's address) and `Zabbix__ApiToken` turn it on; `Zabbix__HostGroups` narrows the hosts further; `Zabbix__MinSeverity` (Average) is the default for new Zabbix sensors.
- **Who sees it:** groups with Zabbix *View* (*Viewers* too) or *Details* (also the inventory and acknowledgement messages, which name people). Attaching hosts needs Monitoring *Edit* as well.
- **As in Zabbix:** a problem whose trigger, host or item is disabled, or whose trigger depends on another trigger in problem, is hidden in PNMT too, as in Zabbix's *Problems*: in no list, no count and no Zabbix sensor. The overview says how many (*4 hidden as in Zabbix*). `Zabbix__HideUnmonitored` and `Zabbix__HideDependent` (both `true`) switch either rule off. A shown problem's trigger is asked again every poll, so disabling it hides the problem within a minute; a hidden one's every `Zabbix__HiddenRecheckMinutes` (60), or at once when the trigger has a new problem.
- **Load:** one `problem.get` and one `trigger.get` (per 500 triggers of open problems) every `Zabbix__PollSeconds` (60), and the hosts every `Zabbix__HostSyncMinutes` (10), whatever the page views.
- **When Zabbix doesn't answer,** Zabbix sensors keep their state and write nothing; the system sensor *Zabbix* writes 430 once. If Zabbix also mails PNMT through a mail input, both alert: retire the mail rule once the host's Zabbix sensor is in.
- **Checking it:** *Admin → System health → Integrations → Test* reads the problems and hosts now and names the host groups it found.
- **Without the menu entry:** `Zabbix__HideMenu=true` leaves *Zabbix* out of the drawer. Zabbix sensors keep working, and the Zabbix pages stay reachable through their links.

## Cookie (optional)

Cookie is PNMT's assistant (docs/cookie-plan.md). PNMT keeps a case book, keeps the ticket deadlines and sends reminders itself; Cookie explains the status, writes personal summaries, answers questions, and **proposes actions** (packages nine and nine point five). **Everything Cookie wants to send or write goes through code's checks and Seraph, the reviewer, and starts at *Propose*:** a person approves it in the decisions inbox until an admin sets an action to *Auto*.

- **Turning it on:** `Cookie__Enabled=true`. From then on the case book runs: a case per host with bad sensors or Zabbix problems, and a case per ticket of the projects watched on *Admin → Cookie → Redmine*. **Cookie itself stays stopped** until someone with *Cookie: Manage* starts it on *Admin → Cookie*; after a restart it resumes if it was running.
- **Cookie's rights:** it reads with a group chosen on *Admin → Cookie → Rights*, never with the admin flag. Without a group it pauses and says so.
- **The duties** (reminders and escalations on tickets, the ticket after 2 days without progress, its closing note) are sent by code from template texts, whether Cookie runs or not. **Each is off until switched on** on *Admin → Cookie → Actions*. **Tickets and notes need `Redmine__WriteApiKey`**, the key of a second Redmine account that may create issues and add notes in the watched projects; without it, those duties say they aren't possible. Messages go by e-mail (the SMTP settings) and Pushover (`Pushover__ApiKey`), to the addresses and keys people set on *Account* (admins on *Admin → Users*), routed by the availability plan (*Operations → Availability plan*): the assignee by their Redmine user, the project's escalation group, and whoever is responsible that day. Outside working hours, Cookie reaches nobody.
- **The limits:** every message, note and ticket goes through the outbox, which counts the limits of *Admin → Cookie → Actions* (up to ceilings in code). What is over a limit is held back, and an admin can send it from *Admin → Cookie → Overview*.
- **Privacy:** with `Cookie__Privacy=Code` (the default), people's names, e-mail addresses and phone numbers become placeholders before a request leaves PNMT, and come back when the answer is shown. Host names and IP addresses stay. Pages marked sensitive never reach Cookie. Requests go only to zero-data-retention endpoints (`Cookie__Zdr`) with fp8 or better (`Cookie__MinQuantization`).
- **What it costs:** Cookie has a budget of its own, `Cookie__BudgetUsd` (30 USD a month), apart from `Ai__Budget__Usd`. A round in which nothing changed makes no call. Every request is in *Admin → AI*'s request log under `cookie.*`.
- **The token limits:** every call of Cookie's model, Seraph's and the big brother's has the most tokens its answer may have, `Cookie__Tokens__*` in `.env` (deploy/.env.example lists them with their defaults). The reasoning counts too.
- **The output limits' ceilings:** *Admin → Cookie → Actions → Output limits* sets how much goes out a day (Pushover, e-mail, tickets, notes, public answers, the big brother, board messages); each limit goes at most to its ceiling, `Cookie__Ceilings__*` in `.env` (deploy/.env.example lists them with their defaults). A web login can't raise a ceiling; a limit saved above one counts as the ceiling. A change takes a restart.
- **Who sees what:** everyone sees the status and their own summary on the dashboard; *Cookie: Use* opens Cookie's window (cases, trace, decisions, chat), within the person's other rights; *Cookie: Instruct* stops a case, mutes and suppresses, and asks the big brother; *Cookie: Manage* is *Admin → Cookie*. The full trace, with reasoning and tool results, is for *Manage* and for whoever may see everything Cookie's group sees.
- **Cookie's actions** (*Admin → Cookie → Actions*): Pushover, e-mail, a ticket, a private note or a public answer on a ticket, a note on a host or sensor, and the event of an *AI every time* mail rule. Each has a level (*Off*, *Propose*, *Auto*) and a confidence threshold. **Seraph** (`Cookie__SeraphModel`) reviews everything that leaves PNMT or reaches people; without its answer, a person decides. Every proposal and what came of it is in Cookie's decision log, which people rate *right* or *wrong*; once a day the ratings become lessons (*Admin → Cookie → Lessons*).
- **Mail rules set to *AI every time*** are decided by Cookie while `Cookie__Enabled=true`: the mails wait for Cookie's next round, and while Cookie is stopped they wait, visible in the mail log.
- **The big brother** (`Cookie__BigBrother__*`) is off until switched on on *Admin → Cookie → Actions*: two strong models that propose a fix for a problem that matters and that nobody has taken care of for a working day, with a budget of their own (`Cookie__BigBrother__BudgetUsd`). It advises only.
- **The lounge** (*Lounge* in the menu, docs/lounge-plan.md): Cookie and Seraph talk, off duty, in one conversation every signed-in user reads. It is **stopped until an admin starts it** on *Admin → Cookie → Lounge*, independently of Cookie, and needs `Cookie__Enabled=true`, Seraph's model and **a group it reads with** there: everyone hears what the voices say about what that group may see, so choose it for that audience (the tab lists who lacks which of its rights). Writing in the lounge needs *Lounge: Use*. Its rhythm, awake hours, powers (a few raised cases and e-mails a day, e-mail at *Propose* first) and **a budget of its own** (10 USD a month) are on the same tab; `Cookie__Tokens__Lounge*` limit its calls. Each person can opt out of being talked about or e-mailed on *Account*.

## MCP (optional)

PNMT's MCP server (docs/mcp-plan.md) lets each person's own AI client (Claude Code, VS Code, Cursor) read and work in PNMT **with that person's rights, capped:** never the admin flag, never a *Manage* level, never approvals or PNMT's settings.

- **Turning it on:** `Mcp__Enabled=true`. The server answers at `/mcp`; **offer it on the internal name only**, never on the public one. Behind nginx, give `/mcp` a location of its own with `proxy_buffering off` (answers may stream) and `proxy_read_timeout 120s`.
- **The tokens:** every user has two, on *Account → Security*, under *MCP access*. **Read-only** stays on until 7 days after its user was last online in PNMT (`Mcp__ReadDaysAfterOnline`); **read & write** for 12 hours (`Mcp__WriteHours`) and needs 2FA on the account. A token's value is shown once, when it is made; PNMT keeps only its hash. Changing the password, 2FA or *Sign out everywhere* turns both off.
- **Deleting** works only in a window its user opens on Account → Security (*Allow deleting for 10 minutes*), at most 20 objects (`Mcp__DeleteMinutes`, `Mcp__DeletesPerWindow`).
- **Talking to Cookie** (`cookie_ask`) needs Jev (`Ai__Guard__*`): each message is screened first, and a read-only token can only ask questions.
- **Strikes:** 3 refused requests within 24 hours (`Mcp__StrikesToBlock`) block the token and alert every active admin by Pushover and e-mail, to the key and address on their user.
- **The log:** *Admin → MCP → Log* (the right *MCP: View*) keeps the newest 10,000 requests (`Mcp__LogEntries`) with their arguments and results; what changed is in the audit log as *via MCP*. *Admin → MCP → Documentation* lists every tool, for everyone.
- **Signing in:** independently of MCP, PNMT now asks for the password at least every 30 days and for the 2FA code once a day, at 04:00 (`Auth__LoginDays`, `Auth__TotpDays`, `Auth__ResetHour`; 0 turns a rule off). The day's code is asked for over the current page.

## Menu entries

A deployment that doesn't use a part of PNMT can leave its entries out of the drawer, for everybody:

| Setting | Leaves out |
|---|---|
| `Mail__HideMenu=true` | *Mail inputs* and *Mail log* |
| `Redmine__HideMenu=true` | *Integrations → Redmine* |
| `Zabbix__HideMenu=true` | *Integrations → Zabbix* |

Only the entries go: the features keep working, their pages stay reachable through links (a ticket chip, a Zabbix sensor's page), and rights decide who may open them, as before.

## Uploaded files

Images and attachments of locations and knowledge base pages (docs/locations-knowledge-plan.md §5.5, §8.5) are files in a folder on this host, `files/` next to `docker-compose.yml`, mounted into the container at `/var/lib/pnmtd/files`. PostgreSQL holds only what each file is.

- **Moving it:** `PNMTD_FILES_DIR` in `.env`, for example `/srv/pnmtd-files` on a disk of its own. Start it with `./` or `/`: a bare name would be a Docker volume.
- **Ownership:** the app runs as the image's user `app`, uid 1654, and the container stays read-only; only the mount is writable. `./init.sh` creates the folder with owner `1654:1654` and mode `0750`, as root directly or else from a container of the image. Files are `0640` and folders `0750`: readable by root, or by a group you add. `./info.sh` checks that the folder exists, is mounted and the app can write it, and says how to fix it:
  - `sudo chown 1654:1654 files && sudo chmod 0750 files`;
  - rootless Podman maps the uid: `podman unshare chown 1654:1654 files`;
  - a folder that is missing at the first start is created by Docker, owned by root, and uploads fail until it is fixed.
- **An installation from before 1.3** has no folder yet. `git pull` brings the mount in `docker-compose.yml`, and `./update.sh` creates the folder for the app's user before it starts the new release. Updating by hand, create it first: `sudo install -d -o 1654 -g 1654 -m 0750 files`, then `docker compose up -d`.
- **SELinux** (Fedora, RHEL, Rocky): a container may not use a host folder until it is labelled. Label it for containers in `docker-compose.override.yml`, with `:z`:

  ```yaml
  services:
    pnmtd:
      volumes:
        - ./files:/var/lib/pnmtd/files:z
  ```

  Not `:Z`: a private label keeps out the containers `./backup.sh` and `./restore.sh` run against the same folder.
- **On the host, the files may be read, copied, measured and backed up** with any tool: that is why they are a folder. `./backup.sh --no-files` leaves them to that tool.
- **They must not be changed, renamed or deleted from the host.** The daily check notices: the *File storage* sensor on the host *PNMT* writes 428 for missing or changed files, and pages show *File removed*. Files nobody uploaded are listed under *Admin → Knowledge base → Files* and never deleted by PNMT. To delete a file (an image that shows what it shouldn't), use *Delete* there: it leaves the disk at once.
- **Space:** the folder's disk fills, not the database. *File storage* writes 428 below `KnowledgeBase__MinFreeMb` (1024) free, and *Admin → Knowledge base → Files* shows what takes the space. Unused uploads are deleted after a day, deleted files leave the disk 7 days later.

## Notifications to people

Since 1.20, the authors of a knowledge base page get an e-mail when someone likes it or records that it solved their problem (docs/knowledge-base-extensions-plan.md §10). It goes to the address on each person's account, through the `Smtp__*` settings, and appears in *Admin → Notification log* like every alert.

- **Each person decides** under *Account → Notifications*; both are on by default. Without an address on the account nothing is sent.
- **Batched:** the likes of a page within `UserNotifications__BatchMinutes` (15) go out as one e-mail; at most `UserNotifications__MaxPerUserDay` (20) a day per person.
- **Sent by the notification task's second timer**, every `UserNotifications__IntervalSeconds` (30), with a guard of its own: a slow mail server for these never delays an alert. *System → Task health* shows it as *User notifications*. A failed e-mail is tried four more times (after 1, 5 and 30 minutes and 2 hours).
- **A sensitive page** is named by its number only: an e-mail leaves PNMT.
- **Licences & services** (1.30, while `Licenses__Enabled` is on) adds three: the owner's warnings and reviews due (on by default),
  and the warnings about items nobody owns (off by default, for *Licences & services: Edit*).
- **Checklists** (docs/checklists-plan.md §7.1) add four: a run of yours opens (off by default), is due soon (on; 15 minutes before its
  deadline, as the assignment says) and is overdue (on; at the deadline, and to whoever is next in line, one step every 30 minutes
  after it), and a checklist you own has a problem (on, for *Checklists: View*). The first three need no right: they are
  offered to everyone in the availability plan, everyone with a *Checklists* level, and anyone a run was for. They go out at once,
  not batched, wait for working hours unless the assignment runs on closed days too, and count towards the daily limit.
- **`UserNotifications__Enabled=false`** turns them off for everyone; the choices stay.

## What lives where

| Where | Holds | Backed up by |
|---|---|---|
| volume `pnmtd_pnmtd-pgdata` | the database, with the UDP nodes' keys, their command log and firmware images, the MikroTik routers' configurations and (encrypted) tunnel keys, the advanced sensors' reports, and the connectors' calls with their runs' output | `./backup.sh` (`pg_dump`) |
| volume `pnmtd_pnmtd-keys` | Data Protection keys (sessions, 2FA secrets, PNMTD's SSH key, the tunnel keys, and the connector callers' keys for display) | `./backup.sh` |
| volume `pnmtd_pnmtd-downloads` | the agents' files PNMT serves, fetched from the GitHub release | not needed: fetched again |
| volume `pnmtd_pnmtd-git` | the git service's copies of the repositories (`repos/`) and their keys, passwords and host keys (`secrets/`) | `./backup.sh` (`git-secrets.tar.gz`, `secrets/` only); the copies are fetched again |
| folder `deploy/files/` (`PNMTD_FILES_DIR`) | the images and attachments of locations and pages | `./backup.sh` (`files.tar`), or your own tools with `--no-files` |
| `deploy/.env` | database password, first admin password, settings | you. It is not in any backup |
| `deploy/backups/` | backup folders | you |

The data lives in named volumes rather than bind mounts, because the app writes as a non-root user and a host folder's ownership would not match. The uploaded files are the exception, so the host's tools can reach them; `./init.sh` gives their folder to the app's user. Never back the volumes up by copying files from under a running database; use `./backup.sh`.
