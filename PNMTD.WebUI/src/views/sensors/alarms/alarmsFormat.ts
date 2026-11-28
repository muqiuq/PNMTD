import type { S } from '@/api/resources'

/** Words for a sensor's alarms (docs/fix-run1-plan.md §5.2, §5.6), servers' and routers' alike. */

export type Alarm = S['SensorAlarmItem']

/** An alarm's kind as people read it. */
export const alarmKindLabel = (kind: string) =>
  (
    ({
      'failed-logins': 'Failed logins',
      'critical-entry': 'Critical entry',
      'key-added': 'SSH key added',
      login: 'Login',
    }) as Record<string, string>
  )[kind] ?? kind

/** "1 alarm to acknowledge", "3 alarms to acknowledge" (§4.3's status-strip tag). */
export const toAcknowledgeText = (count: number) => `${count} ${count === 1 ? 'alarm' : 'alarms'} to acknowledge`

/** The tag's colour: red while a failure is open, amber for warnings only. */
export const openSeverity = (open: readonly Alarm[]): 'danger' | 'warn' =>
  open.some((a) => a.level === 'Failure') ? 'danger' : 'warn'

/** "3×" for a repeat, nothing for one. */
export const countText = (count: number) => (count > 1 ? `${count}×` : '')

/** How an ended alarm ended: "acknowledged by Anna Muster (amuster)", or its condition switched off. */
export const endedText = (a: Alarm) =>
  a.endedBy === 'acknowledged'
    ? `acknowledged by ${a.acknowledgedByName ?? 'someone'}`
    : a.endedBy === 'setting-off'
      ? 'its condition was switched off'
      : 'ended'

/** The dialog's question (§4.3): one alarm, or every open one. */
export const acknowledgeQuestion = (count: number) =>
  count === 1 ? 'Acknowledge this alarm?' : `Acknowledge all ${count} open alarms?`
