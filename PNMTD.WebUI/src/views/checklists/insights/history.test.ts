import { describe, expect, it } from 'vitest'
import { historySummary, lineChart, outcomeOf, pointLabel, rangeText } from './history'
import { backups, point, temperature } from './testData'

const box = { width: 436, height: 96, left: 36, right: 0, top: 8, bottom: 18 }

/** docs/checklists-plan.md §8.2: a Value item as a line with its range, a Check item as a row of outcomes, each answer in words. */
describe("an item's history", () => {
  it('says a range in words', () => {
    expect(rangeText(18, 26, '°C')).toBe('18 to 26 °C')
    expect(rangeText(18, null, '°C')).toBe('at least 18 °C')
    expect(rangeText(null, 0.5)).toBe('at most 0.5')
    expect(rangeText(null, null)).toBeNull()
  })

  it('draws a Value item as a line over its runs, broken where a run has no number, with its range as a band', () => {
    const chart = lineChart(temperature.points, temperature.min, temperature.max, box)
    expect(chart.slots.map((s) => s.x)).toEqual([86, 186, 286, 386])
    expect(chart.marks.map((m) => [m.index, m.value, m.outOfRange])).toEqual([
      [0, 21.5, false],
      [1, 27, true],
      [3, 23, false],
    ])
    expect(chart.path).toMatch(/^M86,[\d.]+L186,[\d.]+M386,[\d.]+$/)
    // The scale holds the values and the range, a little beyond both: 27 is above the band's top, 18 its bottom.
    expect(chart.domain.low).toBeLessThan(18)
    expect(chart.domain.high).toBeGreaterThan(27)
    const out = chart.marks[1]!
    expect(out.y).toBeLessThan(chart.band!.y1)
    expect(chart.band!.y2).toBe(chart.y(18))
    expect(chart.edges.map((e) => e.label)).toEqual(['26', '18'])
  })

  it('keeps one value off the band edges and copes with none', () => {
    const one = lineChart([point('x', '2026-03-02', { number: 5 })], null, null, box)
    expect(one.band).toBeNull()
    expect(one.domain.low).toBeLessThan(5)
    expect(one.domain.high).toBeGreaterThan(5)
    expect(lineChart([], 1, 2, box).path).toBe('')
  })

  it('shows each outcome, a value out of range and a missed run apart', () => {
    expect(backups.points.map(outcomeOf)).toEqual(['Done', 'Problem', 'NotApplicable', 'Missed'])
    expect(outcomeOf(temperature.points[1]!)).toBe('Problem')
    expect(outcomeOf(point('o', '2026-03-02', { outcome: null, state: 'InProgress' }))).toBe('None')
  })

  it('tells each answer in words, with its comment and who', () => {
    expect(pointLabel(temperature, temperature.points[1]!)).toBe(
      'Tue, 3 Mar 2026, Morning: 27 °C, out of range (18 to 26 °C); “the air conditioning is off”; Anna Muster',
    )
    expect(pointLabel(temperature, temperature.points[2]!)).toBe(
      'Wed, 4 Mar 2026, Morning: not answered, the run was missed',
    )
    expect(pointLabel(backups, backups.points[2]!)).toBe(
      'Wed, 4 Mar 2026, Morning: not applicable; “holiday”; Anna Muster',
    )
    const label = { ...backups, kind: 'Text' as const }
    expect(pointLabel(label, point('t', '2026-03-02', { value: 'T-0042' }))).toBe(
      'Mon, 2 Mar 2026, Morning: “T-0042”; Anna Muster',
    )
  })

  it('sums it up', () => {
    expect(historySummary(temperature)).toBe('4 runs; 1 out of range; the last 23 °C')
    expect(historySummary(backups)).toBe('4 runs: 1 done, 1 a problem, 1 not applicable, 1 missed')
    expect(historySummary({ ...backups, points: [], total: 0 })).toBe('No answers in this range')
    expect(historySummary({ ...temperature, total: 250 })).toMatch(/^250 runs, the last 4 shown/)
  })
})
