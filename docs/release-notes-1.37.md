# PNMT 1.37: designs

## What's new

### Choose how PNMT looks

- **_Design_ in the user menu** (top right) shows a tile for each of 21 designs. A click shows the design on the whole page at
  once, with the page you're on kept as it was. **Save design** keeps it on your account, so it follows you to every browser.
  **Cancel**, Esc or closing the window shows your saved design again.
- **Default is PNMT as it always was.** Its light, dark or system mode still belongs to the browser, and anyone who never opens
  the picker sees no change.
- **The designs:**
  - PANAG's fifteen, as the wall boards have them (Dark mode, High contrast, High contrast dark, Slay, Switzerland, Terminal,
    Brasil, Atomic age, WTF, SUSE Linux, Windows 95, Windows XP, Ubuntu, Amiga), plus **PANAG Classic** in PANAG red;
  - five new ones: **Aqua**, **Solaris CDE**, **Blueprint**, **Game Boy Pocket** and **Peach Melba**.
- **A design changes colours, corners, fonts, the app bar and the look of every control,** including bevels, gloss and stripes. It
  never changes what a colour means: OK, warning and failure look the same in every design. The two high-contrast designs are
  checked for 7:1 text contrast, and every other design for 4.5:1.
- **The sun/moon button works under every design.** Each design is light or dark and has a partner of the other kind, so SUSE Linux
  goes to Terminal, Windows 95 to Amiga and Ubuntu to Solaris CDE. The switch applies in this browser only: the saved design
  stays as it is, and a second click brings it back.
- **The sign-in page always shows Default.** Boards keep their own theme whatever the person editing them has chosen.
- **The documentation** has a *Designs* section.

## Updating from 1.36

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.37.0`. It takes a backup first.

- **One migration:** a nullable column for the design on each user. Every existing user has Default, and nothing is backfilled.
- **The agents are unchanged.**
- **A new endpoint and audit event:** `PUT /api/v1/account/design` (one's own design; `default` for Default) and
  `DesignChanged`. `/auth/me` and the sign-in return the user's `designId`.

## Good to know

- **Saving a design is the only write.** Previews, Cancel and the sun/moon button send nothing to the server.
- **A design that a later version removes** shows as Default and stays stored until the person chooses another.
- **Rolling back to 1.36** is safe: the older version ignores the new column.
