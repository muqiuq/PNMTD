import type {
  ChecklistCalendar,
  ChecklistCalendarCell,
  ChecklistItemOutcome,
  ChecklistRunState,
  ChecklistRunTone,
} from '@/api/checklistInsights'

/**
 * The run calendar's and the item history's pure parts (docs/checklists-plan.md §8.2): the tones with their labels and glyphs (never
 * colour alone), local days as yyyy-MM-dd done in UTC so that no zone moves a day, the months of a range, and each run's sentence for
 * its accessible name. calendar.test.ts checks them without a browser.
 */

/** The tones in the legend's order: green, amber, red, grey, outlined. */
export const tones: readonly ChecklistRunTone[] = ['Done', 'Attention', 'Missed', 'Skipped', 'Open']

export const toneLabel: Record<ChecklistRunTone, string> = {
  Done: 'Done',
  Attention: 'Late or with problems',
  Missed: 'Missed',
  Skipped: 'Skipped',
  Open: 'Open or waiting',
}

/** A glyph beside the colour, so that a state reads in grey too. */
export const toneGlyph: Record<ChecklistRunTone, string> = {
  Done: '✓',
  Attention: '!',
  Missed: '✕',
  Skipped: '–',
  Open: '',
}

export const stateLabel: Record<ChecklistRunState, string> = {
  Waiting: 'waiting',
  Open: 'open',
  InProgress: 'in progress',
  Done: 'done',
  DoneWithProblems: 'done with problems',
  Missed: 'missed',
  Skipped: 'skipped',
  Cancelled: 'cancelled',
}

export const outcomeLabel: Record<ChecklistItemOutcome, string> = {
  Done: 'done',
  NotApplicable: 'not applicable',
  Problem: 'a problem',
}

// --- days ----------------------------------------------------------------------------------------------------------------

export interface Day {
  year: number
  month: number
  day: number
}

export function parseDay(iso: string): Day {
  const [year, month, day] = iso.slice(0, 10).split('-').map(Number)
  return { year: year!, month: month!, day: day! }
}

export function isoDay(year: number, month: number, day: number): string {
  const date = new Date(Date.UTC(year, month - 1, day))
  return date.toISOString().slice(0, 10)
}

export function daysInMonth(year: number, month: number): number {
  return new Date(Date.UTC(year, month, 0)).getUTCDate()
}

/** 0 for Sunday, as Date's. */
export function weekdayOf(iso: string): number {
  const { year, month, day } = parseDay(iso)
  return new Date(Date.UTC(year, month - 1, day)).getUTCDay()
}

export function addDays(iso: string, days: number): string {
  const { year, month, day } = parseDay(iso)
  return isoDay(year, month, day + days)
}

/** The months ending with `end`'s, `count` of them: the first's first day to the last's last. */
export function monthsEnding(end: string, count = 3): { from: string; to: string } {
  const { year, month } = parseDay(end)
  return { from: isoDay(year, month - count + 1, 1), to: isoDay(year, month, daysInMonth(year, month)) }
}

/** The month `months` before or after a day's, as its first day. */
export function shiftMonth(iso: string, months: number): string {
  const { year, month } = parseDay(iso)
  return isoDay(year, month + months, 1)
}

const dayFormat = new Intl.DateTimeFormat('en-GB', {
  weekday: 'short',
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'UTC',
})
const monthFormat = new Intl.DateTimeFormat('en-GB', { month: 'long', year: 'numeric', timeZone: 'UTC' })
const timeFormat = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' })

/** "Tue, 3 Mar 2026". */
export function dayLabel(iso: string): string {
  const { year, month, day } = parseDay(iso)
  return dayFormat.format(new Date(Date.UTC(year, month - 1, day)))
}

export function monthLabel(year: number, month: number): string {
  return monthFormat.format(new Date(Date.UTC(year, month - 1, 1)))
}

export function timeLabel(instant: string | null | undefined): string | null {
  if (!instant) return null
  const date = new Date(instant)
  return Number.isNaN(date.getTime()) ? null : timeFormat.format(date)
}

// --- the months --------------------------------------------------------------------------------------------------------------

export interface CalendarDay {
  day: number
  date: string
  weekend: boolean
  /** Within the range asked for: the days before or after it are drawn empty. */
  inRange: boolean
  today: boolean
}

export interface CalendarMonthRow {
  key: string
  name: string
  whenNeeded: boolean
  enabled: boolean
  /** The runs of each day, index 0 the 1st. */
  days: ChecklistCalendarCell[][]
}

export interface CalendarMonth {
  key: string
  label: string
  days: CalendarDay[]
  rows: CalendarMonthRow[]
}

/**
 * A month per row (§8.2), each with the calendar's rows: every assignment's in every month, so that a forgotten evening is seen at a
 * glance; the runs when needed only in the months that have some.
 */
export function calendarMonths(calendar: Pick<ChecklistCalendar, 'from' | 'to' | 'today' | 'rows'>): CalendarMonth[] {
  const from = parseDay(calendar.from)
  const to = parseDay(calendar.to)
  const months: CalendarMonth[] = []
  for (let index = 0; ; index++) {
    const first = parseDay(isoDay(from.year, from.month + index, 1))
    const [y, m] = [first.year, first.month]
    if (y > to.year || (y === to.year && m > to.month)) break
    const count = daysInMonth(y, m)
    const days = Array.from({ length: count }, (_, i) => {
      const date = isoDay(y, m, i + 1)
      const weekday = weekdayOf(date)
      return {
        day: i + 1,
        date,
        weekend: weekday === 0 || weekday === 6,
        inRange: date >= calendar.from && date <= calendar.to,
        today: date === calendar.today,
      }
    })
    const prefix = isoDay(y, m, 1).slice(0, 7)
    const rows = calendar.rows
      .map((row, r) => {
        const byDay: ChecklistCalendarCell[][] = days.map(() => [])
        for (const cell of row.cells) {
          if (cell.date.startsWith(prefix)) byDay[parseDay(cell.date).day - 1]!.push(cell)
        }
        return {
          key: row.assignmentId ?? `when-needed-${r}`,
          name: row.name,
          whenNeeded: row.whenNeeded,
          enabled: row.enabled,
          days: byDay,
        }
      })
      .filter((row) => !row.whenNeeded || row.days.some((d) => d.length > 0))
    months.push({ key: prefix, label: monthLabel(y, m), days, rows })
  }
  return months
}

/** "Morning, Tue, 3 Mar 2026: done, late, 1 problem; completed by Anna Muster at 08:45". */
export function cellLabel(row: string, cell: ChecklistCalendarCell): string {
  const parts = [stateLabel[cell.state]]
  if (cell.late) parts.push('late')
  if (cell.problems) parts.push(cell.problems === 1 ? '1 problem' : `${cell.problems} problems`)
  let text = `${row}, ${dayLabel(cell.date)}: ${parts.join(', ')}`
  const at = timeLabel(cell.completedAt)
  if (cell.completedByName) text += `; completed by ${cell.completedByName}${at ? ` at ${at}` : ''}`
  else if (cell.assigneeName && !cell.completedAt) text += `; for ${cell.assigneeName}`
  return text
}

/** What a calendar shows in all: "12 runs: 9 done, 2 late or with problems, 1 missed". */
export function calendarSummary(calendar: Pick<ChecklistCalendar, 'rows'>): string {
  const cells = calendar.rows.flatMap((r) => r.cells)
  if (!cells.length) return 'No runs'
  const counts = tones
    .map((t) => [t, cells.filter((c) => c.tone === t).length] as const)
    .filter(([, n]) => n > 0)
    .map(([t, n]) => `${n} ${toneLabel[t].toLowerCase()}`)
  return `${cells.length} run${cells.length === 1 ? '' : 's'}: ${counts.join(', ')}`
}
