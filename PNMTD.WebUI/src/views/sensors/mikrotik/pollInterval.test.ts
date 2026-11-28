import { describe, expect, it } from 'vitest'
import { connectionText, durationText, pollError, pollLabel } from './pollInterval'

describe("a router's poll (docs/fix-run1-plan.md §6.1)", () => {
  it('names the presets and custom intervals', () => {
    expect(pollLabel(60)).toBe('Every minute')
    expect(pollLabel(300)).toBe('Every 5 minutes')
    expect(pollLabel(900)).toBe('Every 15 minutes')
    expect(pollLabel(3_600)).toBe('Hourly')
    expect(pollLabel(600)).toBe('Every 10 minutes')
    expect(pollLabel(7_200)).toBe('Every 2 hours')
    expect(pollLabel(86_400)).toBe('Daily')
    expect(pollLabel(90)).toBe('Every 90 seconds')
  })

  it('takes 1 minute to 24 hours, as the server', () => {
    expect(pollError(60)).toBeUndefined()
    expect(pollError(86_400)).toBeUndefined()
    expect(pollError(59)).toBeTruthy()
    expect(pollError(86_401)).toBeTruthy()
    expect(pollError(undefined)).toBeTruthy()
  })

  it('says what each poll does with SSH', () => {
    expect(connectionText('DirectSsh')).toBe('Connects over SSH for each poll')
    expect(connectionText('WireGuardSsh')).toBe('Connects over SSH through the WireGuard tunnel for each poll')
    expect(connectionText('WireGuardOnly')).toContain('no SSH')
  })

  it('says how long the last one took', () => {
    expect(durationText(null)).toBeNull()
    expect(durationText(0)).toBe('0.1 s')
    expect(durationText(1_234)).toBe('1.2 s')
    expect(durationText(42_000)).toBe('42 s')
    expect(durationText(65_000)).toBe('1 min 5 s')
  })
})
