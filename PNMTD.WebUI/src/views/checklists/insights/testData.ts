import type {
  ChecklistCalendar,
  ChecklistCalendarCell,
  ChecklistItemHistory,
  ChecklistItemPoint,
} from '@/api/checklistInsights'

/** A calendar and item histories for the insights' tests (docs/checklists-plan.md §8.2), as the server sends them. */

export function cell(
  date: string,
  tone: ChecklistCalendarCell['tone'],
  more: Partial<ChecklistCalendarCell> = {},
): ChecklistCalendarCell {
  return {
    runId: `run-${date}-${tone}`,
    date,
    occurrenceKey: date,
    state:
      tone === 'Done'
        ? 'Done'
        : tone === 'Missed'
          ? 'Missed'
          : tone === 'Skipped'
            ? 'Skipped'
            : tone === 'Open'
              ? 'Waiting'
              : 'DoneWithProblems',
    tone,
    late: false,
    problems: 0,
    dueAt: null,
    completedAt: null,
    completedByName: null,
    assigneeName: null,
    ...more,
  }
}

export const calendar: ChecklistCalendar = {
  checklistId: 'c1',
  name: 'Morning check',
  from: '2026-02-01',
  to: '2026-03-31',
  today: '2026-03-04',
  rows: [
    {
      assignmentId: 'a1',
      name: 'Morning',
      whenNeeded: false,
      enabled: true,
      cells: [
        cell('2026-02-27', 'Done'),
        cell('2026-03-02', 'Missed'),
        cell('2026-03-03', 'Attention', { problems: 2 }),
      ],
    },
    { assignmentId: 'a2', name: 'Evening', whenNeeded: false, enabled: true, cells: [cell('2026-03-02', 'Open')] },
    {
      assignmentId: null,
      name: 'When needed',
      whenNeeded: true,
      enabled: true,
      cells: [cell('2026-03-03', 'Done', { runId: 'r-needed' })],
    },
  ],
}

export function point(runId: string, date: string, more: Partial<ChecklistItemPoint> = {}): ChecklistItemPoint {
  return {
    runId,
    at: `${date}T07:30:00Z`,
    date,
    assignment: 'Morning',
    revision: 1,
    state: 'Done',
    tone: 'Done',
    outcome: 'Done',
    value: null,
    number: null,
    outOfRange: false,
    comment: null,
    byName: 'Anna Muster',
    text: 'Server room temperature',
    min: 18,
    max: 26,
    ...more,
  }
}

export const temperature: ChecklistItemHistory = {
  key: 'i1',
  section: 'Server room',
  text: 'Server room temperature',
  kind: 'Value',
  unit: '°C',
  min: 18,
  max: 26,
  removed: false,
  total: 4,
  points: [
    point('r1', '2026-03-02', { value: '21.5', number: 21.5 }),
    point('r2', '2026-03-03', {
      value: '27',
      number: 27,
      outOfRange: true,
      outcome: 'Problem',
      comment: 'the air conditioning is off',
    }),
    point('r3', '2026-03-04', { state: 'Missed', tone: 'Missed', outcome: null, byName: null }),
    point('r4', '2026-03-05', { value: '23', number: 23 }),
  ],
}

export const backups: ChecklistItemHistory = {
  key: 'i2',
  section: 'Server room',
  text: 'Backups succeeded',
  kind: 'Check',
  unit: null,
  min: null,
  max: null,
  removed: true,
  total: 4,
  points: [
    point('b1', '2026-03-02', { min: null, max: null }),
    point('b2', '2026-03-03', { outcome: 'Problem', comment: 'the NAS job failed', min: null, max: null }),
    point('b3', '2026-03-04', { outcome: 'NotApplicable', comment: 'holiday', min: null, max: null }),
    point('b4', '2026-03-05', { state: 'Missed', tone: 'Missed', outcome: null, byName: null, min: null, max: null }),
  ],
}
