import { describe, expect, it } from 'vitest'
import { offeredSteps } from './signInSteps'

describe('the second step offers (docs/more-features-2-plan.md §3.3)', () => {
  it('the code, a passkey, or either', () => {
    expect(offeredSteps(undefined, undefined)).toEqual({ totp: true, passkey: false })
    expect(offeredSteps('totp', undefined)).toEqual({ totp: true, passkey: false })
    expect(offeredSteps('passkey', undefined)).toEqual({ totp: false, passkey: true })
    expect(offeredSteps('choose', 'totp,passkey')).toEqual({ totp: true, passkey: true })
    expect(offeredSteps('choose', ['totp'])).toEqual({ totp: false, passkey: false })
  })
})
