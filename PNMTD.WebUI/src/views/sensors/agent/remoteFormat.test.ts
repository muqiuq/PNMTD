import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import { pendingText, rebootRightsText, rebootWhen, untilText, updateStateLabel } from './remoteFormat'

const reboot = (patch: Partial<S['AgentRebootView']> = {}): S['AgentRebootView'] => ({
  capable: true,
  rights: { allowed: true, anytime: false, at: ['04:00'], days: [] },
  unavailable: null,
  allow: 'pnmt-agent config reboot on',
  nextAt: '2026-11-29T03:00:00Z',
  nextText: 'tomorrow 04:00',
  pending: null,
  ...patch,
})

describe('rebootRightsText', () => {
  it('says the times and days, or that reboots are off', () => {
    expect(rebootRightsText({ allowed: true, anytime: false, at: ['04:00'], days: [] })).toBe('at 04:00, every day')
    expect(rebootRightsText({ allowed: true, anytime: false, at: ['04:00', '22:30'], days: ['sat', 'sun'] })).toBe(
      'at 04:00 and 22:30 on sat and sun',
    )
    expect(rebootRightsText({ allowed: true, anytime: true, at: [], days: [] })).toBe(
      "at any time, with a minute's notice",
    )
    expect(rebootRightsText({ allowed: false, anytime: false, at: ['04:00'], days: [] })).toBe('off')
    expect(rebootRightsText(null)).toBe('off')
  })
})

describe('untilText', () => {
  const now = new Date('2026-11-28T21:48:00Z').getTime()
  it('counts hours and minutes', () => {
    expect(untilText('2026-11-29T03:00:00Z', now)).toBe('in 5 h 12 min')
    expect(untilText('2026-11-28T22:28:00Z', now)).toBe('in 40 min')
    expect(untilText('2026-11-28T23:48:00Z', now)).toBe('in 2 h')
    expect(untilText('2026-11-28T21:00:00Z', now)).toBe('now')
    expect(untilText(null, now)).toBeNull()
  })
})

describe('rebootWhen', () => {
  const now = new Date('2026-11-28T21:48:00Z').getTime()
  it("names the server's next allowed time, or a minute", () => {
    expect(rebootWhen(reboot(), now)).toBe('at its next allowed time: tomorrow 04:00 server time, in 5 h 12 min')
    expect(
      rebootWhen(reboot({ rights: { allowed: true, anytime: true, at: [], days: [] }, nextAt: null }), now),
    ).toMatch(/^within a minute/)
  })
})

describe('pendingText', () => {
  it('names who asked, and the countdown', () => {
    const pending: S['PendingRebootView'] = {
      requestId: '00000000-0000-0000-0000-000000000001',
      at: '2026-11-29T03:00:00Z',
      atText: 'tomorrow 04:00',
      by: 'Anna Muster (amuster)',
      requestedAt: '2026-11-28T21:40:00Z',
      reason: 'kernel update',
      startedAt: null,
    }
    expect(pendingText(pending)).toBe('tomorrow 04:00 server time, asked for by Anna Muster (amuster): kernel update')
    expect(pendingText({ ...pending, startedAt: '2026-11-29T03:00:10Z', reason: null })).toBe(
      'rebooting now, asked for by Anna Muster (amuster)',
    )
  })
})

describe('updateStateLabel', () => {
  it('words each state', () => {
    expect(updateStateLabel('RolledBack')).toBe('rolled back')
    expect(updateStateLabel('Requested')).toBe('asked for')
  })
})
