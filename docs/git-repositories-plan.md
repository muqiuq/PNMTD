# Plan: Git repositories, fetched by a container of their own, browsed in PNMT, and knowledge base pages that follow a Markdown file

| | |
|---|---|
| Status | **Built (§20 *As built*). Released in 1.34.0.** Plan revision 2: the answers applied (§19.2). **A linked page's title is its file's first heading**, and follows it like the content. **HTTPS can skip certificate verification**, per repository. *Repositories* is a new rights area. Revision 1 locked the content only, and left private CAs for later |
| Date | 2026-11-29 |
| Scope | **Repositories:** adding git repositories of **any host**, **over SSH** (a key pair of their own each) **or HTTPS** (public, or with a user name and password; **certificate verification can be skipped**). **Fetching** them by interval (**24 hours by default, 5 minutes at the shortest**) and on demand, into **a container of their own with its own volume**, and **showing what that volume holds**. **Browsing** them. **Linked pages:** a knowledge base page whose content **is a Markdown file of a repository**, and whose title is its first heading. Both change only when the file changes, and **can't be edited in PNMT** |
| Not in scope | Writing to repositories (no commits, no pushes). Plain `http://` and `git://`. Git LFS content, submodules (shown, never followed). Commits, diffs and search in the browser (§18, later). Repositories over MCP or for Cookie (§11). Private CAs for self-hosted HTTPS servers (later: skipping verification covers them for now, §5.3) |
| Replaces | **docs/knowledge-base-repositories-plan.md** (2026-11-24, never built, removed with this revision): GitHub only, deploy keys, every 15 minutes, under *Knowledge*. Its analysis of the knowledge base and of running git safely is kept here, shortened and checked against 1.33. Its codes 435 and 436 have since been taken (Rollouts, Checklists) |
| References | **docs/mikrotik-plan.md §3.4:** the WireGuard gateway `pnmtd-wg`, the pattern of a second container of the same image. **docs/locations-knowledge-plan.md §5–§7:** pages, revisions, rendering, machine access. **docs/licences-plan.md §13:** a feature that is off until it is turned on. **git and OpenSSH:** `clone --bare`, `ls-remote --symref`, `ls-tree`, `cat-file`, `protocol.allow`, `GIT_SSH_COMMAND`, `GIT_CONFIG_COUNT`, `ssh-keygen -t ed25519`, `ssh-keyscan` |
| Target | 1.34.0 |

**Words.**

- ***A repository*** is a git repository added to PNMT: one URL, one branch.
- ***The git service*** is `pnmtd-git`, the container that runs git and ssh. ***Its volume*** is `pnmtd-git`.
- ***The copy*** is the git service's bare clone of a repository.
- ***The credentials*** are a repository's SSH key pair, or its HTTPS user name and password. Public HTTPS repositories have none.
- ***A fetch*** brings the copy up to the branch's newest commit, then brings the linked pages up to the copy.
- ***A linked page*** is a knowledge base page whose content and title come from one Markdown file of a repository, ***its source***.
- ***The file's title*** is the text of its first heading (§7.2).
- ***Unlinking*** makes a linked page an ordinary page again, editable, with the text it last had.

---

## 1. Summary

| Topic | Decision |
|---|---|
| **Where git runs** | **In `pnmtd-git`**: the app's image, run as `pnmtd repositories service`, turned on by `COMPOSE_PROFILES=repositories` (`./init.sh --repositories`), as `pnmtd-wg` is by `wireguard`. **The app never starts git.** The git service gets **no database, no key ring, no `.env`** (§4) |
| **Its volume** | **One volume, `pnmtd-git`:** `repos/` (the copies: not backed up, refetched) and `secrets/` (credentials and pinned host keys: **in `./backup.sh` as `git-secrets.tar.gz`**) (§14.5) |
| **Hosts** | **Any:** GitHub, GitLab, Gitea, Bitbucket, a server of one's own. `Repositories__AllowedHosts` can narrow it down; empty means any (§5.1) |
| **SSH** | **A key pair per repository**, Ed25519, made in the git service when the repository is added. **The UI shows the public key** to add as a read-only deploy key. **The private key never leaves the volume.** *Replace key* makes a new one (§5.2) |
| **HTTPS** | **Public** (no credentials) **or basic auth** (user name and password, or a token as the password). **The password is written once and never shown again**; it lives in the git service's volume, like the keys. ***Skip certificate verification***, per repository, for self-hosted servers with their own certificates: audited, and marked on the list (§5.3) |
| **Host keys** | **Pinned per repository.** GitHub's, GitLab.com's and Bitbucket's published keys are built in. **Any other host's key is shown with its fingerprint and trusted by a person** (*Trust this host key*, audited). A changed key fails until trusted again (§5.4) |
| **Branch** | **One per repository**, picked from the branches the *Test* lists; **the remote's default branch unless another is picked** (§5.5) |
| **When** | **Every 24 hours by default**, at the shortest every 5 minutes, at the longest every 7 days. **A switch *Fetch automatically***: off, only *Fetch now* fetches. ***Fetch now*** on the list and on the repository (§5.6) |
| **Storage** | **The list shows each copy's size, their total, and the volume's free and total space**, as the file storage does. **A copy over `MaxRepositoryMb` (1 GB)** is refused, and **less than `MinFreeMb` (2 GB) free** raises an alarm (§5.8) |
| **Browsing** | **Folders, files, a folder's README below its listing, Markdown rendered, code highlighted, images shown, *Download*.** The branch's newest fetched commit only (§6) |
| **Linked pages** | **The text stays in `kb_pages.Content`**, so search, history, AI tags, MCP and the map keep working. **A fetch that changes the file writes a revision**, by the repository, with the commit in its note (§7) |
| **Read-only** | **The content and the title.** The title is the file's first heading, else its name, and follows it on every change. Summary, tags, status, links, sensitive and *Written with AI* stay PNMT's and editable (***Edit details***). **The UI's save, MCP's `kb_page_update` and *Restore this revision* refuse a changed content or title** with 409 `from_repository`: one check in `KbPageService` (§7.4) |
| **Linking** | **From the browser:** *Create page* (the title from the file, summary and tags prefilled from its front matter) or *Link to an existing page* (its text and title replaced, as a revision). One file, one page. ***Unlink*** on the page (§7.2) |
| **When the file goes** | **The page keeps its text**, becomes *Needs review* and says so. Renames aren't followed in version 1 (§7.6) |
| **Credentials in a file** | **The fetch scans the new lines** (`SecretScanner`). **A finding marks the page sensitive** (no AI, no MCP) (§7.7) |
| **Menu** | ***Admin → Git repositories*** (`/admin/repositories`), only while the git service is configured (§9) |
| **Rights** | **A new area *Repositories*:** *View* browses and fetches, *Manage* adds, changes and removes. **Linking needs *Knowledge base: Edit* and *Repositories: View*** (§10) |
| **Alarms** | **A system sensor *Git repositories*:** **431 `REPOSITORY_FETCH_FAILING`** after 3 failed fetches in a row, **432 `REPOSITORY_SERVICE_PROBLEM`** when the git service doesn't answer or its volume is nearly full (§5.9) |
| **Without it** | **Without the profile nothing new runs**, the menu entry isn't there, and pages stay as they are (§16) |

---

## 2. Today (1.33)

| What | Where | Today |
|---|---|---|
| **A second container** | `deploy/docker-compose.yml` (`pnmtd-wg`), `PNMTD/Cli/WireGuardCommand.cs`, `Dockerfile` | The same image with another command, under a compose profile, hardened (`read_only`, tmpfs `/tmp`, `cap_drop: [ALL]`, `no-new-privileges`), with a health check of its own. **The runtime image has no `git` and no `ssh`** |
| **The app's container** | compose `pnmtd` | uid 1654, `read_only`, no capability, **all of `.env` (`env_file`)**: the database password, SMTP, AI keys |
| **A page's content** | `KbPageEntity.Content` | Markdown, at most `KnowledgeBase:MaxPageBytes` (1 MB). `PlainText`, `TagsText` and the search vector are derived on each commit (`KbRevisions.CommitAsync`) |
| **Who writes content** | `KbPageService` | **`UpdateAsync`** (the UI's save, **and MCP's `kb_page_update`**, `KnowledgeWriteTools.KbUpdateAsync`, which sends the current content when none is given), **`RestoreRevisionAsync`**, **`RedactAsync`**. Nothing else assigns `Content` |
| **Credentials in a save** | `KbPageService.CheckCredentials`, `PNMTD/Ai/SecretScanner.cs` | New lines that look like credentials are refused with 422 `looks_like_credential` |
| **Revisions by no person** | `KbRevisions.As`, `KbRevisionEntity.Via` | `As` names the actor; `Via` is `null` or `mcp` |
| **Rendering** | `renderMarkdown.ts` | GitHub Flavored; **raw HTML is text; images only from `/api/v1/files/…`**, others *external image, not loaded* |
| **The edit page** | `KbEditView.vue` | Details above, `MarkdownEditor` below |
| **Disk space shown** | `FileAdmin.Storage()` | `DriveInfo` of the files folder: free and total, against `KnowledgeBase:MinFreeMb`; 428 when short |
| **A feature that is off until turned on** | `LicenseSetup.Enabled`, `SystemInfo.Licenses`, `navigation.ts` (`feature: 'licenses'`), `RightsCatalog.Visible` | The menu entry, the area and the endpoints exist only while it is on |
| **The menu's Admin group** | `PNMTD.WebUI/src/layouts/navigation.ts` | Users, Groups, Audit log, MCP, System health, AI, Cookie, Location fields, Knowledge base settings, Key values, Debug. **Every icon is used once** |
| **Status codes** | `PNMTD.Lib/Models/PNMTStatusCodes.cs` | System sensors use 420–439 and the warning twins. **423, 424, 431 and 432 are free**; 435 (Rollouts) and 436 (Checklists) are taken |

**Findings.**

- **One check in `KbPageService` closes every door** to a linked page's content and title: the UI, MCP and restore all pass through it (§7.4).
- **If the text stays in the database, every feature of a page works for linked pages unchanged**; the git service is needed only to browse and for images (§7.1).
- **The app holds all of `.env`.** If git ran in the app's container, a flaw in git or ssh reached everything. In a container with nothing but the repositories, it reaches the repositories (§4.1).

---

## 3. Requirements

| # | Requirement |
|---|---|
| R1 | **Repositories can be added** in the UI, over SSH or HTTPS, from any host |
| R2 | **SSH: a key pair per repository**, made by PNMT; the public key is shown, the private key never |
| R3 | **HTTPS: public, or basic auth**, with an option to **skip certificate verification** |
| R4 | **The fetch interval is set per repository:** 24 hours by default, 5 minutes at the shortest. **Fetch now** at any time |
| R5 | **Which repositories fetch by themselves (*Fetch automatically*), and which branch, is configurable** |
| R6 | **git runs in a container of its own, with a volume of its own** |
| R7 | **The storage the repositories use is shown** |
| R8 | **Repositories can be browsed** |
| R9 | **A knowledge base page can be linked to a Markdown file**; its content and its title (the file's first heading) then follow the file and **can't be edited in PNMT**. Everything else about the page can |
| R10 | **An admin menu entry of its own** |
| R11 | **Nothing that exists breaks** (§16) |

---

## 4. The git service, `pnmtd-git`

### 4.1 Why its own container, and why it holds so little

**git and ssh parse what a remote sends**: pack files, refs, the SSH handshake. A flaw there is the likeliest way in through this feature, and a repository URL can point anywhere.

| git runs in … | A flaw in git or ssh reaches |
|---|---|
| The app's container | **Everything:** the database, the key ring, all of `.env` |
| A container like `pnmtd-wg` (database, key ring) | The same, one hop further |
| **`pnmtd-git` as planned** | **The copies and the repositories' credentials.** Not the database, the key ring, `.env`, sessions or users |

**So `pnmtd-git` knows a repository only by its id, its URL and its credentials, all in its volume.** The app holds names, branches, intervals, states, the public key and the linked pages.

### 4.2 What each container holds

| | `pnmtd` (the app) | `pnmtd-wg` | **`pnmtd-git`** |
|---|---|---|---|
| Command | (default) | `wireguard gateway` | **`repositories service`** |
| Turned on by | Always | `COMPOSE_PROFILES=wireguard` | **`COMPOSE_PROFILES=repositories`** |
| User | 1654 | root, two capabilities | **1654, no capability** |
| Database, key ring | Yes, read-write | Yes, read-only | **No** |
| `.env` | All of it | A few settings | **A few settings** (§14.1) |
| Volumes | keys, downloads, files | keys (ro) | **`pnmtd-git`** |
| Networks | default, **git** | default | **git only** |
| Runs git, ssh | **Never** | Never | **Yes** |

### 4.3 Its volume

```
/var/lib/pnmtd/git/                 the volume pnmtd-git, 0700, owned by app
  repos/{id}.git/                   the bare copies: a cache, not backed up
  secrets/{id}/                     0700, backed up (§14.5)
    remote                          the URL, fixed when the repository is added (§5.1)
    settings                        HTTPS: skip certificate verification or not (§5.3)
    id_ed25519, id_ed25519.pub      SSH: the key pair (0600)
    basic                           HTTPS with basic auth: user name and password (0600)
    known_hosts                     SSH: the pinned host key (§5.4)
```

**Ids are GUIDs, the only thing from a request that becomes a file name.**

### 4.4 Its API

Plain HTTP on port 8081, on the `git` network only, never published. Every call but `/healthz` carries `Authorization: Bearer <PNMTD_GIT_KEY>`, compared in constant time.

| Call | |
|---|---|
| `GET /healthz` | 200 with git's and ssh's versions. No key (the health check) |
| `POST /v1/repos/{id}` | `{ url, auth: ssh\|none\|basic, username?, password?, skipTlsVerify? }`. Writes `remote`, `settings` and the credentials; **for SSH makes the key pair**. Answers the public key and its SHA256 fingerprint. 409 if the id exists |
| `PUT /v1/repos/{id}/credentials` | **Replaces** them: a new key pair, or a new user name and password. Same URL. Answers as above |
| `PUT /v1/repos/{id}/settings` | `{ skipTlsVerify }`, HTTPS only (§5.3) |
| `GET /v1/repos/{id}/credentials` | Kind, public key, fingerprint, user name. **Never the password or the private key** |
| `POST /v1/repos/{id}/host-key` | `{ key }`: pins the host key the last `check` was offered (§5.4) |
| `POST /v1/repos/{id}/check` | `ls-remote --symref`: the default branch, the branches (at most 500) and their heads, or a failure: `host_not_allowed`, `host_key_unknown` or `host_key_changed` (with the offered key and its fingerprint), `certificate_invalid` (with curl's reason), `auth_refused`, `not_found`, `redirected` (with the address), `network`, `timeout` |
| `POST /v1/repos/{id}/fetch` | `{ branch }`: `ls-remote`, then clone or fetch if the head moved. Answers the heads before and after, and the copy's size |
| `GET /v1/repos/{id}/tree?commit=&path=` | A folder: name, kind (file, folder, symlink, submodule), size, blob |
| `POST /v1/repos/{id}/stat` | `{ commit, paths[] }`: each path's blob, or *missing* (the fetch's cheap comparison, §7.5) |
| `GET /v1/repos/{id}/blob?commit=&path=&max=` | The bytes, streamed. 413 above `max` |
| `GET /v1/repos/{id}/log?commit=&path=&limit=` | Commits: SHA, subject, author's name, date |
| `GET /v1/storage` | The volume's free and total space, and each copy's size |
| `DELETE /v1/repos/{id}` | The copy and the secrets gone |

- **The URL is never sent again after `POST /v1/repos/{id}`.** A taken-over app can't make the git service send a repository's credentials to another host (§15.4).
- **`pnmtd repositories status`**, run in the app's container, prints the git service's health and its copies, as `pnmtd wireguard status` does for the gateway.

### 4.5 Without the git service

- **Profile off** (`Repositories__ServiceKey` unset in the app): no menu entry, no area, the endpoints answer 404 `repositories_disabled`, as Licences do. Linked pages stay readable, with their text.
- **Down** while repositories exist: browsing and the linked pages' images say *The git service doesn't answer*. Fetches wait. After 3 minutes, 432 (§5.9). **Linked pages are read from the database as always.**

---

## 5. Repositories

### 5.1 Adding one

```
┌ Add a git repository ────────────────────────────────────────────────────┐
│ URL          git@git.example.com:infra/network-docs.git                   │
│              (ssh://…, git@host:path, or https://…)                       │
│ Name         Network docs                                                 │
│ Access       ● SSH key (made for this repository)                         │
│              ○ HTTPS, public   ○ HTTPS, user name and password            │
│              (HTTPS: ☐ Skip certificate verification)                     │
│                                                            [Next]         │
├───────────────────────────────────────────────────────────────────────────┤
│ Add this key to the repository as a read-only deploy key:                 │
│   ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI… pnmt:network-docs      [Copy]    │
│   SHA256:q3x…                                                             │
│   GitHub: Settings → Deploy keys · GitLab: Settings → Repository →        │
│   Deploy keys · Gitea: Settings → Deploy keys · Bitbucket: Access keys.   │
│   Leave write access off: PNMT only reads.                                │
│                                                                           │
│ [Test]  ⚠ git.example.com offers the host key SHA256:7f2…  [Trust]        │
│         ✓ Read access · default branch main · 4 branches                  │
│ Branch             main ▾                                                 │
│ Fetch every        24 hours ▾        ☑ Fetch automatically                │
│                                                     [Cancel]  [Add]       │
└───────────────────────────────────────────────────────────────────────────┘
```

1. **The URL** is `ssh://[user@]host[:port]/path`, `user@host:path` or `https://host/path`. **Anything else is refused:** `http://`, `git://`, `file://`, `ext::`, a host starting with `-`, credentials in the URL (*Enter them below*). With `Repositories__AllowedHosts` set, the host must be in it (`host_not_allowed`). **The URL can't change afterwards:** another URL is another repository (§19.1).
2. ***Next*** stores the repository (*Not tested yet*) and calls `POST /v1/repos/{id}`. **For SSH the UI shows the public key**, its fingerprint and where the common hosts take it. For HTTPS with basic auth, the password goes with this call and is never shown again.
3. ***Test*** runs `check`. **An unknown host key** shows its fingerprint with *Trust* (§5.4). On success the branches are listed and the default branch is picked. Failures say what to do: `auth_refused` *The host doesn't accept the key yet: add it, then Test again*; `not_found` *No such repository, or no access to it*; `redirected` *The host answers at https://…: add that address instead*; `certificate_invalid` *The certificate isn't trusted (self-signed certificate in chain): if the server is yours, Skip certificate verification* (§5.3).
4. ***Add*** starts the first fetch once *Test* passed. Without, the repository stays *Not tested yet*, with no alarm and no fetch until a *Test* passes.

- **Audit:** `RepositoryAdded` with the URL, the kind of access and the key's fingerprint.
- **The dialog says:** *Everyone with Repositories: View can read every file of this repository.*

### 5.2 SSH keys

- **One pair per repository, Ed25519**, made by `ssh-keygen -t ed25519 -N "" -C "pnmt:<name>"` in `secrets/{id}/`. **The private key never leaves the volume:** not in an answer, the database, a log or the app.
- **A key per repository** because GitHub, GitLab and Gitea accept a deploy key for one repository only, and because one repository's key then opens nothing else.
- **No passphrase:** it would sit next to the key. The protection is that only `pnmtd-git` mounts the volume, and that a read-only deploy key reads what the copy holds anyway.
- **The app keeps the public key and its fingerprint** (`repositories.PublicKey`), to show them while the git service is down.
- ***Replace key*** (Manage): a new pair at once, the old one deleted. *Fetching fails until the new key is added; remove the old one (SHA256:…) on the host too.* Audited (`RepositoryCredentialsReplaced`, both fingerprints).
- **A lost key** (the volume gone, restored without `git-secrets.tar.gz`): *The key is gone from the git service: Replace key, and add the new one on the host.* The pages keep their text.

### 5.3 HTTPS

- **Public:** no credentials, `GIT_TERMINAL_PROMPT=0`. A private repository fails at once with *Not found, or not public*.
- **Basic auth:** a user name and a password. **GitHub, GitLab, Gitea and Bitbucket want a token as the password**; the dialog says so.
  - Stored in `secrets/{id}/basic` (0600), **write-only**: the UI shows *Password set · Replace*. `RepositoryCredentialsReplaced` is audited, without the password.
  - **Handed to git through its environment only:** `GIT_CONFIG_COUNT=1`, `GIT_CONFIG_KEY_0=http.extraHeader`, `GIT_CONFIG_VALUE_0=Authorization: Basic …`, never on a command line, never in the copy's config, as GitHub's own `actions/checkout` does.
- **Redirects aren't followed** (`http.followRedirects=false`), so the credentials go only to the host that was entered. A host that redirects fails the *Test* with `redirected` and the address it named.
- **Certificates are checked** against the image's CA bundle.
- ***Skip certificate verification*** (a switch per HTTPS repository, Manage, off by default), for self-hosted servers with a self-signed certificate or a private CA:
  - **git gets `http.sslVerify=false`** through the same environment variables, **for that repository's calls only**; every other repository, and the app, still verify;
  - **stored in the git service** (`secrets/{id}/settings`) next to the URL, set with `POST /v1/repos/{id}` or `PUT /v1/repos/{id}/settings`, so it travels with what it protects;
  - **the dialog warns**: *Anyone between PNMT and the server can read and change what PNMT fetches.* **With basic auth** it adds: *… and read the password.* Turning it on needs a second click on that warning;
  - **shown** on the list and the repository as ⚠ *Certificate not verified*, and in `deploy/README.md`;
  - **audited**, on and off (`RepositoryChanged`, *certificate verification off*).
- **Private CAs** from *Admin → Certificates*, so a self-hosted server can be verified instead, are later work (§18).

### 5.4 Host keys

- **Strict:** `StrictHostKeyChecking=yes` with `secrets/{id}/known_hosts` as the only known-hosts file. **An unknown or changed host key fails the call; it is never added by itself.**
- **Built in:** the published host keys of `github.com` (and `[ssh.github.com]:443`), `gitlab.com` and `bitbucket.org`, in `PNMTD/Repositories/Service/known_hosts`, with a test that pins their fingerprints to the hosts' documentation. **A repository on one of them is pinned to them when it is added**, with nothing to confirm.
- **Any other host:** `check` answers `host_key_unknown` with the key `ssh-keyscan` got and its SHA256 fingerprint. The UI shows it with *Compare this with what the server's administrators publish*. ***Trust*** (Manage) pins it (`host-key`), audited (`RepositoryHostKeyTrusted`).
- **A changed key** fails with `host_key_changed`, showing old and new fingerprints, and the repository fails until a person trusts the new one. **Never silently.**

### 5.5 The branch

- **One per repository.** The *Test* lists the branches; **the default branch is picked unless another is.**
- **Changing the branch** (Manage) fetches the new branch at once. The linked pages follow it; files missing on it follow §7.6.
- Tags and other refs aren't fetched (`--single-branch --no-tags`).

### 5.6 When

- **`FetchMinutes` per repository**, one of *5 min, 15 min, 30 min, 1 h, 3 h, 6 h, 12 h, **24 h** (the default), 7 days*.
- ***Fetch automatically*** (on by default): **off, the repository is fetched only by *Fetch now***. The copy and the linked pages stay as they are.
- ***Fetch now*** on the list and on the repository, for *Repositories: View*: it joins a fetch that is running.
- **The task** (`RepositoryFetchTask`, a `BackgroundService`) looks every minute for repositories that are due, **at most `MaxParallelFetches` (2) at once**, one fetch per repository at a time.
- **After a failure** the next try comes after the interval, but at most an hour later.

### 5.7 A fetch

1. **The app calls `fetch`.** The git service runs `ls-remote`; if the head is the copy's, it answers *unchanged*.
2. **Otherwise it fetches** (the first time: `clone --bare --single-branch --branch <branch> --no-tags`). **It watches the copy's size while git runs**, and above `MaxRepositoryMb` kills git and removes what the fetch added (`repository_too_large`). **Refs move only when a fetch completes**, so browsing never sees half a fetch.
3. **The app brings the linked pages to the new head** (§7.5), and records the head, the time, the size and the pages changed on the repository and in the fetch log (`repository_fetches`, 30 days).

### 5.8 Storage

```
Admin › Git repositories                                                         [Add]
┌───────────────────────────────────────────────────────────────────────────────────┐
│ Storage  1.4 GB in 6 repositories · 37.2 GB free of 50 GB                          │
│ ████░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░                                 │
├───────────────────────────────────────────────────────────────────────────────────┤
│ Name           URL                           Branch  Fetched       Size    Pages   │
│ Network docs   git@git.example.com:infra/…   main    ✓ 3 h ago     84 MB   12      │
│ Runbooks       https://github.com/acme/…     main    ✓ 20 min ago  1.1 GB  4       │
│ Vendor notes   https://gitlab.com/…          docs    ✗ failing 2 d 3 MB    0       │
│ Lab configs ⚠  https://git.lab.local/…       main    ✓ 1 h ago     12 MB   2       │
│                ⚠ Certificate not verified                                          │
│                                                            [Fetch now] per row     │
└───────────────────────────────────────────────────────────────────────────────────┘
```

- **Each copy's size** is measured by the git service after each fetch (the bytes of `repos/{id}.git`) and kept in `repositories.SizeBytes`.
- **The volume's free and total space** come from `GET /v1/storage` (`DriveInfo`, as `FileAdmin.Storage()` does), read when the page opens.
- **Limits:**
  - **`MaxRepositoryMb` (1024)** per copy: a fetch that would pass it is stopped and the repository fails with *Larger than 1 GB*. The copy keeps its last good state;
  - **`MaxRepositories` (50)**;
  - **`MinFreeMb` (2048)** on the volume: below it, 432 and a warning above the list. Fetches still run, since the size watch stops runaway ones.
- **git keeps its packs together itself** (`gc --auto` after fetches). Nothing to do by hand in version 1.

### 5.9 Failures and the sensor

- **Each repository shows its state:** *Not tested yet*, *Cloning…*, *Up to date (abc1234, 3 h ago)*, *Failing since …: the host refuses the key*. Messages are shortened, without credentials.
- **The system sensor *Git repositories*** on the host *PNMT* (`SystemSensorKeys.Repositories`), **created with the first repository**, as Rollouts' and Logic's are:
  - **431 `REPOSITORY_FETCH_FAILING`** after `FailuresBeforeAlarm` (3) failed fetches in a row of a repository that has fetched before, naming the repositories;
  - **432 `REPOSITORY_SERVICE_PROBLEM`** when the git service hasn't answered `/healthz` for 3 minutes (the app asks every minute), or its volume has less than `MinFreeMb` free;
  - **220** when neither holds.
- **A repository with *Fetch automatically* off** raises nothing: it isn't fetched.

### 5.10 Changing and removing

- **Manage changes** the name, the branch, the interval, *Fetch automatically*, the credentials and *Skip certificate verification* (§5.2, §5.3) and the host key (§5.4). **Not the URL or the kind of access.** Audited (`RepositoryChanged`).
- **Removing** lists the repository's linked pages: **they are unlinked**, each with a revision *Unlinked: repository removed*, and keep their text. Then the git service deletes the copy and the secrets. *Remove the key or token on the host too.* Audited (`RepositoryRemoved`).

---

## 6. Browsing

```
Admin › Git repositories › Network docs › docs › runbooks           main @ abc1234 · 3 h ago
┌────────────────────────────────────────────────────────────────────────────────────────┐
│ Files │ Linked pages │ Settings │ Fetch log                                            │
├────────────────────────────────────────────────────────────────────────────────────────┤
│ 📁 ..                                                                                  │
│ 📁 images                                                                              │
│ 📄 vpn.md                 4.1 KB     KB-42 VPN setup for branch offices                │
│ 📄 firewall.md            2.7 KB     [Create page] [Link to a page]                    │
│ 📄 backup.sh              1.2 KB                                                       │
├────────────────────────────────────────────────────────────────────────────────────────┤
│ README.md (rendered)                                                                   │
└────────────────────────────────────────────────────────────────────────────────────────┘
```

- **`/admin/repositories/{id}/tree/{path}`:** breadcrumbs, folders first, sizes, **each Markdown file with its page or *Create page***, the folder's README below the listing, a filter on names.
- **`/admin/repositories/{id}/blob/{path}`:** one file.
  - **Markdown** rendered (§8), with a *Source* toggle;
  - **text and code** highlighted, up to `MaxBrowseFileBytes` (5 MB), larger files only *Download*;
  - **images** shown;
  - **anything else**: name, size, *Download*.
  
  Each file has *Copy path*, *Download*, and for Markdown *Create page* or *Link to a page*.
- **Symlinks** show as *Link to ../other.md*, never followed. **Submodules** show their URL. **LFS pointers** show *Stored in Git LFS: not in PNMT's copy*.
- **Always the newest fetched commit of the branch.** Commits, diffs and search come later (§18).
- **The tabs:** *Files*, *Linked pages* (each page with its path and state), *Settings* (Manage: §5.10, the public key, *Replace key*, *Trust*, *Remove*), *Fetch log* (the last 30 days: when, why, from and to, pages changed, error).

---

## 7. Linked pages

### 7.1 The text stays in the database

| | **The text in `kb_pages.Content`, a revision per change** (chosen) | Read from the copy on each view |
|---|---|---|
| Search, history, diffs, AI tags, MCP, the map, redaction | **Work unchanged** | Each needs a path to the git service |
| The git service down, the repository removed | **The pages stay** | Empty pages |

### 7.2 Linking

- ***Create page*** on a Markdown file (`.md`, `.markdown`):

  ```
  ┌ Create a page from docs/vpn.md ───────────────────────────────┐
  │ Title    VPN setup for branch offices   🔒 the first heading   │
  │ Summary  How the branch routers dial in   (from front matter)  │
  │ Tags     #vpn #wireguard                  (from front matter)  │
  │ Status   Published ▾                                           │
  │ Its title and content follow docs/vpn.md and can't be edited   │
  │ here.                                   [Cancel]  [Create]     │
  └────────────────────────────────────────────────────────────────┘
  ```

  - **The title is the file's title** (`MarkdownText.Title`, read with the same Markdig pipeline as the plain text, front matter skipped):
    1. **the first heading**, of any level, `#` or underlined, outside code blocks, **as a reader sees it**: `**VPN** setup [for branches](x.md)` → *VPN setup for branches*;
    2. **cut at a word to 160 characters** with *…* when longer;
    3. **no heading, or fewer than 3 characters:** the file's name, `vpn-setup.md` → *Vpn setup*.
    
    It is shown, not entered, with where it came from.
  - **Summary and tags** are prefilled from the front matter's `description` and `tags`, and editable. **Afterwards they, the status and the links are PNMT's:** a fetch never changes them (but §7.6).
- ***Link to an existing page***: a page picker (`LinkPicker`). *KB-42's title and text will be replaced by docs/vpn.md's (“VPN setup for branch offices”) and can no longer be edited here.* **Both are replaced as a revision**, so the old ones stay in the history.
- **A file is linked to one page at most** (`UNIQUE (SourceRepositoryId, SourcePath)`, archived pages included): `already_linked`, naming the page.
- ***Unlink*** (the page's More menu, *Knowledge base: Edit*): *KB-42 keeps its title and text and becomes editable here; changes in the repository no longer reach it.* A revision.
- **Audit:** `KbPageSourceLinked`, `KbPageSourceUnlinked`.

### 7.3 What a linked page shows

```
┌ KB-42  VPN setup for branch offices                  [Edit details] ⋮ ┐
│ Published · #vpn #wireguard · ♥ 3                                     │
│ ┌───────────────────────────────────────────────────────────────────┐ │
│ │ From Network docs · docs/vpn.md · main @ abc1234 · fetched 3 h ago│ │
│ │ Fix the VPN steps, Jane Doe, 2 days ago · Browse                  │ │
│ └───────────────────────────────────────────────────────────────────┘ │
│ (the content, rendered: §8)                                           │
└───────────────────────────────────────────────────────────────────────┘
```

- **The list and search** show a repository icon on linked pages. **A filter:** *From a repository / Written here*.
- **The history:** fetch revisions are by *Network docs*, `Via = repository`, with the commit and its subject as the note.

### 7.4 Read-only: the content and the title

| Door | For a linked page |
|---|---|
| **The UI's save** (`PUT /kb/pages/{id}`) | **Content and title must equal the current ones**, else 409 `from_repository` naming the field. Summary, tags, status, links, sensitive and *Written with AI* save as today |
| **MCP `kb_page_update`** | The same check (it sends the current content and title when it gives none). Its description says *Pages from a repository: everything but title and content* |
| ***Restore this revision*** | 409 `from_repository`, *Unlink to restore*. History and diffs stay readable |
| **Redact** (Admins) | **Allowed**, with *The repository still holds it: remove it there, or its next change brings it back* |
| **AI tags** | As today: they change tags only |

- **The check is one method**, `KbPageService.FromRepository(page, title, content)`, called by `UpdateAsync` and `RestoreRevisionAsync`.
- **The edit page** (`KbEditView`) becomes ***Edit details***: **the title in the header read-only**, with 🔒 *from docs/vpn.md*; the details form as today; and **instead of the editor the content as `MarkdownView`**, under the strip of §7.3 with *Change it in the repository · Unlink…*.

### 7.5 How a fetch updates the pages

**The rule: after every fetch, every linked page that isn't archived and whose `SourceCommit` isn't the repository's head is brought to it.** So a fetch that failed halfway, or a page restored from the archive, is caught up by the next one.

1. **`stat`** the pages' paths at the head.
2. **The blob is the page's `SourceBlob`:** only `SourceCommit` moves, no revision.
3. **Another blob:** the app reads it (`blob`, at most `MaxPageBytes`), checks it is UTF-8, scans it (§7.7), takes **its title** (§7.2), and **commits one revision** with the new content and, if it changed, the new title, by the repository (`KbRevisions.As`, `Via = "repository"`) with the note `abc1234 Fix the VPN steps (Jane Doe)` from `log -1 -- path`.
4. **Missing:** §7.6.

- **One transaction per page, the row locked** (`KbRevisions.LockAsync`), as a save is. A person saving the details meanwhile gets `edit_conflict` and saves again.
- **Linking, and restoring an archived linked page,** bring the page to the copy's head at once.
- **A force push** changes nothing about this: blobs are compared, not history.

### 7.6 When the file is gone or refused

- **Gone at the head** (deleted, renamed, or not on a new branch): **the page keeps its title and text, its status becomes *Needs review*** (the revision says why) and `SourceState = Missing`. The page shows *docs/vpn.md is gone from main since abc1234: link another file, or unlink.* **Back again** at the same path, it follows the file again; the status stays as a person left it.
- **Larger than `MaxPageBytes` (1 MB), or not UTF-8:** the page keeps its title and text, `SourceState = Refused`, the reason on the page and in the fetch log.
- **Renames aren't followed in version 1:** a renamed file is *Missing*, and *Link another file* picks the new path in two clicks. Following renames (`diff -M`) is §18's later work.

### 7.7 Credentials in a file

- **Each new text is scanned with `SecretScanner`**, over the lines that weren't in the old text, as `CheckCredentials` does for a save.
- **A finding marks the page sensitive** (no AI, no MCP, no Cookie), cancels a running AI scan, and is recorded in the auth log (`KbPageSensitivityChanged`). The revision says *Marked sensitive: lines 12, 30 look like credentials (GitHub token, password)*, never the text. A person may unmark it with the two statements, as today.
- **The text is updated anyway:** holding it back would show an old text as current. It is in the repository already; what PNMT can do is keep it from machines.

---

## 8. Rendering repository Markdown

**The same renderer** (`renderMarkdown.ts`) for linked pages and for files in the browser, with one more input, **a repository context** `{ repositoryId, commit, path }`. **Without one nothing changes.**

| In the file | Becomes |
|---|---|
| `https://…`, `mailto:`, `#anchor`, PNMT's own links | As today |
| **Relative** (`setup.md`, `../README.md#install`) or from the root (`/docs/setup.md`) | Resolved against the file's folder; above the root, text |
| … **to a linked file** | **A router link to its page** |
| … **to any other file or folder** | **A router link into the browser** (which needs *Repositories: View*) |
| **A relative image** | **From the copy at the page's commit** (below) |
| An external image (a badge) | As today: *external image, not loaded* |
| Raw HTML | **As today: text** |
| YAML front matter | Folded into a small table *Front matter* |

- **Images of a linked page** come from `GET /api/v1/kb/pages/{id}/source/{commit}/{*path}`: **for *Knowledge base: View***, **only images** (by their bytes, as `ImageCheck` does, and SVG with a sandboxing CSP), and only from the page's own repository. Everything else on that route is 404. Cached for a year, since a commit's file never changes.
- **Images in the browser** come from `GET /api/v1/repositories/{id}/raw/{commit}/{*path}` (*Repositories: View*).
- **In the history** a revision shows the images of **its** commit (`kb_revisions.SourceCommit`). A commit gone after a force push shows *Image no longer in the repository*.
- **The page's answer carries which relative targets are linked files** (`source.pages`), so the client needs no extra request.

---

## 9. The admin menu and the pages

- **The menu entry**, last but one in the *Admin* group, before *Debug*:

  ```ts
  { label: 'Git repositories', icon: 'pi pi-code', to: '/admin/repositories', name: 'repositories',
    right: ['Repositories', 'View'], feature: 'repositories' },
  ```

  - **`feature: 'repositories'`**: shown only while `GET /system/info` says `repositories: true`, which is `Repositories__ServiceKey` set (as `licenses` is `Licenses__Enabled`).
  - **`pi pi-code` isn't used yet** (every icon once); V0 checks PrimeIcons has it.
- **Routes:** `/admin/repositories` (the list with the storage, §5.8), `/admin/repositories/new` (§5.1), `/admin/repositories/:id/:tab(files|pages|settings|log)?`, `/admin/repositories/:id/tree/:path*`, `/admin/repositories/:id/blob/:path*`.
- **In the knowledge base:** the strip, *Edit details*, *Unlink* (§7.3, §7.4), the list's icon and filter.
- **In-app docs:** a page *Git repositories* in `DocsView`.

---

## 10. Rights

| Who | What |
|---|---|
| ***Repositories: View*** (new) | The list, the storage, the browser, files, images, *Download*, ***Fetch now***, the fetch log |
| ***Repositories: Manage*** (new) | View, plus adding, changing and removing repositories, their credentials and host keys |
| ***Knowledge base: Edit*** **and *Repositories: View*** | *Create page*, *Link to a page*, *Unlink* from the browser |
| ***Knowledge base: Edit*** | *Unlink* and *Edit details* on the page |
| ***Knowledge base: View*** | Linked pages as any page, **and their images** (§8) |

- **A new area**, `Area.Repositories`, because a repository holds far more than Markdown (scripts, configurations, inventories). Browsing it is a decision about all of it.
- **Listed only while the git service is configured** (`RightsCatalog.Visible`, as Licences). **No group holds it by default**; admins hold everything.
- ***Fetch now* is View's:** it only does early what the interval does anyway, and joins a fetch that is running.

---

## 11. Machines: AI, MCP, Cookie

- **Linked pages are pages:** `MachineAccess.Pages` lets them through unless sensitive. `kb_page` answers with a `source` (repository name, path, commit); `kb_search` finds them.
- **`kb_page_update` refuses a changed title or content** for them (§7.4); its description and `McpInstructions` say so.
- **Repositories themselves aren't open to machines** in version 1: no MCP tools, nothing for Cookie or the AI.

---

## 12. Data model

### 12.1 New tables

**`repositories`** (`[Audited]`; the public key is no secret, and no credential is in it)

| Column | Type | |
|---|---|---|
| `Id` | uuid | Also the git service's name for it |
| `Name` | varchar(80) | Unique |
| `Url` | varchar(500) | Fixed once added, shown; never a credential in it |
| `Host` | varchar(253) | From the URL, for the list and the allowlist |
| `Access` | int | `SshKey`, `HttpsPublic`, `HttpsBasic` |
| `Username` | varchar(200), null | For `HttpsBasic`, shown; the password is only in the git service |
| `SkipTlsVerify` | bool | HTTPS only, default false (§5.3); the git service holds it too and acts on its own copy |
| `PublicKey`, `KeyFingerprint` | text, varchar(64), null | For `SshKey`, as the git service answered |
| `HostKeyFingerprint` | varchar(64), null | For SSH, the pinned one |
| `Branch` | varchar(255), null | Null until the first *Test* |
| `FetchMinutes` | int | One of §5.6's, default 1440 |
| `AutoFetch` | bool | Default true |
| `State` | int | `NotTested`, `Cloning`, `Ok`, `Failing` |
| `HeadCommit` | varchar(64), null | SHA-1 or SHA-256 |
| `SizeBytes` | bigint, null | After each fetch |
| `LastFetchAt`, `LastSuccessAt` | timestamptz, null | |
| `Failures` | int | In a row |
| `LastError` | varchar(1000), null | Shortened, without credentials |
| `CreatedAt`, `CreatedBy`, `CreatedByName` | | |

**`repository_fetches`** (`[NotAudited]`, a log of its own, `FetchLogDays` 30): `Id`, `RepositoryId` (cascade), `StartedAt`, `FinishedAt`, `Trigger` (`interval`, `manual`, `changed`), `FromCommit`, `ToCommit`, `PagesChanged`, `PagesMissing`, `Error`.

### 12.2 Changed tables

**`kb_pages`**, all null for ordinary pages:

| Column | Type | |
|---|---|---|
| `SourceRepositoryId` | uuid, null | FK `repositories`, **restrict**: removing a repository unlinks first (§5.10) |
| `SourcePath` | varchar(1024), null | `UNIQUE (SourceRepositoryId, SourcePath)` |
| `SourceCommit`, `SourceBlob` | varchar(64), null | Of the current content |
| `SourceState` | int, null | `Ok`, `Missing`, `Refused` |
| `SourceMessage` | varchar(300), null | Why it is *Missing* or *Refused* |
| `SourceLinkedAt`, `SourceLinkedBy`, `SourceLinkedByName` | | |

**`kb_revisions`:** `SourceCommit` varchar(64), null (§8). `Via` gains `repository`. **`KbChangeKinds`** gains `source` (*Linked to …*, *Unlinked*, *Missing*, *Refused*), and **`KbSnapshot`** the source's repository and path, so linking and unlinking are changes of their own.

**One migration**, `GitRepositories`: two tables, the columns, the unique index. No data changes.

### 12.3 Code

```
PNMTD/Repositories/                 the app's side
  RepositoryOptions.cs              Repositories__* (§14.1), RepositorySetup.Configured
  RepositorySetup.cs                services, the task, the health check, the sensor, the 404 switch
  GitServiceClient.cs               §4.4's API, a named HttpClient with the key
  RepositoryService.cs              add, test, change, credentials, host key, remove
  RepositoryUrls.cs                 parsing and checking the three URL forms
  RepositoryFetch.cs                one fetch (§5.7) and the pages it updates (§7.5)
  RepositoryFetchTask.cs            BackgroundService: due repositories, Fetch now, the parallel limit
  RepositoryBrowser.cs              tree, file, raw
PNMTD/Repositories/Service/         pnmtd-git's side, registered only by `pnmtd repositories service`
  GitService.cs                     Kestrel on 8081, the key, §4.4's calls
  GitRunner.cs                      processes: ArgumentList, environment, timeouts, the process limit (§15.3)
  GitCopies.cs                      clone, fetch, the size watch, tree, stat, blob, log, storage
  GitSecrets.cs                     remote, ssh-keygen, basic, known_hosts, replace, delete
  ServiceInput.cs                   ids, commits, paths and URLs from requests, checked
  known_hosts                       GitHub's, GitLab.com's and Bitbucket's host keys, embedded
PNMTD/Knowledge/KbSources.cs        link, unlink, the title and content check, the front matter's prefills
PNMTD/Cli/RepositoriesCommand.cs    `pnmtd repositories service | status`
PNMTD/Api/V1/RepositoriesController.cs, Contracts/Repositories.cs
PNMTD/Cli/FakeGitCommand.cs         `pnmtd dev fake-git`: §4.4's API over two fixture repositories, for development and e2e
```

**A test asserts the app's service collection has no `GitRunner`:** the app never starts git.

---

## 13. The app's API

| Method and path | Right | |
|---|---|---|
| `GET /api/v1/repositories` | Repositories: View | The list, states, sizes, and `storage` (§5.8) |
| `POST /api/v1/repositories` | Manage | URL, name, access, user name and password. Stores it, sets up the git service. Audited |
| `POST /api/v1/repositories/{id}/test` | Manage | `check`. On success the branches, and the first fetch once added |
| `POST /api/v1/repositories/{id}/host-key` | Manage | Trusts the offered key. Audited |
| `GET /api/v1/repositories/{id}` | View | Settings, state, the public key |
| `PUT /api/v1/repositories/{id}` | Manage | Name, branch, interval, *Fetch automatically*, *Skip certificate verification*. Audited |
| `PUT /api/v1/repositories/{id}/credentials` | Manage | A new key, or a new user name and password. Audited |
| `DELETE /api/v1/repositories/{id}` | Manage | Unlinks its pages, removes it. Audited |
| `POST /api/v1/repositories/{id}/fetch` | View | 202; joins a running fetch. `[NotAudited]`: in the fetch log |
| `GET /api/v1/repositories/{id}/fetches` | View | The fetch log |
| `GET /api/v1/repositories/{id}/tree?path=` | View | Entries with their linked pages |
| `GET /api/v1/repositories/{id}/file?path=` | View | Kind, size, text when small enough, linked page, last commit, the file's title, the front matter's summary and tags |
| `GET /api/v1/repositories/{id}/raw/{commit}/{*path}` | View | Bytes (§15.5) |
| `POST /api/v1/kb/pages/from-repository` | KB: Edit + Repositories: View | A file → a page, with summary, tags, status (the title is the file's). Audited |
| `PUT /api/v1/kb/pages/{id}/source` | KB: Edit + Repositories: View | Links an existing page, with the revision it was read at; its title and content become the file's. Audited |
| `DELETE /api/v1/kb/pages/{id}/source` | KB: Edit | Unlinks. Audited |
| `GET /api/v1/kb/pages/{id}/source/{commit}/{*path}` | KB: View | A linked page's images (§8) |

- **`KbPageDetail` gains `source`** (null for ordinary pages): repository id and name, path, branch, commit, state, message, fetched at, the file's last commit, `pages` (§8). **`KbPageListItem`** gains `sourceRepository`, **`KbPageQuery`** `source=repository|own`.
- **New problem codes:** `from_repository` (409, with `field`: `title` or `content`), `repositories_disabled` (404), `git_service_unavailable` (503), `repository_unreadable` (409, with §4.4's failure), `repository_too_large` (422), `host_not_allowed` (422), `already_linked` (409).
- **The endpoint audit test** covers them: each `[Audit]` or `[NotAudited]`.

---

## 14. Settings, image, deploy, backups

### 14.1 Settings

**In `.env`, one name each.** The app reads all of `.env`; compose hands the git service only its own, by name.

| Setting | Default | App | Service | |
|---|---|---|---|---|
| `PNMTD_GIT_KEY` | (from `./init.sh --repositories`) | ✓ | ✓ | 64 hex digits. **Unset: the feature is off** |
| `Repositories__ServiceUrl` | `http://pnmtd-git:8081` | ✓ | | Set by compose |
| `Repositories__AllowedHosts` | (empty: any) | ✓ | ✓ | Hosts separated by spaces. **The git service enforces it** |
| `Repositories__MaxRepositoryMb` | `1024` | | ✓ | Stopped above (§5.8) |
| `Repositories__MinFreeMb` | `2048` | ✓ | | 432 below (§5.9) |
| `Repositories__MaxRepositories` | `50` | ✓ | | |
| `Repositories__CloneTimeoutSeconds` / `FetchTimeoutSeconds` / `ReadTimeoutSeconds` | `900` / `300` / `30` | | ✓ | git is killed after them |
| `Repositories__MaxGitProcesses` | `8` | | ✓ | More wait, then 503 |
| `Repositories__MaxParallelFetches` | `2` | ✓ | | |
| `Repositories__MaxBrowseFileBytes` | `5242880` | ✓ | | Text shown up to this |
| `Repositories__FailuresBeforeAlarm` | `3` | ✓ | | 431 |
| `Repositories__FetchLogDays` | `30` | ✓ | | |

### 14.2 The image

- **`git` and `openssh-client` join the runtime's `apt-get install` line** (`openssh-client` brings `ssh-keygen` and `ssh-keyscan`), with the comment *the git service pnmtd-git (docs/git-repositories-plan.md §4); the app itself never uses them*, as wireguard-tools has.
- **`/var/lib/pnmtd/git`** joins the `mkdir`, owned by `app`, 0700. Docker and Podman give an empty named volume the mount point's owner.
- **V0 measures the image's growth** (git brings perl and libcurl).

### 14.3 Compose

```yaml
  pnmtd:
    # … as today, plus:
    networks: [default, git]
    environment:
      # …
      Repositories__ServiceKey: ${PNMTD_GIT_KEY:-}

  # The git service (docs/git-repositories-plan.md §4), only with COMPOSE_PROFILES=repositories in .env
  # (./init.sh --repositories). The app's image, running git and ssh for it. Its volume holds the copies and the
  # repositories' credentials; it reaches neither the database nor the key ring, and gets no .env, only what is
  # listed here. The app's user, read-only, no capability; its port is on the git network only, never published.
  pnmtd-git:
    image: ${PNMTD_IMAGE:-uisach/pnmtd}:${PNMTD_IMAGE_TAG:-v1.34.0}
    profiles: [repositories]
    command: ["repositories", "service"]
    restart: unless-stopped
    networks: [git]
    environment:
      Repositories__ServiceKey: "${PNMTD_GIT_KEY:?PNMTD_GIT_KEY is not set in .env - run ./init.sh --repositories}"
      Repositories__AllowedHosts: ${Repositories__AllowedHosts:-}
      Repositories__MaxRepositoryMb: ${Repositories__MaxRepositoryMb:-1024}
    read_only: true
    tmpfs:
      - /tmp
    cap_drop: [ALL]
    security_opt:
      - no-new-privileges:true
    pids_limit: 256                                # git and ssh, a few at a time
    mem_limit: 1g                                  # a large fetch, not the host
    volumes:
      - pnmtd-git:/var/lib/pnmtd/git               # repos/: a cache; secrets/: backed up by ./backup.sh
    healthcheck:
      test: ["CMD-SHELL", "wget -q -O /dev/null http://127.0.0.1:8081/healthz || exit 1"]
      interval: 30s
      timeout: 5s
      start_period: 20s
      retries: 3
    logging:
      driver: json-file
      options: { max-size: "10m", max-file: "3" }

networks:
  git: {}                                          # the app and pnmtd-git; the database isn't on it

volumes:
  # … as today, plus:
  pnmtd-git:
```

- **The `git` network isn't `internal`:** the git service must reach the hosts. It doesn't reach the database, which is on `default` only.
- **The image tag** follows the release recipe with the app's (one more line to bump).
- **V0 checks** `pids_limit`, `mem_limit` and the two networks under Docker and Podman.

### 14.4 `init.sh`, `update.sh`, `start.sh`

- **`./init.sh --repositories`** adds `repositories` to `COMPOSE_PROFILES` (beside `wireguard` if set) and writes `PNMTD_GIT_KEY` (`random_hex 32`). **On an existing `.env` it does only that**, without `--force`, and ends with *Now: docker compose up -d*.
- **`update.sh`:** nothing new.
- **`REPOS=1 ./start.sh`** starts `${NAME}-git` on a Podman network of its own with the app, a volume `${NAME}-git` and a fixed development key, as `WIREGUARD=1` starts the gateway. **Without it**, `pnmtd dev fake-git` can stand in, as `dev fake-integrations` does for Redmine and Zabbix.

### 14.5 Backups and restores

- **`./backup.sh` adds `git-secrets.tar.gz`** when the volume `pnmtd-git` exists: **`secrets/` only**, through a container of the image with the volume read-only, as `keys.tar.gz` is made. A few KB.
- **The copies aren't backed up:** the hosts hold them, and the linked pages are in `database.pgdump`. After a restore the first fetches clone them again.
- **`./restore.sh` restores `git-secrets.tar.gz`** when the backup has it (then `chown app:app`). **Without it**, each repository says *The key is gone* or *The password is gone*, and §5.2's *Replace key* or §5.3's *Replace* follows.

### 14.6 Documentation

`deploy/README.md` (a section *Git repositories*: turning it on, deploy keys, tokens, host keys, skipping certificate verification and what it risks, the allowlist, storage, backups), `deploy/.env.example` (§14.1, commented), the in-app docs, `docs/features.md`, the README's feature line, the release notes of 1.34.

---

## 15. Security

### 15.1 Who gets what

| An attacker who … | gets |
|---|---|
| **controls a git host, or the network to it** | At most **`pnmtd-git`**: the copies and the repositories' credentials (read-only keys and tokens, if they were made so), the allowed hosts, the app's port as any client sees it. **Not the database, the key ring, `.env`, sessions or users** |
| **has taken over the app** | Everything the app has today, **plus the repositories' contents through the git service. Not their credentials:** no call returns them, and the URL they go to is fixed in the git service (§4.4) |
| **writes into a linked repository** | Markdown through the sanitiser, images by their bytes (§15.5). Credentials in linked files make the page sensitive (§7.7) |
| **sits between PNMT and a server whose certificate isn't verified** (§5.3) | **What that repository fetches**, which they can read and change, **and its password** if it has one. Nothing of other repositories, which still verify. So the switch is per repository, warned about, audited and marked |
| **holds Repositories: Manage** | Can make the git service connect to any host the allowlist lets through, over SSH or HTTPS, and read what answers as git. **`Repositories__AllowedHosts`** narrows it for installations that want that |

### 15.2 What git may do

- **SSH and HTTPS only:** `protocol.allow=never`, `protocol.ssh.allow=always`, `protocol.https.allow=always`. No `file`, `ext` (which would run commands) or `git`.
- **The URL is checked in the git service**, whatever the app sends: the three forms, no host starting with `-`, the allowlist.
- **No redirects** (§5.3). **Strict host keys** (§5.4). **Certificates verified**, unless a person turned it off for that one repository (§5.3).

### 15.3 Running git and ssh

- **`ProcessStartInfo.ArgumentList`, never a shell, for git.** Paths after `--`, revisions after `--end-of-options`. Revisions from requests are only 40 or 64 hex digits, or the branch the app named, checked with `git check-ref-format`.
- **Paths from requests are git paths, never file system paths:** no `..`, no NUL, no leading `/` or `-`, at most 1024 characters.
- **An environment built from nothing:** `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL=/dev/null`, `GIT_TERMINAL_PROMPT=0`, empty `GIT_ASKPASS` and `SSH_ASKPASS`, `HOME` under `/tmp`, and for basic auth §5.3's three variables.
- **`GIT_SSH_COMMAND`** (which git runs through `sh`) holds only PNMT's own values, the GUID paths:

  ```
  ssh -F /dev/null -i /var/lib/pnmtd/git/secrets/<id>/id_ed25519 -o IdentitiesOnly=yes -o IdentityAgent=none
      -o BatchMode=yes -o StrictHostKeyChecking=yes -o UserKnownHostsFile=/var/lib/pnmtd/git/secrets/<id>/known_hosts
      -o GlobalKnownHostsFile=/dev/null -o UpdateHostKeys=no -o PasswordAuthentication=no
      -o KbdInteractiveAuthentication=no -o ForwardAgent=no -o ForwardX11=no -o ClearAllForwardings=yes
      -o PermitLocalCommand=no -o ProxyCommand=none -o ConnectTimeout=15 -o ServerAliveInterval=15 -o ServerAliveCountMax=4
  ```
- **No hooks, no checkout:** `--template=` an empty folder, `core.hooksPath=/dev/null`, bare copies, so symlinks, `.gitattributes` filters and submodules never act. `git-lfs` isn't installed.
- **Limits:** a timeout per call that kills the process group, `http.lowSpeedLimit`/`lowSpeedTime`, `ServerAlive*`, the size watch, `MaxGitProcesses`, output read up to a limit, `pids_limit` and `mem_limit`.

### 15.4 Credentials

- **Made or written in the git service, kept in its volume (0600 in 0700 folders), never answered, logged or stored in the database.**
- **Bound to their URL:** `secrets/{id}/remote` is written once, and no call takes a URL afterwards.
- **In backups** as `git-secrets.tar.gz`, beside the key ring, which is more sensitive.
- **The UI asks for read-only** deploy keys and tokens, and reminds people to remove them on the host when a repository goes.

### 15.5 Serving files to browsers

- **Inline only what the bytes say is an image** (`ImageCheck`'s signatures, and SVG). **Everything else** `application/octet-stream` with `Content-Disposition: attachment`. Always `X-Content-Type-Options: nosniff`.
- **SVG** gets `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; sandbox`.
- **Text and Markdown go to the client as JSON**, through the same sanitiser as pages.

### 15.6 Audit

`RepositoryAdded`, `RepositoryChanged`, `RepositoryCredentialsReplaced`, `RepositoryHostKeyTrusted`, `RepositoryRemoved`, `KbPageSourceLinked`, `KbPageSourceUnlinked`: fingerprints and user names, never keys or passwords. Fetches are in `repository_fetches`, their revisions in the pages' history.

---

## 16. Compatibility: what must not break

| What | Why it holds |
|---|---|
| Installations that don't turn it on | Nothing new runs: the git service is behind its profile, the menu entry and area behind `PNMTD_GIT_KEY`. The image is larger |
| The app's container | The same hardening, **one more network**. It never runs git |
| Existing pages, saves, history, AI tags, MCP | The source columns are null; every new check asks `SourceRepositoryId != null` first |
| `KbPageRequest` | Unchanged: a linked page's save sends its title and content as read |
| MCP clients | `kb_page_update` has a new error code, for linked pages only. No new tool |
| The renderer | Without a repository context nothing changes |
| Backups | One optional file more; older backups restore as before |
| `pnmtd-wg` | Unchanged, on `default` |

---

## 17. Tests

- **Fixture repositories** made per test class with `git init --bare` and commits in a temp folder (the SDK image and GitHub's runner have git). **The tests' own `GitRunner` options allow `file://`; no setting does.**
- **The git service** (in-process):
  - a missing or wrong key is refused, `/healthz` needs none;
  - ids that aren't GUIDs, paths with `..` or a leading `-`, revisions like `HEAD~1`, hosts outside the allowlist, and `http://`, `git://`, `file://`, `ext::` URLs are refused;
  - **no answer ever contains `PRIVATE KEY` or a password**; keys are 0600 and their fingerprints match `ssh-keygen -lf`;
  - the basic auth header reaches git through the environment only (a fixture HTTP server sees it; the copy's config doesn't hold it), and a redirect fails with `redirected`;
  - a self-signed fixture HTTPS server fails with `certificate_invalid`; with *Skip certificate verification* the same repository fetches, **and another repository on the same server still fails**; the switch is the git service's (`settings`), not a field of the fetch call;
  - the built-in host keys' fingerprints equal the hosts' documentation; an unknown and a changed key fail; *Trust* pins;
  - the size watch stops a fetch and leaves the copy as it was; timeouts kill the process group;
  - system and global git config are ignored;
  - `GIT_SSH_COMMAND` has every option of §15.3.
- **The app never starts git** (no `GitRunner` in its services).
- **Fetches:** unchanged → nothing; a changed file → one revision with the commit's subject; an unchanged file in a new commit → none; a deleted file → *Needs review* and *Missing*, back → *Ok*; too large or not UTF-8 → *Refused*; a force push; a credential → sensitive, lines named, no text; archived pages untouched and caught up when restored; a fetch failed halfway caught up by the next; two at once → one; a person's save during a fetch → `edit_conflict`; *Fetch automatically* off → only *Fetch now*; the interval and the retry after a failure (fake clock on whole seconds).
- **Read-only:** the UI's save with another content or title, `kb_page_update` with either, and restore → `from_repository` naming the field; summary, tags, status, links, sensitive and *Written with AI* still save; redact works.
- **The title** (`MarkdownText.Title`): `#` and underlined headings of any level; the first one, not the biggest; inline formatting and link texts as a reader sees them; headings in code blocks and front matter ignored; cut at a word to 160; none or too short → the file's name. **A fetch with a changed heading** changes the title in the same revision; **a changed heading alone** is a revision too.
- **Linking:** summary and tags from the front matter; linking an existing page (title and text replaced in one revision, the old ones in the history); `already_linked`; unlink keeps the title, editable again; removing a repository unlinks.
- **Storage:** sizes after a fetch, the volume's free space, 432 below `MinFreeMb`.
- **The sensor:** 431 after 3 failures of a repository that fetched before, not before its first success; 432 after 3 minutes without `/healthz`.
- **Rights and the switch:** View and Manage; linking only with both rights; a linked page's images with KB: View only, only images, only its repository; everything 404 `repositories_disabled` while off; the area and the menu entry hidden while off.
- **The renderer** (`renderMarkdown.test.ts`): relative links to pages, the browser, or text above the root; images at the right commit; nothing changes without a context; front matter.
- **Deploy:** `init.sh --repositories` on a new and an existing `.env`; `backup.sh`/`restore.sh` with and without the volume; `docker compose config` with and without the profile.
- **The endpoint audit test, the rights catalogue test, `navigation.test.ts`, the dev seed** (two repositories on `dev fake-git`).
- **e2e** (`e2e/repositories.spec.ts`, against `dev fake-git`): add an SSH repository and see its key, Test, trust a host key, browse, create a page and see its title from the heading, see title and content read-only and the tags editable, unlink.
- **A lab check, not in CI:** a real repository on GitHub with a deploy key (port 22), one on GitLab over HTTPS with a token, and a public one.

---

## 18. Phases

| Phase | What | Done when |
|---|---|---|
| **V0** | **Checks before building:** the image's growth; the git service under `read_only`, uid 1654, `HOME` on tmpfs, `pids_limit`, `mem_limit`; the two networks under Docker and Podman; `ssh-keygen` and `ssh-keyscan`; a bare clone and fetch with a deploy key, with a token over HTTPS, and public; `http.extraHeader` through `GIT_CONFIG_COUNT` with Ubuntu's git; the speed of `ls-tree` and `cat-file` per call; 431, 432 and `pi pi-code` still free | A note in §20 |
| **P1** | **The git service:** `pnmtd repositories service`, §4.4's API, `GitRunner`, copies, the size watch, secrets, host keys, the allowlist, `status`. Dockerfile, compose, `init.sh --repositories`, `start.sh REPOS=1`, `backup.sh`, `restore.sh`, `dev fake-git` | It clones a fixture and a real repository, and its tests pass |
| **P2** | **Repositories in the app:** the table, the client, *Add* with the key, *Test* and *Trust*, change, credentials, remove, the task, *Fetch now*, the fetch log, storage, the sensor, the area, audit, the switch, **the admin menu entry and list page** | A repository is added over SSH and over HTTPS and fetches by itself |
| **P3** | **The browser:** tree, file, raw, README, *Download* | Files can be read in PNMT |
| **P4** | **Linked pages:** the columns, the file's title, *Create page* with the front matter's prefills, *Link to a page*, unlink, the pages' update after a fetch, read-only in the UI, MCP and restore, *Edit details*, the strip, the list's icon and filter, relative links and images, missing and refused, credentials → sensitive | R9 holds |
| **P5** | **Release:** e2e, in-app docs, deploy docs, release notes, the lab check | 1.34.0 |
| **Later**, each on its own | Following renames (`diff -M`); commits and diffs in the browser; search in a repository's files; a push webhook (`POST …/webhook`, signed per repository); per-file *Open on the host* links; private CAs from *Admin → Certificates*, so self-hosted HTTPS can be verified instead of skipped; *Create pages for the Markdown files here* on a folder; MCP tools behind a per-repository switch | — |

---

## 19. Decisions

### 19.1 Made without asking (say if not)

| What | Decision | Why |
|---|---|---|
| **What `pnmtd-git` may reach** | **Its volume and the hosts. No database, no key ring, no `.env`** | Otherwise a flaw in git reaches all of PNMT, and a container of its own protects nothing (§4.1) |
| **Where credentials live** | **Only in the git service's volume**, passwords included | One place for every secret of the feature, one backup file, and a taken-over app can't read them (§15.1) |
| **One volume or two** | **One, `pnmtd-git`**, with `repos/` and `secrets/`; the backup takes `secrets/` only | As asked, "its own volume"; still only the small part is backed up |
| **The URL** | **Fixed once added** | It binds the credentials and the host key (§4.4, §15.4). Another URL is another repository |
| **Hosts** | **Any, unless `Repositories__AllowedHosts` says otherwise** | Self-hosted Gitea or GitLab is the common case besides GitHub |
| **Unknown host keys** | **Shown with their fingerprint and trusted by a person**, never by themselves | Any host means no list can be built in; a person's confirmation is audited (§5.4) |
| **The text of a linked page** | **In the database, a revision per change** | Every page feature keeps working, and pages survive the git service (§7.1) |
| **Archived linked pages** | **Not updated while archived**, caught up when restored | Archived pages are read-only today |
| **Renames** | **Not followed in version 1** | Simpler; the page says what happened and relinking is two clicks (§7.6) |
| **Fetch now** | **For Repositories: View** | It only does early what the interval does (§10) |
| **The copies in backups** | **No** | The hosts hold them, the pages are in the database dump |

### 19.2 Answered (revision 2)

| # | Question | Answer |
|---|---|---|
| 1 | "Configure which repository to pull" | **Per repository a switch *Fetch automatically*, and one branch** (§5.5, §5.6) |
| 2 | What stays editable on a linked page | **The title is extracted from the file's first heading** and follows it, like the content; **the rest can be edited** (§7.2, §7.4) |
| 3 | Rights | **A new area *Repositories*** (§10) |
| 4 | Self-hosted HTTPS servers | **An option to skip certificate verification**, per repository (§5.3). Private CAs stay later work |
| 5 | The old plan | **Removed** with this revision |

### 19.3 Decided with the answers, without a question (say if not)

| What | Decision | Why |
|---|---|---|
| **Which heading** | **The first one, of any level**; none, or under 3 characters, gives the file's name. The front matter's `title` isn't used | "The first title of the Markdown"; a file without a heading still needs a title (§7.2) |
| **The title on every fetch** | **Follows the heading**, in the same revision as the content | Otherwise a renamed document keeps an old title in PNMT, with nobody able to fix it |
| **Summary and tags** | **Prefilled once from the front matter**, then PNMT's | "The rest can be edited" (§7.2) |
| **One problem code** | **`from_repository`**, naming `title` or `content` | One check, one code, instead of revision 1's `content_from_repository` (§7.4) |
| **Where *Skip certificate verification* lives** | **In the git service, beside the URL**, set by its own call | Like the URL, it decides where a password may go; it isn't a field of the fetch (§5.3) |
| **Who may skip it** | **Repositories: Manage, per repository**, with a confirmed warning, audited, marked on the list | Off for one repository changes nothing for the others (§15.1) |

---

## 20. As built

**Built on 2026-11-29, released in 1.34.0,** as planned, with these facts and differences.

### 20.1 V0

- **The image grows by 78 MB** (git brings perl and libcurl): its apt layer from 11.6 to 89.6 MB, the image from 391 to 469 MB.
- **The hardened git service works** (read-only, no capability, uid 1654, `HOME` on tmpfs):
  - SSH to github.com passes the built-in host key and answers `auth_refused` for a key added nowhere, as it should; the same on
    `ssh.github.com:443`;
  - an HTTPS clone from GitHub works;
  - codeberg.org answers `host_key_unknown` with its key, and after *Trust* goes on strictly to `auth_refused`.
- **`tools/deploy-test.sh` with the profile on:** init, `pnmtd-git` healthy, `repositories status`, a key in `git-secrets.tar.gz` with the
  same fingerprint after a restore, and `pnmtd-git` can neither resolve `db` nor see the database password.
- **431 and 432 were still free**, and so was `pi pi-code`.

### 20.2 Differences from the plan

| What | As built |
|---|---|
| **States** | `NotTested`, `Ready` (a test passed, never fetched), `Ok`, `Failing`. *Cloning…* is the UI's word for the first fetch while it runs, not a state |
| **Why a fetch ran** | `Interval`, `Manual` (*Fetch now*, with who), `Changed`: a new branch, the first fetch after *Add*, and restoring an archived linked page, which fetches at once |
| **Copies** | The first clone goes to a temp folder that becomes the copy only when complete. Later fetches land in `refs/pnmt/incoming`, and the branch moves only after the size check; a refused fetch is rolled back. `ls-remote` gives up after 60 seconds, inside the app's 90 |
| **Read-only's code** | One code, `from_repository`, with `field` (`title` or `content`) and `path` |
| **SVG's policy** | The API's own `Content-Security-Policy: default-src 'none'` applies to every raw file, SVG included: stricter than §15.5's, so it stays |
| **System health** | Lists the fetch task, *Git repositories*, every minute, `off` without the git service |
| **Development** | `REPOS=1 ./start.sh` runs the git service, `REPOS=fake ./start.sh` runs `pnmtd dev fake-git` with fixture repositories on `fixtures.test`. `tools/e2e.sh` runs the fake by default (`E2E_REPOS=0` leaves it out) |
| **The tests' git service** | `PNMTD.Tests/Repositories/GitServiceFixture.cs`: the real git service in the test process, its remotes behind the same `fixtures.test` URLs as the fake |

### 20.3 Left for later

- **Private CAs** from *Admin → Certificates*, following renames, commits and search in the browser, webhooks (§18's *Later*).
- **Found on the way, not fixed** (older than this feature): `network` is missing from `CommandLine.Commands`, so `pnmtd network …` starts the
  server instead of the command.

### 20.4 Tests

- **.NET:** 149 of `PNMTD.Tests/Repositories` (the git service's 121 with the fixture, the rules without a git service, and 11 flows of the
  app against the real git service), the endpoint matrix, MCP's linked pages, System health's task count; the whole suite on the merged
  tree.
- **Web:** typecheck, lint, format, `check:api` and vitest (145 files, 1,159 tests); `e2e/repositories.spec.ts` against `dev fake-git`.

---

## Appendix: files

| New | Changed |
|---|---|
| `PNMTD/Repositories/*`, `PNMTD/Repositories/Service/*` (§12.3) | `Dockerfile` (git, openssh-client, the folder) |
| `PNMTD/Cli/RepositoriesCommand.cs`, `PNMTD/Cli/FakeGitCommand.cs` | `deploy/docker-compose.yml` (the git service, the network, the volume, the app's key) |
| `PNMTD/Knowledge/KbSources.cs` | `deploy/init.sh` (`--repositories`), `deploy/backup.sh`, `deploy/restore.sh`, `start.sh` (`REPOS=1`) |
| `PNMTD/Api/V1/RepositoriesController.cs`, `Contracts/Repositories.cs` | `deploy/README.md`, `deploy/.env.example`, `README.md`, `docs/features.md` |
| `PNMTD/Models/Db/RepositoryEntities.cs` | `PNMTD/Models/Db/KnowledgeBaseEntities.cs` (the source, `SourceCommit`) |
| `PNMTD/Data/Migrations/…_GitRepositories.cs` | `PNMTD/Knowledge/KbPageService.cs`, `KbRevisions.cs`, `KbPageList.cs`, `MachineAccess.cs` |
| `PNMTD.Tests/Repositories/*` | `PNMTD/Tools/Write/KnowledgeWriteTools.cs`, `PNMTD/Tools/Read/KnowledgeReadTools.cs`, `PNMTD/Mcp/McpInstructions.cs` |
| `PNMTD.WebUI/src/views/admin/repositories/*` (list with storage, *Add*, repository with tabs, tree, file) | `PNMTD/Auth/Rights/Rights.cs`, `PNMTD/Audit/AuditEvents.cs`, `PNMTD/Services/Events/SystemSensors.cs`, `PNMTD.Lib/Models/PNMTStatusCodes.cs` (431, 432) |
| `PNMTD.WebUI/src/api/repositories.ts` | `PNMTD/Api/V1/Contracts/System.cs` (`Repositories`), `PNMTD/Program.cs`, `PNMTD/Cli/` (usage) |
| `PNMTD.WebUI/e2e/repositories.spec.ts` | `PNMTD.WebUI/src/layouts/navigation.ts` (the entry, `Feature`), `router/index.ts`, `api/rights.ts`, `api/openapi.json`, `api/schema.d.ts` |
| `PNMTD.WebUI/src/views/docs/RepositoriesDocs.vue` | `PNMTD.WebUI/src/components/markdown/renderMarkdown.ts` (the context, front matter), `views/kb/KbPageView.vue`, `KbEditView.vue`, `KbHistoryView.vue`, `KbListView.vue` |
