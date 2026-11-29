import { describe, expect, it } from 'vitest'
import type { LogicListItem } from '@/api/logic'
import { activeFilters, emptyFilter, filterLogics, hasProblems, reordered, targetOptions } from './listFilter'

/** docs/logic-plan.md §8.1: the list's filters, on or off, a sensor or host, an action kind, has problems, the search. */

const item = (id: string, parts: Partial<LogicListItem>): LogicListItem => ({
  id,
  name: id,
  description: null,
  enabled: true,
  position: 0,
  mode: 'WhileItLasts',
  definition: { actions: [] },
  names: [],
  openNow: 0,
  lastRun: null,
  runs24h: 0,
  problems: [],
  updatedAt: '2026-11-29T10:00:00Z',
  updatedByName: null,
  ...parts,
})

const ups = item('ups', {
  name: 'UPS on battery',
  description: 'The cellar',
  definition: {
    actions: [{ kind: 'BoardMessage' }, { kind: 'Pushover' }],
    endActions: [{ kind: 'Email' }],
  },
  names: [
    { kind: 'Sensor', id: 's1', name: 'UPS cellar', exists: true, detail: 'Cellar' },
    { kind: 'Board', id: 'b1', name: 'Office wall', exists: true, detail: null },
  ],
})
const web = item('web', {
  name: 'Web down',
  enabled: false,
  definition: { actions: [{ kind: 'Address' }] },
  names: [{ kind: 'Host', id: 'h1', name: 'Web 1', exists: true, detail: null }],
})
const broken = item('broken', {
  name: 'Old',
  definition: { actions: [{ kind: 'LoungeMessage' }] },
  names: [{ kind: 'Sensor', id: 's2', name: 'Gone', exists: false, detail: null }],
})
const throttled = item('throttled', { name: 'Flapping', problems: ['Throttled at 10:42'] })
const all = [ups, web, broken, throttled]
const ids = (list: LogicListItem[]) => list.map((l) => l.id)

describe("the list's filters", () => {
  it('shows everything without a filter', () => {
    expect(ids(filterLogics(all, emptyFilter()))).toEqual(['ups', 'web', 'broken', 'throttled'])
    expect(activeFilters(emptyFilter())).toBe(0)
  })

  it('filters on and off', () => {
    expect(ids(filterLogics(all, { ...emptyFilter(), enabled: 'on' }))).toEqual(['ups', 'broken', 'throttled'])
    expect(ids(filterLogics(all, { ...emptyFilter(), enabled: 'off' }))).toEqual(['web'])
  })

  it('filters by a sensor or host the logic names', () => {
    expect(ids(filterLogics(all, { ...emptyFilter(), target: 'Sensor:s1' }))).toEqual(['ups'])
    expect(ids(filterLogics(all, { ...emptyFilter(), target: 'Host:h1' }))).toEqual(['web'])
    // A sensor's id as a host's: no match.
    expect(ids(filterLogics(all, { ...emptyFilter(), target: 'Host:s1' }))).toEqual([])
  })

  it('filters by an action kind, among the end actions too', () => {
    expect(ids(filterLogics(all, { ...emptyFilter(), action: 'Pushover' }))).toEqual(['ups'])
    expect(ids(filterLogics(all, { ...emptyFilter(), action: 'Email' }))).toEqual(['ups'])
    expect(ids(filterLogics(all, { ...emptyFilter(), action: 'LoungeMessage' }))).toEqual(['broken'])
    expect(ids(filterLogics(all, { ...emptyFilter(), action: 'RedmineTicket' }))).toEqual([])
  })

  it("filters by problems: a missing reference or the server's lines", () => {
    expect(hasProblems(broken)).toBe(true)
    expect(hasProblems(throttled)).toBe(true)
    expect(hasProblems(ups)).toBe(false)
    expect(ids(filterLogics(all, { ...emptyFilter(), problems: true }))).toEqual(['broken', 'throttled'])
  })

  it('searches the name and the description, and combines the filters', () => {
    expect(ids(filterLogics(all, { ...emptyFilter(), search: 'CELLAR' }))).toEqual(['ups'])
    expect(ids(filterLogics(all, { ...emptyFilter(), search: 'down' }))).toEqual(['web'])
    const f = { ...emptyFilter(), enabled: 'on' as const, action: 'Address' as const }
    expect(ids(filterLogics(all, f))).toEqual([])
    expect(activeFilters({ ...f, problems: true, target: 'Host:h1' })).toBe(4)
  })

  it("offers the sensors and hosts the logics name, a sensor with its host's name", () => {
    expect(targetOptions(all)).toEqual([
      { value: 'Sensor:s1', label: 'Cellar / UPS cellar' },
      { value: 'Sensor:s2', label: 'Gone' },
      { value: 'Host:h1', label: 'Web 1 (host)' },
    ])
  })

  it('moves an id for the order', () => {
    expect(reordered(['a', 'b', 'c', 'd'], 0, 2)).toEqual(['b', 'c', 'a', 'd'])
    expect(reordered(['a', 'b', 'c', 'd'], 3, 0)).toEqual(['d', 'a', 'b', 'c'])
    expect(reordered(['a', 'b'], 0, 5)).toEqual(['a', 'b'])
  })
})
