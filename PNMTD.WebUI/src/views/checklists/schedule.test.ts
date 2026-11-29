import { describe, expect, it } from 'vitest'
import {
  addDays,
  assigneeText,
  defaultSchedule,
  dueText,
  markKind,
  scheduleText,
  stateLabel,
  stateTone,
  todayLine,
  weekdaysText,
} from './schedule'

/** The schedules in words (docs/checklists-plan.md §6.2), as the server's ChecklistTimes.Text, and the days' helpers (§8). */
describe('checklists: schedules and days', () => {
  it('writes the weekdays with ranges of three or more', () => {
    expect(weekdaysText(['Friday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday'])).toBe('Mon–Fri')
    expect(weekdaysText(['Monday', 'Wednesday', 'Friday'])).toBe('Mon, Wed, Fri')
    expect(weekdaysText(['Monday', 'Tuesday', 'Saturday', 'Sunday'])).toBe('Mon, Tue, Sat, Sun')
    expect(weekdaysText(['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'])).toBe(
      'every day',
    )
  })

  it('writes every schedule as the server does', () => {
    expect(scheduleText({ kind: 'WorkdayStart', offsetMinutes: 0 })).toBe('Start of the working day')
    expect(scheduleText({ kind: 'WorkdayStart', offsetMinutes: 30 })).toBe('30 min after the start of the working day')
    expect(scheduleText({ kind: 'WorkdayEnd', offsetMinutes: 60 })).toBe('60 min before the end of the working day')
    expect(scheduleText({ kind: 'WorkdayEnd', offsetMinutes: 0 })).toBe('End of the working day')
    expect(scheduleText(defaultSchedule('AtTime'))).toBe('09:00 on Mon–Fri')
    expect(scheduleText(defaultSchedule('Weekly'))).toBe('Mondays at 10:00')
    expect(scheduleText(defaultSchedule('Monthly'))).toBe('The first working day of the month at 09:00')
    expect(scheduleText({ kind: 'Monthly', offsetMinutes: 0, time: '09:00', dayOfMonth: -1 })).toBe(
      'The last day of the month at 09:00',
    )
    expect(scheduleText({ kind: 'Monthly', offsetMinutes: 0, time: '09:00', dayOfMonth: 22 })).toBe(
      'The 22nd of the month at 09:00',
    )
    expect(scheduleText({ kind: 'Monthly', offsetMinutes: 0, time: '09:00', dayOfMonth: 3 })).toBe(
      'The 3rd of the month at 09:00',
    )
    expect(scheduleText({ kind: 'WhenNeeded', offsetMinutes: 0 })).toBe('When needed')
    expect(defaultSchedule('WorkdayEnd').offsetMinutes).toBe(60)
  })

  it('names the states and their tones, completed late among them', () => {
    expect(stateLabel('DoneWithProblems')).toBe('Done with problems')
    expect(stateLabel('Done', true)).toBe('Completed late')
    expect(stateTone('Done')).toBe('success')
    expect(stateTone('Done', true)).toBe('warn')
    expect(stateTone('Missed')).toBe('danger')
    expect(stateTone('Open')).toBe('info')
    expect(stateTone('Skipped')).toBe('secondary')
  })

  it("says when a run is due, and the dashboard's line", () => {
    const due = '2026-12-01T09:00:00Z'
    const before = Date.parse('2026-12-01T08:30:00Z')
    const after = Date.parse('2026-12-01T09:30:00Z')
    const run = { state: 'Open' as const, opensAt: '2026-12-01T08:00:00Z', dueAt: due, completedAt: null, late: false }
    expect(dueText(run, before)).toMatch(/^due at \d\d:\d\d$/)
    expect(dueText(run, after)).toMatch(/^overdue since \d\d:\d\d$/)
    expect(dueText({ ...run, state: 'Waiting' }, before)).toMatch(/^opens at /)
    expect(dueText({ ...run, state: 'Done', late: true, completedAt: '2026-12-01T09:30:00Z' }, after)).toMatch(
      /^completed late at /,
    )
    expect(todayLine({ ...run, checklistName: 'Morning check' }, before)).toMatch(
      /^Your morning check is due at \d\d:\d\d$/,
    )
  })

  it('names who an assignment is for, and the plan marks', () => {
    expect(assigneeText({ assignee: { kind: 'DayResponsible', id: null, name: null }, standIn: null })).toBe(
      "The day's responsible",
    )
    expect(
      assigneeText({
        assignee: { kind: 'Group', id: 'g', name: 'Network' },
        standIn: { userId: 'u', groupId: null, name: 'Finn' },
      }),
    ).toBe('Group Network, stand-in Finn')
    expect(markKind({ state: 'Done', late: false, problems: false })).toBe('done')
    expect(markKind({ state: 'Done', late: true, problems: false })).toBe('late')
    expect(markKind({ state: 'DoneWithProblems', late: false, problems: true })).toBe('problems')
    expect(markKind({ state: 'Missed', late: false, problems: false })).toBe('missed')
    expect(markKind({ state: 'InProgress', late: false, problems: false })).toBe('open')
    expect(addDays('2026-03-28', 2)).toBe('2026-03-30')
    expect(addDays('2026-01-01', -1)).toBe('2025-12-31')
  })
})
