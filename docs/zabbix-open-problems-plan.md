# Plan: Boards: *Open Zabbix problems*, a new element: only the open problems, worst first, with Disaster blinking

| | |
|---|---|
| Status | **Built** (2026-12-04, §12 *As built*). **Released in 1.38.0.** Revision 2 applied **the review's answers** (§11). Revision 1 was the first plan |
| Date | 2026-12-04 |
| Scope | **A new board element, *Open Zabbix problems*** (`ZabbixOpen`):<ol><li>**Only the open problems,** read from Zabbix's snapshot as it stands now. It shows no resolved problems and no history (§4.1).</li><li>**Ordered by severity,** worst first, then newest first within a severity (§4.2).</li><li>**Disaster problems blink** (§5).</li><li>**The severities to show are chosen per element,** as any set of the six, not as *from a severity* (§4.3).</li><li>The existing Zabbix filters apply as well: host groups and suppressed problems. Two small additions: acknowledged problems are marked and can be hidden, and the blinking can be switched off (§4.3).</li></ol> |
| Not in scope | <ul><li>**Changing *Zabbix problems* (`ZabbixCount`) or *Latest Zabbix problems* (`ZabbixHistory`).** Both keep *from the severity* (§9).</li><li>**A severity set for the status bar's *Zabbix problems* rule.** It keeps its minimum (§9).</li><li>**Sounds,** and anything a board changes, such as acknowledging. Boards only read (docs/boards-plan.md, *Not in scope*).</li><li>**Problems Zabbix hides** (disabled trigger, host or item, or a dependency). The snapshot already leaves them out (`Zabbix/ZabbixSnapshot.cs:21-25`).</li></ul> |
| References | <ul><li>**docs/boards-plan.md:** §6.3 (fit to window, *+ n more*), §7.5 (the Zabbix elements), §9 (themes, AA contrast), §13 (rights).</li><li>**docs/board-messages-plan.md §9:** how element types were added after 1.23 (appended to the enum, settings on the shared record).</li><li>**docs/zabbix-hidden-problems-plan.md:** what the snapshot leaves out.</li></ul> |
| Target | The next minor release (1.38.0, unless another plan takes it first) |

**Words.**

- ***An open problem*** is one in Zabbix's snapshot (`ZabbixSnapshot.Current.Problems`): a problem Zabbix reports as not resolved at the last poll. Acknowledged and suppressed problems are still open.
- ***The chosen severities*** are the element's set, between one and all six of Disaster, High, Average, Warning, Information and Not classified.
- ***Blinking*** means the row's background switches on and off at a slow, fixed rate (§5.1). It is not a fade and not a flash of the whole element.

---

## 1. Summary

| Topic | Decision |
|---|---|
| **What** | **A new element type, `ZabbixOpen`,** titled *Open Zabbix problems* and listed in the catalog's *Zabbix* group. It needs *Zabbix: View* to add, and Zabbix to be configured, as the other two Zabbix elements do (§3) |
| **The data** | **The live snapshot,** not `zabbix_problem_history`. It goes stale and greys out exactly as *Zabbix problems* does (§4.1) |
| **The order** | **Severity, worst first. Within a severity, the newest first,** then by event id so that the order is stable. A problem that has just started appears at the top of its severity, where people look (§4.2) |
| **Which severities** | **A new setting, `Severities`:** any non-empty set of the six. **The default is Disaster, High, Average and Warning,** the same problems that *from Warning* (today's default) shows. In the editor, **six toggle chips,** one per severity, in its colour and with a check mark. The last chosen chip can't be switched off (§4.3, §6) |
| **The other settings** | **Host groups and *Count suppressed problems*,** as the other Zabbix elements have them. ***Hide acknowledged problems*** (off by default): when shown, they carry a ✓ *ack* mark. ***Blink Disaster problems*** (on by default). **Rows:** 1–50, 20 by default (§4.3) |
| **A row** | **The severity tag, the host, the problem's name, and how long it has been open** (*since 13:58 (2 h 5 min)*), as in *Latest Zabbix problems*. Fit to window shows the rows that fit and ends with *+ n more*. **What is left out is always the least severe,** because of the order (§4.4) |
| **Blinking** | **Disaster rows only:** the row's background switches between the theme's Disaster colour and the element's own background, **once every two seconds** (1 s on, 1 s off), well below WCAG's three flashes per second. **A red bar on the left and the *Disaster* tag stay put,** so the row is readable and recognisable in both phases. **Every blinking row on a board blinks in step,** including rows added later (§5) |
| **When it doesn't blink** | **When the element's switch is off, the board's *Motion* is off, or the screen asks for reduced motion:** the Disaster row then stays filled in Disaster's colour. The component reads the board's motion (Motion and reduced motion) and runs no timer then (§5.2) |
| **Nothing to show** | ***✓ No open problems***, naming the chosen severities when they aren't all six: *✓ No open Disaster or High problems* (§4.4) |
| **Changes elsewhere** | **None in behaviour.** `BoardProblem` gets an optional `Acknowledged` that *Latest Zabbix problems* leaves at false. `BoardElementSettings` gets three fields that every other type drops on save (§7) |

---

## 2. Today

### 2.1 The two Zabbix elements

| | *Zabbix problems* (`ZabbixCount`) | *Latest Zabbix problems* (`ZabbixHistory`) |
|---|---|---|
| **Shows** | The total, and a tile per severity from the minimum, worst first | Open and recently resolved problems, **newest first** |
| **Reads** | The snapshot (`BoardData.cs:462-477`) | `zabbix_problem_history`, the newest 1000 rows (`BoardData.cs:479-503`) |
| **Severity setting** | `Severity`: **from** that one up, Warning by default (`BoardLayouts.cs:317-319`) | The same, plus `WindowHours` (`BoardLayouts.cs:320-323`) |
| **Order** | Not a list | By start time, **not by severity:** a Disaster from an hour ago sits below ten Warnings from the last minutes |

**Neither answers the question *what is broken right now, and what's worst*.** The count has no rows. The history mixes resolved rows in and sorts by time. A minimum severity can't express *Disaster and High only, but not Average*, or *only Information* for a team that watches its own notices.

### 2.2 What can be reused

- **`ZabbixFor`** (`BoardData.cs:430-443`): *Zabbix isn't set up*, *hasn't been read yet*, and the poll ensured.
- **`ZabbixProblems`** (`BoardData.cs:450-460`): the snapshot filtered by severity, suppressed and host groups. It filters by a **minimum**. §7.2 turns that into a predicate.
- **`ZabbixStale`** (`BoardData.cs:445`): stale after three missed polls. The element is then `Unavailable`, and its last rows are drawn dimmed (`BoardElementView.vue`, `drawn`).
- **`ZabbixProblem`** (`Zabbix/ZabbixSnapshot.cs:12-13`) already carries `Since`, `Acknowledged`, `Suppressed` and `Hosts` (`ZxTriggerHost(Hostid, Host, Name)`, `ZabbixModels.cs:39`). **No new Zabbix API call is needed:** the token's role keeps its five methods.
- **`BoardProblem`** (`Contracts/Boards.cs:431`) and **`FitList.vue`** with its *+ n more*.
- **`.board-sev[data-sev=…]`** (`board.css:421-454`) and the theme variables `--board-sev-0` to `--board-sev-5` and `--board-sev-on`. Each theme sets its own (e.g. `themes.css:98`, `:130`).
- **Motion:** `BoardCanvas.vue:57-66` computes `motion` from the board's *Motion* and `prefers-reduced-motion` and provides it (`motionKey`). `board.css:178-191` stops every animation under `.board[data-motion='false']` and under reduced motion.
- **`severities`, `severityLabel`** (`shared/zabbix.ts`): worst first, already importable by the board app.

---

## 3. Requirements

| # | Requirement |
|---|---|
| R1 | **The element shows only open problems:** nothing resolved, no history |
| R2 | **Ordered by severity,** the worst first |
| R3 | **Disaster problems blink** |
| R4 | **The severities to show are chosen per element,** as any set of them |
| R5 | **The element follows the board's rules:** fit to window, themes, stale data greyed, *Zabbix: View* to add it, *Motion* and reduced motion respected (§5.2) |
| R6 | **Nothing existing changes behaviour:** the two Zabbix elements, the status bar's rules, saved layouts |

---

## 4. The element

### 4.1 The data: the snapshot, now

- **`BoardData.ZabbixOpen(e, read, ct)`,** dispatched from the switch at `BoardData.cs:78-79`:
  1. `ZabbixFor(e, ct)`: not configured, or not read yet, as today.
  2. The snapshot's problems, filtered by `Severities`, `Suppressed`, `HideAcknowledged` and `Groups` (§7.2).
  3. Ordered (§4.2), then the first `Rows`, with `More` counting the rest.
  4. **Stale** (`ZabbixStale`) gives `Unavailable` with the same message as *Zabbix problems*, and the rows still go out, so the board draws them dimmed.
- **Why the snapshot and not `zabbix_problem_history`:** the snapshot *is* Zabbix's open list at the last poll, read every 60 s. The history is PNMT's own record and can lag behind it, e.g. it estimates recoveries it didn't see (`ResolvedFrom`). *Open now* belongs to the snapshot.
- **The host:** the problem's hosts' visible names (`ZxTriggerHost.Name`, else `.Host`), joined with *", "*, as the history joins `HostNames`.

### 4.2 The order

```
severity descending  →  Since descending (newest first)  →  EventId descending
```

- **Worst first** is the requirement (R2). It also means that ***+ n more* only ever hides the least severe.**
- **Newest first within a severity:** a new High appears at the top of the Highs, not below twelve Highs that everyone has seen for days. The alternative, oldest first, keeps rows still as problems arrive, but puts the news at the bottom of each band, where a fitted list cuts it off. **Decision: newest first.** It can become a setting later if a room wants the other.
- **The event id** decides between problems that started in the same second, so the rows don't swap places between polls.

### 4.3 The settings

| Setting | Field | Default | Rule on save |
|---|---|---|---|
| **Severities** | `Severities` (new) | Disaster, High, Average, Warning | Unknown values dropped, duplicates removed, stored worst first. **Empty is refused:** *"At least one severity."* Missing (`null`, e.g. from an MCP call) means the default |
| **Host groups** | `Groups` (existing) | Every group PNMT reads | As the other Zabbix elements (`BoardLayouts.cs:283`) |
| **Count suppressed problems (maintenance)** | `Suppressed` (existing) | Off | – |
| **Hide acknowledged problems** | `HideAcknowledged` (new) | Off | – |
| **Blink Disaster problems** | `Blink` (new) | On | – |
| **Rows** | `Rows` (existing) | 20 | 1–50 |

- **Why a set and not *from a severity*:** the user asked for it, and it covers what a minimum can't: *Disaster and High* on one wall, *Average and Warning* on the team's own screen, *Information* alone for a notices column.
- **Why the default is the four from Warning up:** it shows the same problems as a *Zabbix problems* element at its default, so the two side by side agree.
- **`HideAcknowledged`:** an acknowledged problem is still open, so it is shown by default, but marked, because *someone is on it* is what a room wants to know. A team that only wants *what nobody has taken yet* hides them.
- **`Blink`:** some rooms can't have anything blinking (a shared office, a screen in the corner of someone's eye). Switching it off keeps the Disaster row filled in its colour (§5.2).

### 4.4 What a row shows

```
┌ Open Zabbix problems ───────────────────────────────────────────────────┐
│▌ DISASTER  core-sw-01 · Switch unreachable          since 13:58 (2 h 5 min) │ ← blinks
│▌ DISASTER  db-01 · PostgreSQL down                   since 09:12 (6 h 51 min)│ ← blinks
│  HIGH      fw-02 · CPU over 90 % for 15 min        ✓ ack  since 15:40 (23 min)│
│  HIGH      mail-01 · Queue over 500                  since 11:03 (5 h)      │
│  AVERAGE   web-03 · Certificate expires in 7 days    since Mon 08:00 (2 d)  │
│  + 4 more                                                                   │
└─────────────────────────────────────────────────────────────────────────────┘
```

- **The severity tag** (`.board-sev`, existing), **the host in bold, the name, an *ack* mark** when acknowledged, and **since when** with the duration (`time.when`, `since`, as `ZabbixHistory.vue` does).
- **Disaster rows:** the whole row in Disaster's colour (blinking, §5), with a 0.35 em bar on the left in the same colour that never blinks.
- **High rows:** a bar on the left in High's colour, without the fill. Only Disaster stands out beyond the tag, so that the blinking row is unmistakable.
- **Fit to window:** `FitList` with `:more="data.more"`, as the history does.
- **Empty:** `✓ No open problems` in `.board-good`. When the element doesn't show all six severities, it names them, worst first: *✓ No open Disaster or High problems*. A green tick under a filter must not read as *Zabbix is all clear*.
- **No title of its own:** *Open Zabbix problems* (`names.ts`).

---

## 5. Blinking

### 5.1 How

**The phase comes from the wall clock, not from a CSS animation** (changed while building, §12): a Disaster row is *on* in even seconds
and *off* in odd ones. `ZabbixOpen.vue` keeps one `off` flag, set by a timer that wakes just after each whole second, and puts it on
each Disaster row as `data-blink="on"` or `"off"`. `board.css` styles the two phases:

```css
.board-open-row[data-sev='Disaster'] {
  box-shadow: inset 0.35em 0 0 var(--board-sev-5);        /* the bar: never blinks */
  background: var(--board-sev-5);
  color: var(--board-sev-on);
}

.board-open-row[data-blink='off'] {
  background: transparent;
  color: inherit;
}
```

- **Why not a CSS animation:** an animation starts when its row appears, and starts again when `FitList`'s `v-show` shows the row again. A delay set from the clock when a row first appears drifts as soon as either happens. A phase taken from `Date.now()` can't drift: **every Disaster row on the board is in step,** across elements and after any poll, by construction.
- **The timer runs only while it is needed:** while the element shows a Disaster row, its *Blink* is on, and the board moves. Otherwise there is none, and the rows don't re-render every second.
- **The rate: one blink every two seconds** (1 s on, 1 s off), on/off and not a fade (decision 4). That is 0.5 flashes a second, far below WCAG 2.3.1's three, also for a large red area.
- **Readable in both phases:** *on* is `--board-sev-on` on `--board-sev-5`, which every theme already pairs for the severity tiles at AA contrast (docs/boards-plan.md §9), with the muted text and the *ack* mark in the row's text colour. *Off* is the element's normal text on its normal background. The bar and the *Disaster* tag keep their colour throughout, so the row never seems to vanish, and **it isn't told by colour alone:** the tag says *DISASTER*.
- **Only the row,** not the element's frame, nor the status bar. The bar has its own rules and its own flash on a change.

### 5.2 When it doesn't blink

| Case | What happens |
|---|---|
| **The element's *Blink Disaster problems* is off** | `data-blink` isn't set. The row stays filled in Disaster's colour |
| **The board's *Motion* is off** (*Look* tab), **or the screen asks for reduced motion** | The component reads `motionKey` (`inject.ts`), which `BoardCanvas.vue` computes from both. No timer, no `data-blink`: the same static fill |
| **The admin's preview** | It blinks as the board will, so the editor shows the truth. The preview honours *Motion* as the board does |

- **Not CSS's motion rules:** `board.css:178-191` stops *animations* under Motion off and reduced motion. The blink is no animation (§5.1), so the component checks motion itself.
- **The editor says so:** under *Blink Disaster problems*, a hint *"Blinks only while the board's Motion is on (Look)"* when the board's Motion is off.

---

## 6. The editor

In `views/boards/ElementSettings.vue`, beside the existing Zabbix block (`:526-562`):

- **`has('ZabbixCount', 'ZabbixHistory')` becomes three types for host groups and suppressed,** but ***From the severity* stays for the two existing types only.**
- ***Severities* for `ZabbixOpen`:** a new admin-side component, `views/boards/SeverityChips.vue`:
  - six chips in a row, **worst first**, each with the severity's tag as the Zabbix pages show it (`ZabbixSeverityTag.vue`);
  - **native checkboxes** underneath (keyboard: Tab and Space), as `ChoiceTiles.vue` uses native radios;
  - a chosen chip is outlined, its tag at full colour and with `pi-check`; an unchosen one's tag is faded, so the choice isn't told by colour alone;
  - **the last chosen chip is disabled,** with the title *"At least one severity"*, so a save never fails on it.
- ***Hide acknowledged problems*** and ***Blink Disaster problems*** as checkboxes, with the Motion hint of §5.2.
- ***Rows*:** `ZabbixOpen` joins the list at `:930-945`, with its own range 1–50.
- **The catalog** (`BoardLayouts.Types`): *Zabbix* group, *Open Zabbix problems*, *"Only the open problems, worst first; Disaster blinks"*, `pi pi-exclamation-circle`, `(Area.Zabbix, Level.View)`, `"zabbix"`. It sits after *Latest Zabbix problems*, so the editor's *Add element* lists the three Zabbix types together.

---

## 7. Changes, file by file

### 7.1 Contracts (`Api/V1/Contracts/Boards.cs`)

- **`BoardElementType`:** `ZabbixOpen` **appended at the end** (after `ChecklistsToday`). Types are stored by name, and new ones go last, as docs/board-messages-plan.md §9 did.
- **`BoardElementSettings`:** `IReadOnlyList<ZabbixSeverity>? Severities = null`, `bool HideAcknowledged = false`, `bool Blink = true`, appended at the end of the record. `Blink = true` follows `Subjects = true` and `Comments = true`: a layout saved before has no such field and gets the default.
- **`BoardProblem`:** `bool Acknowledged = false` appended. `ZabbixHistory` leaves it false, so its JSON gains a field and nothing else.
- **Regenerate `openapi.json` and `schema.d.ts`.**

### 7.2 Server

| File | Change |
|---|---|
| `Boards/BoardLayouts.cs` | **The catalog entry** (§6). **`Settings`:** a `ZabbixOpen` case: `Severities` normalised (defined, distinct, worst first; `null` → the default four; empty → `v.Check(false, $"{path}.severities", "At least one severity.")`), `Groups`, `Suppressed`, `HideAcknowledged`, `Blink`, `Rows(1, 50, 20)`. **Every other type drops the three new fields,** because each case builds its record from what it reads |
| `Boards/BoardData.cs` | **`ZabbixProblems` takes a predicate** `Func<ZabbixSeverity, bool>` instead of a minimum. `ZabbixCount` and the status bar's metric pass `s => s >= min`, so their results are unchanged. **`ZabbixOpen`** as in §4.1, ordered as in §4.2 |
| `Cli/DevSeedBoards.cs` | **The seeded Zabbix board** (`:36`) gets an *Open Zabbix problems* element with Disaster and High, so `./start.sh` shows it at once |
| Audit summary (`BoardLayouts`, §13.2 of the boards plan) | Check that a layout change names the new type by its catalog name. It reads the catalog, so it should with no change |
| `Tools/Read/BoardReadTools.cs`, `Tools/Write/BoardWriteTools.cs` | Check the tool descriptions: if they list element types or settings, add `ZabbixOpen` and `severities` |

### 7.3 The board app and the preview (`src/boards/`)

| File | Change |
|---|---|
| `elements/ZabbixOpen.vue` (new) | The list of §4.4 with `FitList`; `data-sev` on each row; `data-blink="on"`/`"off"` on Disaster rows from the wall clock's second when `Blink` and motion are on; the empty line naming the chosen severities |
| `FitList.vue` | **`rowAttrs`:** attributes for a row itself (class, `data-*`), so that a whole row can be styled. Empty by default: the other lists don't change |
| `BoardElementView.vue` | `ZabbixOpen` in `components` |
| `names.ts` | `ZabbixOpen: 'Open Zabbix problems'` |
| `layout.ts` | `blankSettings()`: `severities: null`, `hideAcknowledged: false`, `blink: true` |
| `board.css` | The row styles and the two phases of §5.1, after `.board-sev`. No theme needs a change: they all set `--board-sev-5` and `--board-sev-on` |

- **The board app's boundary holds:** the new component imports `@/shared/zabbix`, `../FitList.vue`, `../inject`, `../layout`, `../time` and `../types`, all of which are allowed by the lint rule of docs/boards-plan.md §4.3. **The bundle-size test** gains a few hundred bytes.

### 7.4 The admin UI (`src/views/boards/`)

- `ElementSettings.vue` and the new `SeverityChips.vue`, as in §6.

---

## 8. Tests

| Where | What |
|---|---|
| **`PNMTD.Tests/Boards/BoardsTests.cs`** | **Validation:** the defaults (the four severities, 20 rows, blink on, acknowledged shown); unknown values dropped, duplicates removed, stored worst first; **an empty set, or one of unknown values only, refused on `…settings.severities`**; rows 0 and 51 refused; the new fields dropped from a *Clock*; a saved layout without `blink` reads it as on. **The order** (`BoardData.OpenOrder`): worst first, newest first within a severity, then the event id as a number (`10` before `9`) |
| **`PNMTD.Tests/Boards/BoardIntegrationsTests.cs`** (against `FakeZabbix`) | Four *Open Zabbix problems* elements on the board with the other integrations. The snapshot keeps three of the fixture's problems: High 24 (acknowledged), Average 25, Warning 26 (suppressed). **Disaster and Average only:** 25. **The default four at one row:** 24, `More = 1`, the suppressed Warning not counted. **All six, suppressed shown, acknowledged hidden:** 25, 26. **High only:** 24, marked acknowledged. **The existing `ZabbixCount` and status bar assertions** pass unchanged after the predicate refactor |
| **Vitest `src/boards/elements/ZabbixOpen.test.ts`** | Rows in the server's order with host, name, *ack* and *since*. **Only Disaster rows blink, on in even seconds and off in odd ones** (fake timers). **A row that arrives later is in the same phase.** **No blink with *Blink* off or motion off,** the row still Disaster. **The empty line** with all six, two, three, and the default severities |
| **Vitest `src/views/boards/SeverityChips.test.ts`** | Six chips worst first, the chosen ones marked. Toggling keeps the model worst first. **The last chosen chip is disabled,** titled *At least one severity* |
| **e2e `boards.spec.ts`** | In the editor: add *Open Zabbix problems* to column 1, switch off *Average* and *Warning*, and see the fake Zabbix's open High in the preview, and no Average. On the seed's NOC board in every theme: its *Open Zabbix problems* row is drawn (screenshots `board-theme-*.png`) |
| **By hand, on `./start.sh` with the seed's fake Zabbix** | **The blink on a TV-sized window:** readable in both phases in Default, Dark mode, both high-contrast themes and Terminal. **Two Disaster rows blink in step,** also after a new one arrives at the next poll. **Motion off on *Look*:** the rows stop blinking and stay red |

---

## 9. Considered and left out

- **Adding a severity set to *Zabbix problems* and *Latest Zabbix problems*.** It would fit, and the `Severities` field is ready for it, but it would change two elements that work. **Later, if asked:** `ZabbixCount` would show tiles for the chosen severities only, and existing layouts would migrate *from X* to the set *X and worse*.
- **A severity set for the status bar's *Zabbix problems* rule.** Same reasoning. The bar keeps *from a severity*.
- **Grouping rows under a heading per severity** (*Disaster (2)*, *High (3)* …). It costs a row per heading on a wall where rows are scarce, and the tag already says it. *Zabbix problems* beside this element gives the counts.
- **Blinking High as well, or a choice of which severities blink.** The request is *Disaster blinks*. One blinking severity keeps it meaningful.
- **A faster blink, or blinking the whole element.** Faster is closer to WCAG's limit and tiring on a wall that is looked at all day. The whole element would also blink its non-Disaster rows.
- **A sound for a new Disaster.** Out of scope for boards (docs/boards-plan.md §18).

---

## 10. Phases

| Phase | Content | Done when |
|---|---|---|
| **P1: server** | §7.1, §7.2: the enum, the settings, the validation, `ZabbixProblems` with a predicate, `ZabbixOpen`'s data, the seed. The OpenAPI files regenerated | `BoardsTests` and `BoardIntegrationsTests` (§8) pass, the existing Zabbix board tests unchanged |
| **P2: the element** | §7.3: `ZabbixOpen.vue`, the CSS and the blink, `names.ts`, `layout.ts` | Vitest passes; the seeded board shows it on `./start.sh`; the bundle test passes |
| **P3: the editor** | §6, §7.4: `SeverityChips.vue`, `ElementSettings.vue` | Vitest and the e2e step pass |
| **P4: check and release** | The manual checks of §8; `docs/features.md` (*Boards → Elements*); the release notes; the release recipe | The full test run is green |

One release. P1 to P3 can be one commit each, on master.

---

## 11. Decisions (the review's answers, 2026-12-04)

1. **Newest first within a severity** (§4.2).
2. **The default severities as proposed:** Disaster, High, Average and Warning (§4.3).
3. **Acknowledged problems are shown by default,** marked *ack*, with *Hide acknowledged problems* to leave them out (§4.3).
4. **One blink every two seconds:** 1 s on, 1 s off (§5.1).

---

## 12. As built (2026-12-04)

- **As planned,** except for the blink: **the phase is taken from the wall clock in the component, not from a CSS animation with a
  clock-based delay** (§5.1). The delay would have drifted whenever a row re-appeared (`v-show`) and restarted its animation. As a
  consequence, *Motion* and reduced motion are checked by the component, not by `board.css`'s animation rules (§5.2).
- **`FitList` got `rowAttrs`** to style a whole row (§7.3), and **two fixes that every list on a board shares**, found by the e2e test:
  - **Rounding:** fit to window summed the rows' `offsetHeight`s, each rounded to whole pixels, against the list's height. In a scaled
    board (the editor's preview), two rows of fractional height could "need" a pixel more than a list that holds both, so the last row
    was hidden behind *+ 1 more*, and an element of its own height then shrank to the rest for good. **It now measures each row's edge
    against the list's,** off by at most one pixel whatever the number of rows, with a pixel of slack.
  - **A lost measure:** a measure asked for while one ran was dropped, so items that changed twice in quick succession could keep the
    count of the earlier ones. It now runs once more afterwards.
- **The fake Zabbix's snapshot has no Disaster** (the fixture's Disasters are hidden problems), so the order within a severity is
  tested on `BoardData.OpenOrder` directly, and the integration test checks the filters (§8).
- **MCP and the audit:** the board tools list no element types, and the audit's summary reads the catalog; neither needed a change.
- **Released in 1.38.0** with `docs/features.md` (*Boards*) and `docs/release-notes-1.38.md`.

