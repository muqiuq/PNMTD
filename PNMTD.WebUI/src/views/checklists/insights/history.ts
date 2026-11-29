import type { ChecklistItemHistory, ChecklistItemPoint } from '@/api/checklistInsights'
import { dayLabel, outcomeLabel, stateLabel } from './calendar'

/**
 * An item's history drawn (docs/checklists-plan.md §8.2): a Value item as a line over its runs with its expected range as a band, a
 * Check or Text item as a row of outcomes. The geometry and the sentences are here, pure, so that history.test.ts checks them; the
 * component only draws.
 */

const numbers = new Intl.NumberFormat('en-GB', { maximumFractionDigits: 2 })

export const formatNumber = (n: number) => numbers.format(n)

/** "18 to 26 °C", "at least 18 °C", "at most 26 °C"; null without a range. */
export function rangeText(
  min: number | null | undefined,
  max: number | null | undefined,
  unit?: string | null,
): string | null {
  const u = unit ? ` ${unit}` : ''
  if (min != null && max != null) return `${formatNumber(min)} to ${formatNumber(max)}${u}`
  if (min != null) return `at least ${formatNumber(min)}${u}`
  if (max != null) return `at most ${formatNumber(max)}${u}`
  return null
}

/** How an answer shows: its outcome, or none (a missed run's none in red). */
export type OutcomeKey = 'Done' | 'Problem' | 'NotApplicable' | 'None' | 'Missed'

export function outcomeOf(point: Pick<ChecklistItemPoint, 'outcome' | 'state' | 'outOfRange'>): OutcomeKey {
  if (point.outcome === 'Problem' || point.outOfRange) return 'Problem'
  if (point.outcome) return point.outcome
  return point.state === 'Missed' ? 'Missed' : 'None'
}

export const outcomeGlyph: Record<OutcomeKey, string> = {
  Done: '✓',
  Problem: '!',
  NotApplicable: '–',
  None: '',
  Missed: '✕',
}

export const outcomeKeyLabel: Record<OutcomeKey, string> = {
  Done: 'Done',
  Problem: 'A problem',
  NotApplicable: 'Not applicable',
  None: 'Not answered',
  Missed: 'Missed',
}

/** The outcomes in the legend's order. */
export const outcomeKeys: readonly OutcomeKey[] = ['Done', 'Problem', 'NotApplicable', 'None', 'Missed']

/** "Tue, 3 Mar 2026, Morning: 27 °C, out of range (18 to 26 °C); “the air conditioning is off”, Anna Muster". */
export function pointLabel(item: Pick<ChecklistItemHistory, 'kind' | 'unit'>, point: ChecklistItemPoint): string {
  const when = [point.date ? dayLabel(point.date) : null, point.assignment].filter(Boolean).join(', ')
  let what: string
  if (item.kind === 'Value' && point.number != null) {
    what = `${formatNumber(point.number)}${item.unit ? ` ${item.unit}` : ''}`
    if (point.outOfRange) what += `, out of range (${rangeText(point.min, point.max, item.unit)})`
    if (point.outcome === 'NotApplicable') what = 'not applicable'
  } else if (item.kind === 'Text' && point.value && point.outcome !== 'NotApplicable') {
    what = `“${point.value}”${point.outcome === 'Problem' ? ', a problem' : ''}`
  } else if (point.outcome) {
    what = outcomeLabel[point.outcome]
  } else {
    what =
      point.state === 'Missed'
        ? 'not answered, the run was missed'
        : `not answered (the run is ${stateLabel[point.state]})`
  }
  const parts = [`${when}: ${what}`]
  if (point.comment) parts.push(`“${point.comment}”`)
  if (point.byName) parts.push(point.byName)
  return parts.join('; ')
}

// --- the line -------------------------------------------------------------------------------------------------------------

export interface ChartBox {
  width: number
  height: number
  left: number
  right: number
  top: number
  bottom: number
}

export interface LineMark {
  index: number
  x: number
  y: number
  value: number
  outOfRange: boolean
}

export interface LineChart {
  marks: LineMark[]
  /** The line, broken where a run has no number. */
  path: string
  /** The expected range as a band, or one edge of it; null without a range. */
  band: { y1: number; y2: number } | null
  edges: { y: number; label: string }[]
  /** Where each run sits, numbered or not: its hit area's centre. */
  slots: { x: number; width: number }[]
  domain: { low: number; high: number }
  y: (value: number) => number
}

/**
 * The line of a Value item (§8.2): the runs evenly along the axis, each with its number where it has one; the scale holds the values and
 * the expected range, a little beyond both, so that the band and an outlier both show.
 */
export function lineChart(
  points: readonly ChecklistItemPoint[],
  min: number | null | undefined,
  max: number | null | undefined,
  box: ChartBox,
): LineChart {
  const values = points.map((p) => p.number).filter((n): n is number => n != null)
  const known = [...values, ...(min != null ? [min] : []), ...(max != null ? [max] : [])]
  let low = known.length ? Math.min(...known) : 0
  let high = known.length ? Math.max(...known) : 1
  if (high - low < 1e-9) {
    low -= 1
    high += 1
  }
  const pad = (high - low) * 0.12
  low -= pad
  high += pad
  const plotTop = box.top
  const plotBottom = box.height - box.bottom
  const y = (value: number) => round(plotBottom - ((value - low) / (high - low)) * (plotBottom - plotTop))
  const inner = box.width - box.left - box.right
  const slot = points.length ? inner / points.length : inner
  const slots = points.map((_, i) => ({ x: round(box.left + slot * i + slot / 2), width: round(slot) }))
  const marks = points.flatMap((p, i) =>
    p.number == null ? [] : [{ index: i, x: slots[i]!.x, y: y(p.number), value: p.number, outOfRange: p.outOfRange }],
  )
  let path = ''
  let previous = -2
  for (const mark of marks) {
    path += `${mark.index === previous + 1 ? 'L' : 'M'}${mark.x},${mark.y}`
    previous = mark.index
  }
  const band = min != null || max != null ? { y1: y(max ?? high), y2: y(min ?? low) } : null
  const edges = [
    ...(max != null ? [{ y: y(max), label: formatNumber(max) }] : []),
    ...(min != null ? [{ y: y(min), label: formatNumber(min) }] : []),
  ]
  return { marks, path, band, edges, slots, domain: { low, high }, y }
}

function round(value: number): number {
  return Math.round(value * 100) / 100
}

/** "3 runs, 1 out of range; the last 23 °C". */
export function historySummary(item: Pick<ChecklistItemHistory, 'kind' | 'unit' | 'points' | 'total'>): string {
  const points = item.points
  if (!points.length) return 'No answers in this range'
  const runs = `${item.total} run${item.total === 1 ? '' : 's'}${item.total > points.length ? `, the last ${points.length} shown` : ''}`
  if (item.kind === 'Value') {
    const out = points.filter((p) => p.outOfRange).length
    const last = [...points].reverse().find((p) => p.number != null)
    return [
      runs,
      out ? `${out} out of range` : null,
      last ? `the last ${formatNumber(last.number!)}${item.unit ? ` ${item.unit}` : ''}` : null,
    ]
      .filter(Boolean)
      .join('; ')
  }
  const counts = outcomeKeys
    .map((k) => [k, points.filter((p) => outcomeOf(p) === k).length] as const)
    .filter(([, n]) => n > 0)
    .map(([k, n]) => `${n} ${outcomeKeyLabel[k].toLowerCase()}`)
  return `${runs}: ${counts.join(', ')}`
}
