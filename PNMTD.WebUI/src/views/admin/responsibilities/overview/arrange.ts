import { packSiblings } from 'd3-hierarchy'
import type { Point } from '@/components/graph/forceLayout'
import { boxAt, CARD_WIDTH, overlaps, type Rect, type Size } from './cardGeometry'

export type Form = 'circle' | 'clusters' | 'grid'
export interface ArrangeItem {
  id: string
  name: string
  card: Size
  owner?: { id: string; name: string }
}

const GAP = 12
const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' })
const byName = (a: ArrangeItem, b: ArrangeItem) => collator.compare(a.name, b.name) || a.id.localeCompare(b.id)
export const UNASSIGNED = 'cluster:unassigned'

// Include the owner's visible name below the marker (the canvas truncates it at 28 characters).
export function hubSize(owner?: ArrangeItem['owner']): Size {
  return { w: owner ? Math.max(40, Math.min(28, Array.from(owner.name).length) * 12) : 90, h: 72 }
}

export function gridColumns(width: number): number {
  return Math.max(1, Math.min(3, Math.floor((width - 48 + GAP) / (CARD_WIDTH + GAP))))
}

/** Free boxes fill successive available slots. Saved centres and notes are obstacles. */
export function grid(
  items: readonly ArrangeItem[],
  columns: number,
  obstacles: readonly Rect[] = [],
): Map<string, Point> {
  const ordered = [...items].sort(byName)
  const count = Math.max(1, Math.min(columns, ordered.length))
  const out = new Map<string, Point>()
  let index = 0
  let top = 0
  while (index < ordered.length) {
    let rowHeight = 0
    let nextFree = Infinity
    for (let col = 0; col < count && index < ordered.length; col++) {
      const item = ordered[index]!
      const p = { x: (col - (count - 1) / 2) * (CARD_WIDTH + GAP), y: top + item.card.h / 2 }
      const box = boxAt(p, item.card)
      const hits = obstacles.filter((b) => overlaps(box, b, GAP))
      if (hits.length) {
        nextFree = Math.min(nextFree, Math.max(...hits.map((b) => b.y + b.h + GAP)))
        continue
      }
      out.set(item.id, p)
      index++
      rowHeight = Math.max(rowHeight, item.card.h)
    }
    top = rowHeight ? top + rowHeight + GAP : nextFree + 0.01
  }
  return out
}

function groupsByOwner(items: readonly ArrangeItem[]) {
  const groups = new Map<string, ArrangeItem[]>()
  for (const item of [...items].sort(byName)) {
    const key = item.owner ? 'person:' + item.owner.id : UNASSIGNED
    const members = groups.get(key)
    if (members) members.push(item)
    else groups.set(key, [item])
  }
  return [...groups].sort(
    ([a, aa], [b, bb]) =>
      Number(a === UNASSIGNED) - Number(b === UNASSIGNED) ||
      bb.length - aa.length ||
      collator.compare(aa[0]!.owner?.name ?? '', bb[0]!.owner?.name ?? '') ||
      a.localeCompare(b),
  )
}

/** A diagonal between successive centres clears every corner, including on neighbouring rings. */
function rings(items: readonly ArrangeItem[], hub?: Size): Map<string, Point> {
  const out = new Map<string, Point>()
  const diagonal = Math.max(...items.map((i) => Math.hypot(i.card.w + GAP, i.card.h + GAP)))
  const inside = hub ? Math.hypot(hub.w, hub.h) / 2 + diagonal / 2 + GAP : 0
  if (items.length === 1) return out.set(items[0]!.id, { x: inside, y: 0 })
  let radius = Math.max(inside, diagonal)
  let index = 0
  while (index < items.length) {
    const capacity = Math.floor(Math.PI / Math.asin(diagonal / (2 * radius)) + 1e-8)
    const count = !hub && items.length <= 24 ? items.length : Math.min(capacity, items.length - index)
    // Use the smallest first ring that clears both the hub and its neighbours.
    const r = index ? radius : Math.max(inside, diagonal / (2 * Math.sin(Math.PI / count)))
    for (let j = 0; j < count; j++) {
      const angle = (2 * Math.PI * j) / count - Math.PI / 2
      out.set(items[index++]!.id, { x: r * Math.cos(angle), y: r * Math.sin(angle) })
    }
    radius = r + diagonal
  }
  return out
}

function clusterTemplate(key: string, items: ArrangeItem[]) {
  return rings(items, hubSize(items[0]!.owner)).set(key, { x: 0, y: 0 })
}

export function arrange(form: Form, items: readonly ArrangeItem[], columns: number): Map<string, Point> {
  if (!items.length) return new Map()
  if (form === 'grid') {
    const points = grid(items, columns)
    const bottom = Math.max(...items.map((i) => points.get(i.id)!.y + i.card.h / 2))
    for (const p of points.values()) p.y -= bottom / 2
    return points
  }
  if (form === 'circle') {
    const ordered = [...items].sort(
      (a, b) =>
        Number(!a.owner) - Number(!b.owner) ||
        collator.compare(a.owner?.name ?? '', b.owner?.name ?? '') ||
        (a.owner?.id ?? '').localeCompare(b.owner?.id ?? '') ||
        byName(a, b),
    )
    return rings(ordered)
  }
  const clusters = groupsByOwner(items).map(([key, members]) => {
    const points = clusterTemplate(key, members)
    const reach = Math.max(
      ...members.map((i) => {
        const p = points.get(i.id)!
        return Math.hypot(Math.abs(p.x) + i.card.w / 2, Math.abs(p.y) + i.card.h / 2)
      }),
    )
    return { points, r: reach + GAP, x: 0, y: 0 }
  })
  packSiblings(clusters)
  const out = new Map<string, Point>()
  for (const c of clusters) for (const [id, p] of c.points) out.set(id, { x: c.x + p.x, y: c.y + p.y })
  return out
}

/** Only pins groups whose saved centres still match a ring and whose hub is free. */
export function recoverHubs(
  items: readonly ArrangeItem[],
  saved: ReadonlyMap<string, Point>,
  occupied: readonly Rect[],
) {
  const hubs = new Map<string, Point>()
  const taken = [...occupied]
  for (const [key, group] of groupsByOwner(items)) {
    if (!group.every((item) => saved.has(item.id))) continue
    const template = clusterTemplate(key, group)
    const first = group[0]!.id
    const centre = { x: saved.get(first)!.x - template.get(first)!.x, y: saved.get(first)!.y - template.get(first)!.y }
    const matches = group.every(({ id }) => {
      const p = template.get(id)!
      const actual = saved.get(id)!
      return Math.abs(actual.x - centre.x - p.x) <= 0.011 && Math.abs(actual.y - centre.y - p.y) <= 0.011
    })
    const box = boxAt(centre, hubSize(group[0]!.owner))
    if (matches && !taken.some((b) => overlaps(b, box, GAP))) {
      hubs.set(key, centre)
      taken.push(box)
    }
  }
  return hubs
}

/** Translate the complete arrangement, including hubs, until it clears the notes. */
export function place(
  form: ReadonlyMap<string, Point>,
  centre: Point,
  notes: readonly Rect[],
  items: readonly ArrangeItem[],
) {
  const sizes = new Map<string, Size>(items.map((i) => [i.id, i.card]))
  for (const [key, group] of groupsByOwner(items)) sizes.set(key, hubSize(group[0]!.owner))
  // Match the mean used by Arrange on the canvas so applying a form twice keeps it in place.
  const members = items.map((i) => form.get(i.id)!)
  const shift = {
    x: centre.x - members.reduce((sum, p) => sum + p.x, 0) / (members.length || 1),
    y: centre.y - members.reduce((sum, p) => sum + p.y, 0) / (members.length || 1),
  }
  const at = (dx: number, dy: number) =>
    new Map(
      [...form].map(([id, p]) => [
        id,
        {
          x: Math.round((p.x + shift.x + dx) * 100) / 100,
          y: Math.round((p.y + shift.y + dy) * 100) / 100,
        },
      ]),
    )
  // Larger rings need a longer search radius to move entirely past a central note.
  const reach = Math.max(0, ...members.map((p) => Math.hypot(p.x, p.y)))
  const step = Math.max(60, reach / 6)
  for (let i = 0; i <= 200; i++) {
    const radius = step * Math.sqrt(i)
    const angle = i * 2.399963
    const points = at(radius * Math.cos(angle), radius * Math.sin(angle))
    if ([...points].every(([id, p]) => !notes.some((n) => overlaps(boxAt(p, sizes.get(id)!), n, 24))))
      return { points, clear: true }
  }
  return { points: at(0, 0), clear: false }
}
