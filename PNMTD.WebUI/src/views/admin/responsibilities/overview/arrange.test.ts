import { describe, expect, it } from 'vitest'
import {
  arrange,
  grid,
  gridColumns,
  hubSize,
  place,
  recoverHubs,
  UNASSIGNED,
  type ArrangeItem,
  type Form,
} from './arrange'
import { boxAt, cardPort, measureCard, overlaps, type Rect } from './cardGeometry'

const anna = { id: 'a', name: 'Anna Muster' }
const ben = { id: 'b', name: 'Ben Keller' }
function items(n: number): ArrangeItem[] {
  return Array.from({ length: n }, (_, i) => {
    const name = i % 4 ? 'Network ' + i : 'Verantwortungsbereich'.repeat(4)
    return {
      id: 'responsibility:' + i,
      name,
      card: measureCard(name, i % 2 ? 'Nightly backups' : '', true, true),
      owner: [anna, ben, undefined][i % 3],
    }
  })
}
function boxes(list: ArrangeItem[], points: ReadonlyMap<string, { x: number; y: number }>) {
  const out: Rect[] = []
  for (const [id, p] of points) {
    const item = list.find((i) => i.id === id)
    const owner = list.find((i) => 'person:' + i.owner?.id === id)?.owner
    out.push(boxAt(p, item?.card ?? hubSize(owner)))
  }
  return out
}
const forms: Form[] = ['circle', 'clusters', 'grid']

describe('responsibility cards', () => {
  it('wraps the entire name within the badge gutter and truncates only the summary', () => {
    const name = 'Verantwortungsbereich'.repeat(5)
    const card = measureCard(name, 'A full sentence '.repeat(12), true, true)
    expect(card.title.join('')).toBe(name)
    expect(card.title.length).toBeGreaterThan(2)
    expect(card.summary).toHaveLength(2)
    expect(card.summary[1]).toMatch(/…$/)
    expect(measureCard('Backup').summary).toEqual([])
    expect(card.h).toBeGreaterThan(measureCard('Backup').h)
  })
  it('attaches a line at the edge of the actual box', () => {
    expect(cardPort({ x: 50, y: 60 }, { x: 50, y: -200 }, { w: 176, h: 60 })).toEqual({ x: 50, y: expect.closeTo(30) })
  })
})

describe('arranging the overview', () => {
  for (const form of forms) {
    it(form + ' is deterministic and clears every card and owner', () => {
      for (const n of [0, 1, 2, 3, 10, 24, 25, 61, 120]) {
        const list = items(n)
        const points = arrange(form, list, 3)
        expect([...arrange(form, [...list].reverse(), 3)].sort()).toEqual([...points].sort())
        expect(list.every((i) => points.has(i.id))).toBe(true)
        const occupied = boxes(list, points)
        occupied.forEach((b, i) => expect(occupied.slice(i + 1).some((o) => overlaps(b, o, 11.98))).toBe(false))
      }
    })
  }
  it('fills available columns alphabetically and advances by the tallest box', () => {
    const list = items(8)
    expect(gridColumns(360)).toBe(1)
    expect(gridColumns(800)).toBe(3)
    const one = grid(list, 1)
    const points = grid(list, 3)
    expect(new Set([...one.values()].map((p) => p.x)).size).toBe(1)
    expect(new Set([...points.values()].map((p) => p.x)).size).toBe(3)
    expect([...points.keys()]).toEqual([1, 2, 3, 5, 6, 7, 0, 4].map((i) => 'responsibility:' + i))
    const obstacle = { x: -500, y: -100, w: 1000, h: 300 }
    expect(boxes(list, grid(list, 3, [obstacle])).every((b) => !overlaps(obstacle, b, 12))).toBe(true)
  })
  it('restores owner centres for singletons, multi-ring groups and unassigned boxes from rounded saved places', () => {
    const list = items(40).map((i, n) => ({ ...i, owner: n === 0 ? undefined : n === 1 ? ben : anna }))
    const note = { x: -200, y: -100, w: 500, h: 250 }
    const { points, clear } = place(arrange('clusters', list, 3), { x: 100, y: 25 }, [note], list)
    expect(clear).toBe(true)
    expect(boxes(list, points).every((b) => !overlaps(b, note, 24))).toBe(true)
    const saved = new Map([...points].filter(([id]) => id.startsWith('responsibility:')))
    const hubs = recoverHubs(list, saved, [...boxes(list, saved), note])
    for (const id of ['person:a', 'person:b', UNASSIGNED]) {
      expect(hubs.get(id)!.x).toBeCloseTo(points.get(id)!.x, 1)
      expect(hubs.get(id)!.y).toBeCloseTo(points.get(id)!.y, 1)
    }
    saved.set(list[5]!.id, { x: 15, y: 37 })
    expect(recoverHubs(list, saved, []).has('person:a')).toBe(false)
  })
  it('returns a centred preview when notes cover all candidates', () => {
    const list = items(2)
    expect(place(arrange('grid', list, 3), { x: 0, y: 0 }, [{ x: -1e5, y: -1e5, w: 2e5, h: 2e5 }], list).clear).toBe(
      false,
    )
  })
  it('arranges 100 responsibilities quickly', () => {
    const list = items(100)
    const start = performance.now()
    for (const form of forms) arrange(form, list, 3)
    expect(performance.now() - start).toBeLessThan(600)
  })
})
