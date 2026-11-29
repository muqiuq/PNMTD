import { describe, expect, it } from 'vitest'
import {
  addDays,
  calendarMonths,
  calendarSummary,
  cellLabel,
  dayLabel,
  daysInMonth,
  monthsEnding,
  shiftMonth,
  toneGlyph,
  tones,
  weekdayOf,
} from './calendar'
import { calendar, cell } from './testData'

/** docs/checklists-plan.md §8.2: the months of a range, a line per assignment in each, the runs when needed only where they are. */
describe('the run calendar', () => {
  it('counts days without a zone moving them', () => {
    expect(daysInMonth(2026, 2)).toBe(28)
    expect(daysInMonth(2028, 2)).toBe(29)
    expect(weekdayOf('2026-03-01')).toBe(0)
    expect(addDays('2026-02-28', 1)).toBe('2026-03-01')
    expect(monthsEnding('2026-03-15')).toEqual({ from: '2026-01-01', to: '2026-03-31' })
    expect(shiftMonth('2026-01-31', -3)).toBe('2025-10-01')
    expect(dayLabel('2026-03-03')).toBe('Tue, 3 Mar 2026')
  })

  it('has a month per row, every assignment in each, and the runs when needed only where they are', () => {
    const months = calendarMonths(calendar)
    expect(months.map((m) => [m.key, m.label, m.days.length])).toEqual([
      ['2026-02', 'February 2026', 28],
      ['2026-03', 'March 2026', 31],
    ])
    expect(months[0]!.rows.map((r) => r.name)).toEqual(['Morning', 'Evening'])
    expect(months[1]!.rows.map((r) => r.name)).toEqual(['Morning', 'Evening', 'When needed'])
    const morning = months[1]!.rows[0]!
    expect(morning.days[1]!.map((c) => c.tone)).toEqual(['Missed'])
    expect(morning.days[2]!.map((c) => c.tone)).toEqual(['Attention'])
    expect(months[0]!.rows[0]!.days[26]!.map((c) => c.tone)).toEqual(['Done'])
    expect(months[1]!.days[3]!.today).toBe(true)
    expect(months[1]!.days[0]!.weekend).toBe(true)
    expect(months[1]!.days.every((d) => d.inRange)).toBe(true)
  })

  it('draws the days of a month outside the range as outside', () => {
    const months = calendarMonths({ ...calendar, from: '2026-03-10', to: '2026-03-20' })
    expect(months).toHaveLength(1)
    expect(months[0]!.days.filter((d) => d.inRange).map((d) => d.day)).toEqual([
      10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
    ])
  })

  it('names each run in words, and the calendar in all', () => {
    expect(
      cellLabel(
        'Morning',
        cell('2026-03-03', 'Attention', { problems: 2, late: true, completedByName: 'Anna Muster' }),
      ),
    ).toMatch(/^Morning, Tue, 3 Mar 2026: done with problems, late, 2 problems; completed by Anna Muster/)
    expect(cellLabel('Evening', cell('2026-03-02', 'Open', { assigneeName: 'Ben Keller' }))).toBe(
      'Evening, Mon, 2 Mar 2026: waiting; for Ben Keller',
    )
    expect(calendarSummary(calendar)).toBe('5 runs: 2 done, 1 late or with problems, 1 missed, 1 open or waiting')
    expect(calendarSummary({ rows: [] })).toBe('No runs')
    expect(tones.filter((t) => !toneGlyph[t])).toEqual(['Open'])
  })
})
