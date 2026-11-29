import type {
  LogicActionKind,
  LogicCodeKind,
  LogicConditionKind,
  LogicIfNobody,
  LogicNotified,
  LogicPushoverPriority,
  LogicRunState,
  LogicSensorState,
  LogicStepOutcome,
  LogicTimeWhen,
  LogicWhoKind,
} from '@/api/logic'

/** The words of the page (docs/logic-plan.md §4, §7.2, §8): one place, so the list, the editor and the runs say the same. */

export const actionLabels: Record<LogicActionKind, string> = {
  BoardMessage: 'Board message',
  LoungeMessage: 'Lounge message',
  Pushover: 'Pushover',
  Email: 'E-mail',
  Address: 'Notification address',
  SensorEvent: 'Event on a sensor',
  Acknowledge: 'Acknowledge',
  ChecklistRun: 'Checklist run',
  RedmineTicket: 'Redmine ticket',
  LoungeLine: 'A line in the lounge',
}

export const actionIcons: Record<LogicActionKind, string> = {
  BoardMessage: 'pi pi-objects-column',
  LoungeMessage: 'pi pi-comments',
  Pushover: 'pi pi-mobile',
  Email: 'pi pi-envelope',
  Address: 'pi pi-send',
  SensorEvent: 'pi pi-wave-pulse',
  Acknowledge: 'pi pi-check-circle',
  ChecklistRun: 'pi pi-check-square',
  RedmineTicket: 'pi pi-ticket',
  LoungeLine: 'pi pi-reply',
}

/** What each action needs of the person who saves the logic (§4.3, §9.1). */
export const actionRights: Record<LogicActionKind, string> = {
  BoardMessage: 'Boards: Message',
  LoungeMessage: 'Lounge: Use',
  Pushover: 'Logic: Edit',
  Email: 'Logic: Edit',
  Address: 'Logic: Edit',
  SensorEvent: 'Monitoring: Edit',
  Acknowledge: 'Monitoring: Acknowledge',
  ChecklistRun: 'Checklists: Edit',
  RedmineTicket: 'Redmine: Manage',
  LoungeLine: 'Lounge: Use',
}

export const conditionLabels: Record<LogicConditionKind, string> = {
  Time: 'Time',
  Sensor: 'Another sensor',
  HowOften: 'How often',
  HowMany: 'How many at once',
}

export const codeKindLabels: Record<LogicCodeKind, string> = {
  Any: 'any code',
  Ok: 'OK',
  Warning: 'a warning',
  Failure: 'a failure',
  NotOk: 'not OK (warning or failure)',
}

export const notifiedLabels: Record<LogicNotified, string> = {
  Any: 'Whatever they did',
  NobodyReached: 'Only if none reached anybody',
  SomebodyReached: 'Only if one reached somebody',
}

export const timeLabels: Record<LogicTimeWhen, string> = {
  WorkingHours: 'In working hours',
  OutsideWorkingHours: 'Outside working hours',
  WorkingDay: 'On a working day',
  ClosedDay: 'On a closed day',
  Window: 'On these weekdays, from–to',
}

export const sensorStateLabels: Record<LogicSensorState, string> = {
  Ok: 'OK',
  Warning: 'Warning',
  Failure: 'Failure',
  NotOk: 'Not OK',
}

export const whoLabels: Record<LogicWhoKind, string> = {
  DayResponsible: "The day's responsible",
  Responsibility: 'A responsibility',
  Person: 'A person',
  Group: 'A group',
  Same: 'The same people',
}

export const ifNobodyLabels: Record<LogicIfNobody, string> = {
  Warn: 'Warn (the Logic sensor turns 939)',
  Fail: 'Fail (the Logic sensor turns 439)',
  Nothing: 'Nothing',
}

export const priorityLabels: Record<LogicPushoverPriority, string> = {
  ByImportance: "By the sensor's importance",
  Low: 'Low',
  Normal: 'Normal',
  High: 'High',
  Emergency: 'Emergency (repeats until acknowledged)',
}

export const runStates: LogicRunState[] = [
  'Waiting',
  'Open',
  'Done',
  'Ended',
  'EndedBeforeWait',
  'Nobody',
  'Failed',
  'NotMet',
  'Cooldown',
  'Throttled',
  'TooOld',
  'Loop',
  'TooDeep',
]

export const runStateLabels: Record<LogicRunState, string> = {
  Waiting: 'Waiting',
  Open: 'Open',
  Done: 'Done',
  Ended: 'Ended',
  EndedBeforeWait: 'Ended before the wait',
  Nobody: 'Nobody',
  Failed: 'Failed',
  NotMet: 'Not met',
  Cooldown: 'Cooldown',
  Throttled: 'Throttled',
  TooOld: 'Too old',
  Loop: 'Loop',
  TooDeep: 'Too deep',
}

export function runStateSeverity(state: LogicRunState): 'success' | 'info' | 'warn' | 'danger' | 'secondary' {
  switch (state) {
    case 'Done':
    case 'Ended':
      return 'success'
    case 'Waiting':
    case 'Open':
      return 'info'
    case 'Nobody':
    case 'Throttled':
    case 'TooOld':
    case 'Loop':
    case 'TooDeep':
      return 'warn'
    case 'Failed':
      return 'danger'
    default:
      return 'secondary'
  }
}

/** Waiting or open: the run can still be ended by hand (§8.4). */
export const isOpen = (state: LogicRunState) => state === 'Waiting' || state === 'Open'

export const outcomeIcons: Record<LogicStepOutcome, string> = {
  Done: 'pi pi-check-circle',
  Nobody: 'pi pi-user-minus',
  Failed: 'pi pi-times-circle',
  Skipped: 'pi pi-minus-circle',
}

export const outcomeLabels: Record<LogicStepOutcome, string> = {
  Done: 'done',
  Nobody: 'nobody',
  Failed: 'failed',
  Skipped: 'skipped',
}

/** "45 min", "2 h", "1 h 30 min", "14 days": minutes as the editor shows them. */
export function minutesText(minutes: number): string {
  if (minutes < 60) return `${minutes} min`
  if (minutes >= 2880 && minutes % 1440 === 0) return `${minutes / 1440} days`
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  return m ? `${h} h ${m} min` : `${h} h`
}
