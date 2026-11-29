# PNMT 1.34: git repositories, fetched by a container of their own, browsed, and Markdown files as knowledge base pages

## What's new

### Git repositories

- **A new page, *Admin → Git repositories*,** there only while the git service runs (`./init.sh --repositories`, below).
- **Any git host, over SSH or HTTPS:**
  - **SSH** with a key pair per repository, made by PNMT. The page shows the public key and where GitHub, GitLab, Gitea and Bitbucket
    take it; add it as a read-only deploy key. The private key never leaves the git service;
  - **HTTPS** public, or with a user name and a password or token. The password is written once and never shown again;
  - ***Skip certificate verification*** per HTTPS repository, for a server of your own with a self-signed certificate or a private CA. It
    asks twice, is audited and marked *Certificate not verified* on the list.
- **Host keys:** GitHub's, GitLab.com's and Bitbucket's published keys are built in. Any other host's key is shown with its fingerprint
  and trusted by a person (*Trust*). A changed key fails until it is trusted again.
- ***Test*** says what is wrong in words: the key not added yet, no such repository, a redirect, an untrusted certificate. A passing test
  lists the branches, the default one picked.
- **Fetched every 24 hours** by default, every 5 minutes at the shortest, every 7 days at the longest, and ***Fetch now***. With *Fetch
  automatically* off, a repository fetches only by hand.
- **Storage:** the list shows each copy's size, their total, and the volume's free and total space. A copy over 1 GB is refused, and less
  than 2 GB free raises an alarm.
- **Browse:** folders, files, a folder's README below the listing, Markdown rendered, code highlighted, images shown, *Download*.
  Symlinks, submodules and Git LFS files are named, never followed.
- **The fetch log** keeps 30 days: when, why, who pressed *Fetch now*, from and to which commit, the pages changed, the error.
- **The system sensor *Git repositories*:** 431 when a repository that fetched before fails three fetches in a row, 432 when the git
  service doesn't answer for 3 minutes or its volume is nearly full.

### Knowledge base pages from Markdown files

- ***Create page*** on a Markdown file, or ***Link to a page*** for an existing one. One file is one page.
- **The page's title is the file's first heading,** its content the file. Both follow the file on every change, as a revision by the
  repository with the commit in its note, and can't be edited in PNMT: not on the page, not over MCP, not by restoring an old revision.
- **Everything else stays PNMT's:** summary, tags (prefilled once from the file's front matter), status, links, sensitive, *Written with
  AI*. The page's button says ***Edit details***.
- **A strip on the page** names the repository, the file, the branch and commit, and the file's newest commit. Relative links open the
  linked page or the browser, and relative images come from the repository at the page's commit, in its history too.
- **When the file goes,** the page keeps its text and is set to *Needs review*; when it comes back, it follows again. A file larger than a
  page may be, or not UTF-8, is refused and the page keeps its text.
- **Credentials in a file mark the page sensitive** (no AI, no MCP), with the lines named in its history, never the text.
- ***Unlink*** makes it an ordinary page again, with the text it had. Removing a repository unlinks its pages.
- **The list** marks linked pages and filters *From a repository / Written here*.

## Updating from 1.33

In the `deploy/` folder: `git pull`, then `./update.sh --tag v1.34.0`. It takes a backup first.

- **One migration:** the repositories and their fetch log, and the source of a linked page on the knowledge base's pages. **Nothing
  changes until the git service runs.**
- **To turn it on:** `./init.sh --repositories` (on an existing `.env` it only adds the profile `repositories` and `PNMTD_GIT_KEY`), then
  `docker compose up -d`. The new container `pnmtd-git` and its volume `pnmtd-git` come up; the app joins a new network, `git`.
- **The image is 78 MB larger** (git and openssh-client, for the git service; the app itself never runs git).
- **Backups:** `./backup.sh` adds `git-secrets.tar.gz` (the keys, passwords and host keys) when the volume exists; `./restore.sh` puts
  it back. The copies aren't backed up: the first fetches clone them again.
- **The agents are unchanged.**
- **A new rights area, *Git repositories*** (View, Manage), **granted to nobody,** and listed only while the git service runs. Admins
  have it all. Linking pages needs *Knowledge base: Edit* as well.
- **A new background task, *Git repositories*,** shows on *System health*, every minute, *off* without the git service.

## Good to know

- **The git service has no database, no key ring and no `.env`:** a flaw in git or ssh reaches the repositories and their credentials,
  nothing else of PNMT. Its port is on the `git` network only.
- **A repository's URL can't change:** it binds the key, the password and the host key. Another URL is another repository.
- **`Repositories__AllowedHosts`** narrows the hosts a repository may name; empty is any.
- **Everyone with *Git repositories: View* reads every file** of every repository, scripts and configurations included.
- **Renames aren't followed:** a renamed file leaves its page *Needs review*; link the new path, or unlink.
- **The settings** are `Repositories__*` (deploy/README.md, *Git repositories*): the limits, the timeouts, the parallel fetches, the
  log's days.
- **Development:** `REPOS=fake ./start.sh` runs `pnmtd dev fake-git` with fixture repositories on `fixtures.test`; `REPOS=1` the real
  git service.
- **The plan:** docs/git-repositories-plan.md, with, in §20 *As built*, where the build differs from it.
