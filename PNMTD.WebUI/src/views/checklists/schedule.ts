import type {
  ChecklistAlertLevel,
  ChecklistAssignee,
  ChecklistAssignment,
  ChecklistDayRun,
  ChecklistPlanMark,
  ChecklistRunState,
  ChecklistSchedule,
  ChecklistScheduleKind,
  DayOfWeek,
} from '@/api/checklistSchedule'

/**
 * The words and helpers of checklists' assignments and days (docs/checklists-plan.md §6.2, §8): a schedule in words, as the server's
 * ChecklistTimes.Text writes it; the states' labels and tones; a run's deadline in words; the dashboard's line; the plan's marks.
 */

/** Monday first, as the plan's weeks. */
export const week: DayOfWeek[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

export const workdays: DayOfWeek[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday']

const short = (d: DayOfWeek) => d.slice(0, 3)

/** "Mon–Fri", "Mon, Wed, Fri", "every day": three days or more in a row as a range. */
export function weekdaysText(days: readonly DayOfWeek[]): string {
  const set = new Set(days)
  if (set.size === 7) return 'every day'
  const ordered = week.map((d, i) => (set.has(d) ? i : -1)).filter((i) => i >= 0)
  const parts: string[] = []
  for (let i = 0; i < ordered.length;) {
    let j = i
    while (j + 1 < ordered.length && ordered[j + 1] === ordered[j]! + 1) j++
    if (j - i >= 2) parts.push(`${short(week[ordered[i]!]!)}–${short(week[ordered[j]!]!)}`)
    else for (let k = i; k <= j; k++) parts.push(short(week[ordered[k]!]!))
    i = j + 1
  }
  return parts.join(', ')
}

function ordinal(n: number): string {
  if (n === 1 || n === 21) return `${n}st`
  if (n === 2 || n === 22) return `${n}nd`
  if (n === 3 || n === 23) return `${n}rd`
  return `${n}th`
}

/** The schedule in words (§6.2), as the server writes it. */
export function scheduleText(s: ChecklistSchedule): string {
  switch (s.kind) {
    case 'WorkdayStart':
      return s.offsetMinutes > 0
        ? `${s.offsetMinutes} min after the start of the working day`
        : 'Start of the working day'
    case 'WorkdayEnd':
      return s.offsetMinutes > 0 ? `${s.offsetMinutes} min before the end of the working day` : 'End of the working day'
    case 'AtTime':
      return `${s.time} on ${weekdaysText(s.weekdays ?? [])}`
    case 'Weekly':
      return `${s.weekdays?.[0] ?? '?'}s at ${s.time}`
    case 'Monthly':
      if (s.dayOfMonth === -1) return `The last day of the month at ${s.time}`
      if (s.dayOfMonth === 0) return `The first working day of the month at ${s.time}`
      return `The ${ordinal(s.dayOfMonth ?? 1)} of the month at ${s.time}`
    default:
      return 'When needed'
  }
}

/** A new schedule of a kind, with the plan's defaults: the evening an hour before the end, a time at 09:00 on workdays. */
export function defaultSchedule(kind: ChecklistScheduleKind): ChecklistSchedule {
  switch (kind) {
    case 'WorkdayEnd':
      return { kind, offsetMinutes: 60 }
    case 'AtTime':
      return { kind, offsetMinutes: 0, time: '09:00', weekdays: [...workdays] }
    case 'Weekly':
      return { kind, offsetMinutes: 0, time: '10:00', weekdays: ['Monday'] }
    case 'Monthly':
      return { kind, offsetMinutes: 0, time: '09:00', dayOfMonth: 0 }
    default:
      return { kind, offsetMinutes: 0 }
  }
}

export const scheduleKinds: { label: string; value: ChecklistScheduleKind }[] = [
  { label: 'Start of the working day', value: 'WorkdayStart' },
  { label: 'End of the working day', value: 'WorkdayEnd' },
  { label: 'At a time', value: 'AtTime' },
  { label: 'Weekly', value: 'Weekly' },
  { label: 'Monthly', value: 'Monthly' },
  { label: 'When needed', value: 'WhenNeeded' },
]

export const assigneeKinds: { label: string; value: ChecklistAssignee }[] = [
  { label: "The day's responsible", value: 'DayResponsible' },
  { label: 'A responsibility', value: 'Responsibility' },
  { label: 'A person', value: 'Person' },
  { label: 'A group', value: 'Group' },
  { label: 'Anyone with Checklists: Run', value: 'Anyone' },
]

export const alertLevels: { label: string; value: ChecklistAlertLevel }[] = [
  { label: 'Off', value: 'Off' },
  { label: 'Warning', value: 'Warning' },
  { label: 'Failure', value: 'Failure' },
]

const stateLabels: Record<ChecklistRunState, string> = {
  Waiting: 'Waiting',
  Open: 'Open',
  InProgress: 'In progress',
  Done: 'Done',
  DoneWithProblems: 'Done with problems',
  Missed: 'Missed',
  Skipped: 'Skipped',
  Cancelled: 'Cancelled',
}

/** A run's state for people (§5.3): "completed late" for one done after its deadline. */
export function stateLabel(state: ChecklistRunState, late = false): string {
  if (late && (state === 'Done' || state === 'DoneWithProblems')) {
    return state === 'Done' ? 'Completed late' : 'Late, with problems'
  }
  return stateLabels[state]
}

export type Tone = 'success' | 'warn' | 'danger' | 'info' | 'secondary'

/** The tag's tone: green done, amber late or with problems, red missed, blue open, grey the rest (§8.2's calendar). */
export function stateTone(state: ChecklistRunState, late = false): Tone {
  switch (state) {
    case 'Done':
      return late ? 'warn' : 'success'
    case 'DoneWithProblems':
      return 'warn'
    case 'Missed':
      return 'danger'
    case 'Open':
    case 'InProgress':
      return 'info'
    default:
      return 'secondary'
  }
}

const hhmm = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })

/** A time of day, in the browser's zone as every time is (format.ts). */
export const clock = (iso: string | null | undefined) => (iso ? hhmm.format(new Date(iso)) : '–')

/** When a run is due in words (§8.1): "opens at 16:00", "due at 09:00", "overdue since 09:00", "done at 08:42". */
export function dueText(
  run: Pick<ChecklistDayRun, 'state' | 'opensAt' | 'dueAt' | 'completedAt' | 'late'>,
  now: number = Date.now(),
): string {
  switch (run.state) {
    case 'Waiting':
      return `opens at ${clock(run.opensAt)}`
    case 'Open':
    case 'InProgress':
      return run.dueAt && Date.parse(run.dueAt) <= now
        ? `overdue since ${clock(run.dueAt)}`
        : `due at ${clock(run.dueAt)}`
    case 'Done':
    case 'DoneWithProblems':
      return `${run.late ? 'completed late' : 'done'} at ${clock(run.completedAt)}`
    case 'Missed':
      return `missed, was due at ${clock(run.dueAt)}`
    default:
      return stateLabels[run.state].toLowerCase()
  }
}

/** The dashboard's line for the assignee (§8.4): "Your morning check is due at 09:00". */
export function todayLine(
  run: Pick<ChecklistDayRun, 'checklistName' | 'state' | 'opensAt' | 'dueAt' | 'completedAt' | 'late'>,
  now = Date.now(),
) {
  const name = run.checklistName.charAt(0).toLowerCase() + run.checklistName.slice(1)
  return `Your ${name} is ${dueText(run, now)}`
}

/** A run that is still to fill: open or in progress (§8.4's line), or missed but still completable (§5.2). */
export const toFill = (state: ChecklistRunState) => state === 'Open' || state === 'InProgress' || state === 'Missed'

/** "60 min", or what none means. */
export const minutesText = (minutes: number | null | undefined, none: string) => (minutes ? `${minutes} min` : none)

/** Who an assignment's runs go to, in words (§6.1). */
export function assigneeText(a: Pick<ChecklistAssignment, 'assignee' | 'standIn'>): string {
  const who =
    a.assignee.kind === 'DayResponsible'
      ? "The day's responsible"
      : a.assignee.kind === 'Anyone'
        ? 'Anyone with Checklists: Run'
        : a.assignee.kind === 'Responsibility'
          ? `Responsibility ${a.assignee.name ?? '?'}`
          : a.assignee.kind === 'Group'
            ? `Group ${a.assignee.name ?? '?'}`
            : (a.assignee.name ?? 'A removed user')
  return a.standIn?.name ? `${who}, stand-in ${a.standIn.name}` : who
}

/** A day mark's kind on the availability plan (§8.3): done, late, problems, missed, open. */
export function markKind(
  m: Pick<ChecklistPlanMark, 'state' | 'late' | 'problems'>,
): 'done' | 'late' | 'problems' | 'missed' | 'open' | 'other' {
  if (m.state === 'Missed') return 'missed'
  if (m.problems || m.state === 'DoneWithProblems') return 'problems'
  if (m.state === 'Done') return m.late ? 'late' : 'done'
  if (m.state === 'Open' || m.state === 'InProgress') return 'open'
  return 'other'
}

export const markIcon: Record<ReturnType<typeof markKind>, string> = {
  done: 'pi pi-check-circle',
  late: 'pi pi-clock',
  problems: 'pi pi-exclamation-triangle',
  missed: 'pi pi-times-circle',
  open: 'pi pi-circle',
  other: 'pi pi-minus-circle',
}

/** The local date as the API writes days: 2026-12-01. */
export function isoDay(date: Date): string {
  const p = (n: number) => String(n).padStart(2, '0')
  return `${date.getFullYear()}-${p(date.getMonth() + 1)}-${p(date.getDate())}`
}

/** A day the API wrote (2026-12-01), as a local date at noon: no zone moves it to another day. */
export const dayOf = (iso: string) => new Date(`${iso.slice(0, 10)}T12:00:00`)

export const addDays = (iso: string, days: number) => {
  const d = dayOf(iso)
  d.setDate(d.getDate() + days)
  return isoDay(d)
}
