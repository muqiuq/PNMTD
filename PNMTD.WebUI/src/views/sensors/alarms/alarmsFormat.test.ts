import { describe, expect, it } from 'vitest'
import type { Alarm } from './alarmsFormat'
import {
  acknowledgeQuestion,
  alarmKindLabel,
  countText,
  endedText,
  openSeverity,
  toAcknowledgeText,
} from './alarmsFormat'

const alarm = (over: Partial<Alarm> = {}): Alarm => ({
  id: '1',
  kind: 'failed-logins',
  level: 'Warning',
  code: 954,
  message: 'Failed logins from 203.0.113.9: at least 10 in 10 min (users: root)',
  raisedAt: '2026-11-28T10:00:00Z',
  lastSeenAt: '2026-11-28T10:05:00Z',
  count: 1,
  endedAt: null,
  endedBy: null,
  acknowledgedByName: null,
  note: null,
  ...over,
})

describe("a sensor's alarms (docs/fix-run1-plan.md §4.3, §5.6)", () => {
  it('counts what is to acknowledge, for the status strip', () => {
    expect(toAcknowledgeText(1)).toBe('1 alarm to acknowledge')
    expect(toAcknowledgeText(2)).toBe('2 alarms to acknowledge')
  })

  it('is red while a failure is open, amber for warnings only', () => {
    expect(openSeverity([alarm()])).toBe('warn')
    expect(openSeverity([alarm(), alarm({ level: 'Failure', code: 454 })])).toBe('danger')
  })

  it('names kinds, repeats and how an alarm ended', () => {
    expect(alarmKindLabel('key-added')).toBe('SSH key added')
    expect(alarmKindLabel('something-new')).toBe('something-new')
    expect(countText(1)).toBe('')
    expect(countText(3)).toBe('3×')
    expect(endedText(alarm({ endedBy: 'acknowledged', acknowledgedByName: 'Anna Muster (amuster)' }))).toBe(
      'acknowledged by Anna Muster (amuster)',
    )
    expect(endedText(alarm({ endedBy: 'setting-off' }))).toBe('its condition was switched off')
  })

  it('asks for one alarm or all', () => {
    expect(acknowledgeQuestion(1)).toBe('Acknowledge this alarm?')
    expect(acknowledgeQuestion(3)).toBe('Acknowledge all 3 open alarms?')
  })
})
