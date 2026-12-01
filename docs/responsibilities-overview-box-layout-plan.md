# Responsibilities overview redesign

On [Operations → Responsibilities → Overview](http://localhost:7327/pnmt-admin/operations/responsibilities/overview), draw each responsibility as a compact box with its name and short summary inside. Use a narrow alphabetical grid on first load for responsibilities without saved positions. Offer **Arrange → Around their responsible** for the question “What does this person look after?”

Implemented in **1.35.5**. [Release notes](release-notes-1.35.md#1355)

## Overview before 1.35.5

| Part | Finding |
| --- | --- |
| [OverviewCanvas.vue](../PNMTD.WebUI/src/views/admin/responsibilities/overview/OverviewCanvas.vue) | A responsibility is a circle of radius 26. Its name sits below and is cut at 28 characters. Its summary is in the SVG tooltip. The attention mark occupies the centre and the global stand-in badge sits on the rim. Fit and selection also assume a round body. |
| [overviewLayout.ts](../PNMTD.WebUI/src/views/admin/responsibilities/overview/overviewLayout.ts) | On first load, saved responsibility centres are fixed. The shared force layout places free nodes using a radius plus a constant allowance for the label. People and notes are the default visible layers. |
| [arrange.ts](../PNMTD.WebUI/src/views/admin/responsibilities/overview/arrange.ts) | Arrange already offers Grid, Around their responsible, and Circle. Grid aims for a 16:10 footprint. All three use one cell derived from the longest truncated name. Owner clusters are grouped by the first person in the escalation order. The algorithm calculates cluster centres, then returns only responsibility coordinates. The person can drift away from the centre, especially when linked to another group as a deputy. |
| [OverviewTab.vue](../PNMTD.WebUI/src/views/admin/responsibilities/overview/OverviewTab.vue) | Arrange previews positions, checks all notes including hidden and moved notes, and fits the result. View users can discard a local arrangement. Edit users can save it for everyone. Save includes moved responsibilities, displayed responsibilities without a saved position, and moved notes. The map refreshes every minute. |
| [ResponsibilityMapService](../PNMTD/Responsibilities/ResponsibilityMap.cs) | The map already returns the name, summary, colour, attention and stand-in flags, ordered escalation steps, optional saved coordinates, links and notes. The redesign can use the current API and database schema. |

The local route served the application shell. The map API required authentication, so the findings above come from the implementation. The examples below use the repository's Network and Backup seed entries.

## Box design

```text
┌──────────────────────────┐  ┌──────────────────────────┐
│ Backup                   │  │ Network                  │
│ The nightly backups, the │  │ Switches, routers, the   │
│ NAS and the offsite …    │  │ firewalls and the WAN …  │
└──────────────────────────┘  └──────────────────────────┘
```

- Use the existing SVG node group as the single hit target. Give it a rounded rectangle, a panel-coloured background, a responsibility-colour accent and theme text colours. Keep people identifiable by their circular initials. Keep sticky notes visually distinct through their paper fill.
- Start with a width of 176 map units, 10 units of padding, a bold title and a quieter two-line summary. Wrap the full name, including unbroken strings, and grow the box vertically for it. Omit the summary row when empty. Ellipsize an overflowing summary and expose its full text in the tooltip and details drawer. The longer Markdown description belongs on the responsibility page.
- Reserve space for ⚠ and G when present. Give both marks accessible names. Draw focus, selection and the dashed unsaved outline around the entire box. Clicking any text selects the box. Keep double-click, Enter and arrow-key movement on the existing group.

## Automatic placement

**Narrow grid.** Use one to three columns, capped by the available canvas width at normal zoom. Start with a 12-unit horizontal and vertical gap. Sort by responsibility name using the existing numeric collator and break ties by ID. Fill left to right, then down. Align the tops within a row and advance by that row's tallest box. On a phone, start at a readable scale at the top of the first column and allow vertical panning. Keep Fit available for seeing the whole map.

On initial load, reserve saved boxes and notes first and skip occupied grid slots when placing automatic responsibilities. Compute the column count on entry and explicit Arrange. A drawer opening, a poll, or a layer toggle should not reorder the boxes. An explicit **Arrange → Narrow grid** previews a fresh grid for *all* responsibilities, including previously saved ones. This gives an editor a way to resolve overlaps where an older hand-arranged layout placed circles close together.

**Around their responsible.** Use the effective first escalation step, as the application does today. A deputy or global person who stands in therefore gets the centre of that group. Sort each person's boxes by name and ID, starting at twelve o’clock and proceeding clockwise. A single box can sit beside its person. For a large group, add concentric rings once the next ring is more compact than enlarging the first. Size the rings against the actual box corners and the owner's marker and name. Pack the resulting groups with the existing `packSiblings`. Put responsibilities with an empty escalation order together in a compact group labelled “Unassigned”.

Return responsibility centres **and** a temporary centre keyed by person ID for each owner. Translate both together when clearing notes. Pin the owner's one existing person node there while the arrangement is active. Responsible, Deputy and Both continue to select which edges and people are visible. Reserve the same centre with People hidden or a line filter that hides the owner, so toggling visibility cannot change group membership. The existing whole-map Circle command can use the new box geometry too.

## Implementation sequence

1. **Give rendering and layout the same dimensions.** In the overview module, calculate each box's wrapped lines, width, height and bounds from its name, summary and badges. Use the same font metrics to wrap and draw the text. Replace the responsibility branch in `OverviewCanvas.vue` with a centred rectangle and SVG text lines. Use those bounds for Fit, focus and edge attachment, including parallel curved edges. Keep responsibility coordinates centre-based and note coordinates top-left-based so existing layouts open in place.
2. **Adapt the existing arrangements.** Pass measured boxes into `arrange.ts`. Replace the 16:10 column heuristic and circle-based note bounds. Use per-row heights for the grid and padded rectangle intersection tests for rings and note clearance. Include singleton boxes when computing a group's packing radius. Keep the bounded search and its existing notice when notes obstruct an entire arrangement.
3. **Connect automatic placement and explicit Arrange separately.** In `OverviewTab.vue` and `overviewLayout.ts`, generate default grid coordinates only for automatic responsibilities. Pass them as fixed inputs to the force pass that places people and linked objects. Use the box half-diagonal as a conservative collision radius in that pass. Keep computed initial placement outside the moved-items state so opening or refreshing the view is clean. For explicit Arrange, use the existing preview, Save, Discard and hand-move confirmation flow. Maintain person centres separately from savable moves. Respect a subsequent drag and clear temporary centres on Discard, reset or a different Arrange.
4. **Recover the owner centre after a save.** The API stores coordinates only. Recompute each owner's ring template from the current members. If the saved box centres match that template up to one translation and save-rounding tolerance, apply the same translation to the owner centre. This works for multiple rings. For a singleton, use the same offset beside the box whenever that space is free. Fall back to existing neighbour-based placement when the coordinates or available space no longer fit. Update the Arrange labels and [in-app help](../PNMTD.WebUI/src/views/docs/ResponsibilitiesDocs.vue). Keep layer, line and focus links working through the existing overview route.

## Acceptance checks

- Extend [arrange.test.ts](../PNMTD.WebUI/src/views/admin/responsibilities/overview/arrange.test.ts) with actual short, long and empty-summary boxes. Assert row-major order, one and three columns, stable tie-breaking on shuffled input and disjoint bounds including padding. Exercise single-owner groups of one, two and many boxes, multiple owners, fallback owners, unassigned boxes and note conflicts. Retain the existing 100-responsibility timing check.
- Extend [overviewLayout.test.ts](../PNMTD.WebUI/src/views/admin/responsibilities/overview/overviewLayout.test.ts) with a mix of legacy saved centres, unsaved boxes and hidden notes. Check that the automatic boxes fit in free slots and that the owner stays centred when also shown as another owner's deputy. Confirm that visible linked objects clear box text.
- Extend the [responsibilities browser tests](../PNMTD.WebUI/e2e/responsibilities.spec.ts) to check text inside the rectangle, a long name with both marks, focus and selection by keyboard, and edge attachment after a drag. Compare the narrow grid and owner rings at desktop and phone widths and in both themes.
- Follow the full lifecycle in the browser. A fresh visit shows a grid with no save bar. Arrange and Discard restore the preceding positions. A refresh during preview preserves pending moves. A view-only preview issues no write. An editor can save, reload and recover the ring and owner centre, then return one or all boxes to automatic placement. Search, the details drawer, notes and linked-object layers remain usable throughout.
