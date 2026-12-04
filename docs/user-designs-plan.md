# User-selectable designs for PNMT

**Goal.** A signed-in person opens the user menu (top right), chooses **Design**, clicks a tile and sees the whole page in that
design at once. **Save design** stores the choice on their account, so it follows them to every browser. **Cancel** restores the saved
appearance. Anyone who never opens the picker sees today's PNMT, including today's light/dark/system behaviour, unchanged.

Twenty-one tiles: **Default** (today's PNMT), PANAG's fourteen other designs, **PANAG Classic** (PANAG red), and five new designs. All
ship in one release. Every named design is either light or dark and is linked to one of the opposite scheme, so the existing sun/moon
button keeps working under every design (§2.2).

**Quality bar.** Default, the main design, must stay exactly as it is today; §7.1 is the release blocker. The named designs get
minimal automated testing (§7.2–§7.4).

**Status:** Built (§2–§7). Released in 1.37.0. The few differences from the plan are noted where they are.

This document replaces the first draft (Codex). §1 says what was checked and what changed; §2–§8 are the plan; §9 holds the decisions
from the review and the questions still open.

---

## 1. Review of the first draft

Its code inventory was correct (checked against `4e20dfc`): `PnmtPreset` on Aura, `base.css`, the `pnmt.preferences` store with
`system | light | dark`, the board themes in `src/boards/themes/`, the `ToCurrentUser` projection shared by login, TOTP login and
`/auth/me`, and the router guard loading the session before the first route renders.

What was missing or wrong:

| Problem in the draft | Consequence | This plan |
| --- | --- | --- |
| "Compile tokens onto PrimeVue tokens" and "verify the cascade" are stated as goals, not as a mechanism. | The hard part was left unsolved. | §3.1: one mechanism, checked against `@primeuix/styled` 2.0.3. |
| No mention that CSS custom properties are resolved where they are **declared**. PrimeVue declares `--p-button-…: var(--p-surface-200)` on `:root`. | Re-declaring `--p-surface-*` on a subtree (e.g. a coloured header) does **not** recolour the buttons inside it. The header treatment would silently fail. | §3.1: palette overrides only on `:root`; the header gets its own small token set (§3.4). |
| `:root[data-pnmt-design=…]` has the same specificity (0,2,0) as base.css's `:root.pnmt-dark`. | A dark design's tokens would lose or win depending on stylesheet order. | Selector `html:root[data-pnmt-design='…']` (0,2,1). |
| Dark class ownership left open. | Monaco, Mermaid, highlight.js, Seraph and Lounge styles all key on `.pnmt-dark` / `isDark()`. | A dark design sets `.pnmt-dark`; a light one removes it. Every dark-specific style keeps working (§3.2). |
| Fixed-scheme designs hid the sun/moon button. | Inconsistent header; no quick light/dark under a design. | Every design has a counterpart of the other scheme; sun/moon switches to it, per browser (§2.2). |
| Lazy-loaded design CSS with missing-chunk fallback, route-reveal gating and retry. | A lot of failure handling for a few kB. | Design tokens ship in the main bundle and are injected on demand. Only the picker dialog is lazy. |
| Account-ID precondition header on the save, "re-read the profile when a response is lost", multi-tab arbitration. | None of the other own-account writes (`PUT /account/contact`, Lounge switches) do this. The cookie and XSRF token are shared between tabs, so a header from the same tab doesn't add protection. | Plain idempotent `PUT`, like contact. The last save wins. |
| Release gate: pixel comparison of the whole app against a pre-feature build, accessibility measurements per design. | No screenshot-diff tooling exists (`shot()` only writes files, one viewport). It's flaky and expensive to keep up. | Deterministic check of computed tokens and styles for Default (§7.1); minimal checks for the named designs. |

---

## 2. Decisions

### 2.1 General

1. **Default is not a design.** Default means: no attribute on `<html>`, the existing preset and base.css, and the existing per-browser
   `system | light | dark` setting. Nothing about Default moves to the server, and there is no instance-wide default design.
2. **The profile stores only the design ID.** `null` means Default. An unknown ID (a retired design, a newer server) renders as
   Default and is never overwritten by a read.
3. **Anonymous pages (sign-in, TOTP, public confirmations) always use Default** in the browser's mode.
4. **Designs style all components:** colours, surfaces, radii, fonts, borders, bevels, gloss and pressed states on buttons, inputs,
   selects, tables, tabs, dialogs, menus, toasts and panels, plus header decoration (§3.4).
5. **Designs don't change meaning.** Status (`--pnmt-ok/fail/warn/none`), chart series, note colours, Zabbix severity, packet field
   slots, stored person/type colours, SVG shapes and dash patterns stay as Default has them for the design's scheme. Only the two
   high-contrast designs may change a status colour's shade, never its hue. This keeps the monitoring meaning the same on every
   screen, and it removes a whole class of per-design checks.
6. **Root font size stays 14 px**, so density, `rem` sizes and the inline board previews keep their scale. **No transforms**
   (rotations, skews) anywhere, because they would break drag geometry on the maps and the plan grid.
7. **Boards are independent.** A board renders its own theme (`.board[data-board-theme]`) whatever the user's design. The board code
   uses neither PrimeVue nor `.panel`, so component rules can't reach it; element selectors in design CSS add `:not(.board *)`.

### 2.2 Light/dark under a design

- **Default:** the sun/moon button behaves exactly as today (`pnmt.preferences.theme`, system/light/dark, per browser).
- **Named design:** each design has a fixed scheme and a `counterpart` of the other scheme (§4). The button shows the counterpart:
  moon on a light design, sun on a dark one. Its accessible name stays "Dark theme" / "Light theme"; the tooltip adds the target
  ("Dark theme: Terminal").
- The switch is **per browser**, like Default's mode. It is stored as `pnmt.preferences.designFlip = '<saved design id>'` and applies
  only while the saved design is that ID. A different design saved on another device makes the flag inactive, and saving in the
  picker clears it. The button never writes to the server.
- Toggling again returns to the saved design, even when the link is one-way (Slay → Solaris CDE → back to Slay).
- Named designs don't follow the OS scheme (see open question 2).
- While the picker shows a preview, the flag is ignored: the page shows exactly the tile being previewed.

---

## 3. How it renders

### 3.1 The mechanism (checked against `@primeuix/styled` 2.0.3)

With `darkModeSelector: '.pnmt-dark'` and `cssLayer: false`, PrimeUIX writes every variable block in one of two forms:

- light and scheme-less tokens: `:root,:host{--p-…}` (specificity 0,1,0)
- dark tokens: `.pnmt-dark{--p-…}` (0,1,0)

This holds for primitive, semantic and **component** tokens. A component's block is injected the first time that component mounts.
Component tokens reference semantic ones, which reference primitives, all through `var()`. All of them are declared on the `<html>`
element.

So a named design writes **one rule** on the same element with higher specificity:

```css
html:root[data-pnmt-design='suse'] {            /* 0,2,1: beats :root, .pnmt-dark and base.css's :root.pnmt-dark */
  --p-primary-50: …; … --p-primary-950: …;
  --p-surface-0: …; … --p-surface-950: …;
  --p-text-color: …; --p-highlight-background: …; --p-focus-ring-color: …;
  --p-border-radius-sm: …; --p-form-field-border-radius: …; --p-overlay-modal-border-radius: …;
  --pnmt-bg: …; --pnmt-panel: …; --pnmt-border: …; --pnmt-text: …; --pnmt-muted: …; --pnmt-font: …;
  --pnmt-bar-bg: …; --pnmt-bar-text: …; --pnmt-panel-radius: …;
}
```

Every `var()` in every PrimeVue component token resolves against these values on `<html>`, including in component blocks injected
later and in overlays teleported to `<body>`. About 80 components follow without being touched. Removing the attribute restores
Default in one step: nothing was mutated, so nothing piles up across repeated previews. The preset is never swapped
(`updatePreset` stays unused).

**Limit.** Re-declaring a palette variable on a descendant has no effect on PrimeVue components there, because their variables were
already resolved on `<html>`. Subtree treatments (§3.4) therefore use their own `--pnmt-bar-*` tokens, or re-declare the specific
component variables they need on that element.

### 3.2 One owner for `<html>`

A new store, `src/stores/appearance.ts`, is the only code that writes `<html>`'s class and design attribute:

```ts
const preview = ref<string | undefined>()                               // the picker's draft; undefined = none
const saved   = computed(() => designOf(session.user?.designId))        // null: Default or unknown
const flipped = computed(() => !!saved.value && preferences.designFlip === saved.value.id)
const active  = computed(() =>
  preview.value !== undefined ? designOf(preview.value)
  : flipped.value ? designOf(saved.value!.counterpart) : saved.value)
const dark    = computed(() => active.value ? active.value.dark : preferences.isDark())
const key     = computed(() => `${active.value?.id ?? 'default'}:${dark.value ? 'dark' : 'light'}`)
function toggle() {                                                     // the sun/moon button
  if (!saved.value) preferences.toggleTheme()                           // Default: exactly as today
  else preferences.designFlip = flipped.value ? undefined : saved.value.id
}
watch(() => session.user?.id, () => (preview.value = undefined))       // sign-out, 401, other account: draft gone
watchEffect(() => { ensureStyle(active.value); toggle 'pnmt-dark' by dark; set/remove data-pnmt-design }, { flush: 'sync' })
```

- `preferences.ts` keeps `theme`, `isDark()` (meaning: Default's mode in this browser) and `toggleTheme()`, and gains
  `designFlip?: string`. `JSON.stringify` drops an `undefined` field, so the stored JSON under Default is byte-identical to today's.
  `apply()` and the `watch([theme, systemDark], apply)` move to the appearance store. The OS media listener stays in preferences.
- `App.vue` calls `useAppearance()` where it calls `usePreferences()` today.
- Sign-in, TOTP sign-in, `/auth/me`, sign-out and the global 401 already go through `session.set(…)`. The design follows from
  `session.user`, so it needs no extra call or request.
- **No flash.** `App.vue` renders nothing until the first route resolves, and the guard awaits `session.load()`. The sync watcher sets
  the attribute inside `session.set`, before the first render.

### 3.3 The catalogue as data

`src/design/designs.ts` is the single source for the generated CSS, the picker tiles, the tests and the server's ID list:

```ts
export interface Design {
  id: string; name: string; line: string; dark: boolean
  counterpart: string                   // a design of the other scheme (§4)
  page: { bg: string; panel: string; border: string; text: string; muted: string }   // hex only
  primary: { color: string; on: string } // filled buttons, links, focus; palette() from @primeuix/themes gives its 50…950
  bar: { bg: string; text: string; border?: string; stripe?: string }
  radius: { control: string; panel: string; overlay: string }
  pill?: boolean; field?: string; focus?: string
  font?: { body?: string; heading?: string; mono?: string }   // bundled or system fonts only (CSP font-src 'self')
  status?: { ok?: string; fail?: string; warn?: string }       // high-contrast designs only
  vars?: Record<string, string>         // further PrimeVue variables (shadows off, field borders)
}
export const designs: readonly Design[]
export function designCss(d: Design): string          // the html:root[data-pnmt-design] rule of §3.1
```

The surface steps 0…950 are mixed from the panel towards the text (light: 0 is the panel; dark: 900 is the panel, 0 the text), so
Aura's hover, border, secondary and disabled shades all come out in the design's own tint.

- `ensureStyle(design)` appends `<style data-pnmt-design-style="id">` once per design actually shown. The CSP allows it
  (`style-src 'self' 'unsafe-inline'`; PrimeVue injects its own styles the same way). The page holds no token CSS for unused designs.
- Colours are **hex only**. `monacoSetup.ts`'s `hex()` accepts only `rgb()` or hex and falls back silently otherwise; `color-mix()` in a
  design would give a wrong editor theme.
- Tiles render their miniature from the same object as inline variables (`--tile-bar`, `--tile-bg`, `--tile-panel`, `--tile-text`,
  `--tile-accent`, `--tile-radius`). Twenty-one tiles never set twenty-one global styles.

### 3.4 Shell, components and decoration

Two source changes in base.css. Both keep Default's computed values identical, which the snapshot in §7.1 proves:

| Where | Change |
| --- | --- |
| `design/decor.css` (instead of AppLayout's styles) `.app-bar`, `.drawer-brand` | Under any named design: `--pnmt-bar-bg/-text/-border/-stripe`, and `--p-button-text-secondary-color`, its hover and active backgrounds and `--p-button-focus-ring-color` re-declared on the bar, so the refresh, sun/moon and user buttons stay readable on a coloured bar. AppLayout's own styles are unchanged. The search field stays a panel-coloured input. |
| `design/base.css` `.panel` | `border-radius: var(--pnmt-panel-radius, var(--p-border-radius-md))`, so panels and controls can have different radii. |
| `design/base.css` `h1–h3` | `font-family: var(--pnmt-heading-font, inherit)`. |

**Component styling across the app** lives in `src/design/decor.css`. It is bundled and inert without the attribute, with one block
per design. Every selector starts with `html:root[data-pnmt-design='x']` and targets only:

- PrimeVue's own classes: `.p-button` and its variants, `.p-inputtext`, `.p-select`, `.p-checkbox`, `.p-toggleswitch`,
  `.p-datatable`, `.p-tabs`/`.p-tab`, `.p-dialog`, `.p-menu`, `.p-toast`, `.p-tag`, `.p-message`, `.p-card`, `.p-paginator`;
- base.css classes: `.panel`, `.panel-header`, `.page`;
- named shell elements: `.app-bar`, `.drawer`, `.nav-item`, `.badge`.

Examples are Windows 95 bevels with inset pressed states on buttons, inputs and panels; XP gloss on primary buttons and the bar;
Solaris CDE's paired bevels; pill buttons for Slay, Atomic age and Aqua; Terminal's `$` before the instance name; Slay's pride stripe;
Atomic age's starburst; Blueprint's grid in the bar only.

No `*`, no bare element selectors without `:not(.board *)`, and nothing on SVG content, chat bubble fills or stored colours.
Decoration is dropped in `@media print`. Hover, pressed, checked, invalid and disabled states come mostly from the tokens, and the
decor rules add only what tokens can't express (bevels, gradients, borders per side).

### 3.5 Code that reads colours in JavaScript

| File | Today | Change |
| --- | --- | --- |
| `components/markdown/CodeEditor.vue`, `MonacoDiff.vue` | `watch(() => preferences.isDark(), …defineTheme)` | Watch `appearance.key`; `defineTheme(appearance.dark)` then `setTheme`. A light→light switch (Default → SUSE) must redraw the editor. Caret, undo and content are untouched because the theme is global. |
| `components/markdown/MermaidDiagram.vue` | redraws on `[source, isDark()]` | Watch `[source, appearance.key]`. The cache key is already the resolved theme JSON plus the source, so stale entries can't be hit. The existing `generation` counter already drops late results. |
| `components/markdown/VisualEditor.vue` | draws Crepe's Mermaid blocks once with `readTheme(isDark())` | Use `appearance.dark`. Blocks that are already rendered don't redraw on a switch, as today with Default's toggle. |
| `layouts/AppLayout.vue` sun/moon | `preferences.isDark()` / `toggleTheme()` | `appearance.dark` for the icon and label, `appearance.toggle()` for the click; tooltip names the counterpart under a named design. Under Default, name, icon and behaviour are unchanged. |

Everything else that knows about dark mode does it in CSS (`:root.pnmt-dark …` in MarkdownView, JsonHighlight, ChatTab,
LoungeLine, LoungeSide, crepeTheme.css) and follows from §3.2. Hard-coded colours (66 hex literals in 15 `.vue` files: Bootstrap
notice colours, Zabbix severities, `#fff` on status fills, QR's white, print black) are meaning colours or sit on fixed fills. They
stay as they are (decision 5).

---

## 4. Catalogue

Dark designs set `.pnmt-dark`; light designs don't. Radii are given as panel / control. ↔ marks a two-way link, → a one-way link
(dark designs are always two-way, so every dark design has its own light partner).

| Tile | ID | Scheme | Sun/moon goes to | Palette and shape |
| --- | --- | --- | --- | --- |
| Default | (null) | browser | (light ↔ dark, as today) | Today's PNMT. The tile reads "Default · follows system (now dark)" / "· Light" / "· Dark". |
| PANAG Classic | `panag-classic` | light | ↔ Dark mode | PANAG red bar, light grey page, white panels, blue actions; 6 / 4 px |
| Dark mode | `dark` | dark | ↔ PANAG Classic | PANAG charcoal page, deep red title bar, blue accents; 6 / 4 px |
| High contrast | `high-contrast` | light | ↔ High contrast dark | Black on white, underlined links, 2 px borders, 3 px focus outline; 2 / 2 px |
| High contrast dark | `high-contrast-dark` | dark | ↔ High contrast | White and yellow on black, 2 px white borders, yellow focus; 2 / 2 px |
| Terminal | `terminal` | dark | ↔ Game Boy Pocket | Green phosphor on black, JetBrains Mono everywhere, `$` prompt; 0 / 0 |
| Game Boy Pocket | `game-boy-pocket` | light | ↔ Terminal | Silver bar, pale sage surfaces, graphite text, olive actions, stepped frames; one rounded panel corner (10 px) / 2 px |
| Amiga | `amiga` | dark | ↔ Windows 95 | Workbench blue page, darker blue panels (orange links need them), white rules, orange accents; 0 / 0. Failure badge in a red-on-black frame. |
| Windows 95 | `win95` | light | ↔ Amiga | Teal page, grey bevelled panels, navy bar; 0 / 0, bevelled buttons with inset pressed state |
| Solaris CDE | `solaris-cde` | dark | ↔ Ubuntu | Plum bar, charcoal work area, bronze accents, paired bevels; 0 / 0 |
| Ubuntu | `ubuntu` | light | ↔ Solaris CDE | Aubergine bar, orange accents, warm grey; 10 / 6 px |
| Blueprint | `blueprint` | dark | ↔ Aqua | Prussian blue, ivory text, cyan rules, drafting grid in the bar only; 0 / 0 |
| Aqua | `aqua` | light | ↔ Blueprint | Ice-blue bar with restrained gloss, pearl panels, cobalt actions; 14 px / pill |
| SUSE Linux | `suse` | light | → Terminal (green) | Pine bar, jungle-green accents, fog-grey page; 8 / 6 px |
| Brasil | `brasil` | light | → Terminal (green) | Green bar, yellow stripe, blue actions; 8 / 6 px |
| Switzerland | `switzerland` | light | → Dark mode (red on charcoal) | Swiss red bar, white, Helvetica stack; 0 / 0, no shadows |
| Slay | `slay` | light | → Solaris CDE (violet → plum) | Violet bar with pride stripe, lavender surfaces; 14 px / pill buttons |
| Peach Melba | `peach-melba` | light | → Solaris CDE (raspberry → plum) | Cream page, peach panels, raspberry actions, plum text; 16 / 8 px |
| Atomic age | `atomic-age` | light | → Amiga (orange accents on blue) | Teal, mustard, burnt orange on cream, starburst in the bar; 16 px / pill |
| Windows XP | `winxp` | light | → Blueprint (blue title bar) | Glossy blue bar, beige panels, green primary; 8 px top corners / 3 px |
| WTF | `wtf` | light | → High contrast dark (loud yellow on black) | Neon, Comic Sans stack for headings, asymmetric radii (`12px 3px 14px 4px`) |

IDs match the board themes where the design exists there. The PANAG source values are in `../panag/public/css/themes.css` (1864
lines) and in PNMTD's own port in `src/boards/themes/themes.css`. The five new designs (Aqua, Solaris CDE, Blueprint, Game Boy Pocket,
Peach Melba) are for the app only, not board themes (open question 3).

---

## 5. Server

| Item | Change |
| --- | --- |
| `PNMTD/Models/Db/UserEntity.cs` | `[MaxLength(40)] public string? DesignId { get; set; }`. No audit attribute: the value is recorded plainly. `AuditModelTests` passes because the name doesn't look like a secret. |
| Migration `UserDesign` in `PNMTD/Data/Migrations` | Adds a nullable column with no default and no backfill. The explicit-column insert in `Import/SqliteImporter.cs`, the CLI and the seed keep working unchanged (null = Default). |
| `PNMTD/Auth/UserDesigns.cs` (new) | `Ids` (named designs, picker order) and `Normalize(string? id)`: `null`, `""` and `"default"` give `null`; a known ID gives itself; anything else is a validation error. |
| `Contracts/Auth.cs` `CurrentUser` | New last parameter `string? DesignId`. `AuthController.ToCurrentUser` passes `user.DesignId` as stored, including unknown values; the client falls back. |
| `AccountController` (in `AuthController.cs`) | `[HttpPut("design")] [Audit(AuditEvents.DesignChanged)]`, body `AccountDesignRequest(string? DesignId)`, returns `AccountDesignItem(string? DesignId)`. Validation goes through `ApiValidator` on field `designId`. Only the signed-in principal's row is written. The security stamp is untouched, so no session ends. Usual gates apply (CSRF, must-change-password, TOTP due), as for `PUT /account/contact`. |
| `Audit/AuditEvents.cs` | `DesignChanged`, registered in `AuditCategory.Users` / `AuditTargets.User`, like `LoungeSwitchesChanged`. |
| `PNMTD.Tests/Hosting/EndpointAuditTests.cs` | `["PUT /api/v1/account/design"] = ("signed-in", Roles.Viewer)`. |
| OpenAPI | Regenerate `openapi.json` and `src/api/schema.d.ts` (`tools/npm.sh run gen:api`). `authApi.saveDesign(designId)` goes in `src/api/auth.ts`. |

**Mixed versions.** An old client ignores the new `designId` field. A new client against an old server sees `designId` undefined and
renders Default. Rolling back leaves the nullable column and its values in place for the next upgrade.

---

## 6. The picker

**Entry.** Only from the user menu. In `AppLayout.vue` `userItems`, add
`{ label: 'Design', icon: 'pi pi-palette', command: () => (designOpen.value = true) }` between Documentation and the separator.
`DesignPicker.vue` is loaded with `defineAsyncComponent` on first open. If the chunk fails to load (for example after an upgrade), an
error toast offers **Reload**. Navigation, sign-out and the sun/moon button don't depend on the chunk.

**Layout.** A modal PrimeVue `Dialog`, `width: min(72rem, 96vw)`. The tile grid has five columns, two below 900 px and one below 420 px.
The body scrolls and the footer (Cancel, Save design) stays visible at phone height. Each tile shows its name, its one-line
description and its scheme with the counterpart ("Light · dark: Terminal").

**Shared tiles.** Extract the board `ThemePicker.vue` tile grid into `components/ChoiceTiles.vue`. It is presentational: items
`{ id, name, line }`, a `#preview` slot for the miniature, and `v-model` for the selection. Tiles are **native radios**
(`<label class="tile"><input type="radio" name=… class="sr-only">`), which gives arrow keys and Space for free.
`:has(input:checked)` draws the selected outline plus a check icon; a different dashed ring via `:has(input:focus-visible)` shows
keyboard focus. The board picker moves to `ChoiceTiles` in the same change and keeps `data-test="theme-…"` on the label, so
`e2e/boards.spec.ts` keeps passing.

**Behaviour.**

| Event | Effect |
| --- | --- |
| Open | `preview` = saved design (or `'default'`). The checked tile is focused and scrolled into view. The page stays mounted underneath: drafts, table widths, map pan/zoom and unsaved moves are untouched because only `<html>` attributes change. |
| Click / arrow onto a tile | `appearance.preview = id`. Page, dialog and overlays change at once. A "Preview" tag appears in the footer while the draft differs from the saved design. |
| Cancel, Esc, ×, route change | `preview = undefined`: back to the saved design, its counterpart flag and the browser's current mode (OS changes during the preview are respected). |
| Save design | Disabled while pending or when the draft equals the saved design. Calls `PUT /account/design`, then `session.user.designId = result`, `preferences.designFlip = undefined`, `preview = undefined`, and closes. While pending, the dialog can't be dismissed (`closable` and `closeOnEscape` false). |
| Save fails | The dialog stays open with the draft and shows an inline `Message` with the error; Save is clickable again. On `403 totp_due` the existing daily-code dialog opens on top, and after the code the person clicks Save again. |
| Sign-out / 401 / other account | The watcher in §3.2 drops the draft. The dialog closes because `AppLayout` unmounts. |
| Close | Focus returns to the user-menu button (`.user-button`). |

---

## 7. Verification

Default gets the full treatment. The named designs get only what is automatic and cheap: no per-design manual review, no contrast
audit, no per-page screenshots as a gate.

### 7.1 Default stays identical (the release blocker)

**Step 0, before any feature code**, in its own commit: add `e2e/support.ts` `appearanceSnapshot(page)`, which returns:

- every custom property (`--p-*`, `--pnmt-*`) declared in any stylesheet, with its computed value on `<html>`
  (names collected from `document.styleSheets`, values from `getComputedStyle`);
- `html` class, `color-scheme`, and computed `color`, `background-color`, `border-*`, `border-radius`, `box-shadow`, `font-family`,
  `font-size`, `height` and `padding` of a fixed list: `body`, `.app-bar`, `.drawer`, `.nav-item.active`, `.panel`, `.p-button`
  (primary, secondary, text), `.p-datatable thead th`, `.p-datatable tbody td`, `.p-inputtext`, `.p-tag`, and the open user `Menu`;
- the `pnmt.preferences` JSON.

Run it on the dashboard and on a list page, in light and dark at 1440 × 900, and commit the results as
`e2e/fixtures/default-appearance-{light,dark}.json`. `e2e/designs.spec.ts` then requires an exact match:

1. fresh browser (system light and system dark); explicit light on a dark OS and the reverse;
2. after opening the picker and cancelling;
3. after previewing several designs, including Default, light and dark ones, and cancelling;
4. after saving a named design, toggling its counterpart, then saving Default and reloading;
5. after the sun/moon toggle under Default with `PUT /account/design` blocked by `page.route`, which also asserts that no design
   request was made.

The only accepted difference is the new **Design** row in the user menu, which is excluded from the menu entry comparison by
label. Any other difference blocks the release until its cause is found. The fixture is never regenerated just to make a test pass.

Existing `auth`, `dashboard`, `knowledge`, `boards` and `board-messages` specs must pass unchanged.

### 7.2 Unit tests (vitest)

- `design/designs.test.ts`, one loop over all designs:
  - IDs are unique; every `counterpart` exists and has the other scheme; every dark design's counterpart points back to it.
  - All values are hex; text on panel is ≥ 4.5:1 (the one readability check).
  - Every variable `designCss()` writes is one PrimeUIX declares for `PnmtPreset` (built with `Theme.setTheme` and
    `Theme.getCommon`/`getComponent`), or one base.css or §3.4 declares. A typo or a token renamed by a PrimeVue upgrade fails here.
- `stores/appearance.test.ts`, for the mechanism Default depends on:
  - draft beats counterpart beats profile beats Default;
  - an unknown ID, or `designId` undefined (old server), gives Default;
  - a dark design sets `.pnmt-dark` without touching `preferences.theme`;
  - the toggle under Default changes only `theme`, and under a named design only `designFlip`;
  - a flag for another ID is ignored;
  - a change of `session.user.id` drops the draft;
  - preview and cancel write nothing to `localStorage`.

### 7.3 Server tests (MSTest)

`PUT /account/design` with a known ID, `"default"`, `null` and an unknown ID (400 naming `designId`). Login and `/auth/me` return the
value. Another user's row is unchanged. An audit `DesignChanged` entry is written. A test like
`BoardsTests.TheServerKnowsTheBoardAppsThemes` reads `src/design/designs.ts` and compares its IDs with `UserDesigns.Ids`.

### 7.4 Browser smoke for the named designs (in `e2e/designs.spec.ts`)

- One flow: save SUSE, reload, check that it is applied; the moon shows Terminal and the sun returns to SUSE. Sign out and see the
  sign-in page in Default.
- One loop: preview each of the twenty named designs on the dashboard and check the attribute and that no console error appears.
  `shot()` writes `test-results/screens/design-<id>.png` for a glance, not as a gate.

---

## 8. Delivery: one release

All work lands as commits on master. The release follows only when everything is done.

| Step | Content | Done when |
| --- | --- | --- |
| 0 | `appearanceSnapshot` and the committed Default fixtures (§7.1), on the unchanged code. | Fixtures committed; the spec passes on master. |
| 1 | Server: column, migration, `UserDesigns`, `CurrentUser.DesignId`, `PUT /account/design`, audit, OpenAPI and schema. | §7.3 green; the UI is unchanged. |
| 2 | `appearance` store and preferences refactor (§3.2), §3.4 shell tokens, §3.5 watchers, `ChoiceTiles`, the picker, and the board picker moved onto `ChoiceTiles`. Built and checked with SUSE, Windows 95 and Terminal first, because they exercise a coloured bar, bevels across components, and dark plus monospace. | §7.1 and §7.2 green with three designs. |
| 3 | The other seventeen designs with their `decor.css` blocks. | §7.2 and §7.4 green. |
| 4 | Release as usual: version bump, a release note naming the feature, and a few design screenshots in the user documentation. | |

**Rollback.** The previous version ignores the column; saved values stay for the next upgrade. No data migration runs on read.

---

## 9. Decisions from the review, and remaining questions

Settled (2026-12-04):

1. PANAG Classic and PANAG's Dark mode (charcoal, red bar) are both offered.
2. The five new designs ship in the first release.
3. The sun/moon button stays: Default's switch as today. Every named design is light or dark and is linked to one of the other
   scheme (§4), without adding designs.
4. Default's light/dark stays per browser.
5. Designs style all components. Only Default must be perfect; testing of the others is kept to a minimum.
6. Status colours stay identical in all designs (shade-only changes for the high-contrast pair); decided in this plan, decision 5.
7. Anonymous pages always use Default.
8. There is no instance-wide default design: the default is Default.
9. The picker is reached only from the user menu.
10. All designs ship in one release.

Still open:

1. **The links in §4.** The six two-way pairs are PANAG Classic ↔ Dark mode, High contrast ↔ High contrast dark, Game Boy
   Pocket ↔ Terminal, Windows 95 ↔ Amiga, Ubuntu ↔ Solaris CDE and Aqua ↔ Blueprint. The eight remaining light designs link one way.
   Change any?
2. **System mode for named designs.** As planned, a named design ignores the OS scheme and the sun/moon flag is the only switch. Should
   a browser in *System* mode instead show the counterpart automatically when the OS is dark?
3. **Board themes.** Should the five new designs also become wall-board themes (`BoardThemes.Ids`, `registry.ts`, `themes.css`), or
   stay app-only as planned?
