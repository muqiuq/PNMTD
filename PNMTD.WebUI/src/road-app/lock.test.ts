import { beforeEach, describe, expect, it } from 'vitest'
import { b64url, checkPinLocally, commonPins, fromB64url, mergeLock, rememberPin } from './lock'

/** docs/roadboard-plan.md §5.7: the PIN's local check for unlocking without a connection, and the refused common PINs. */
const info = (kind: 'Off' | 'Pin', required = false) => ({
  kind,
  required,
  lockAfterMinutes: 5,
  challenge: null,
  challengeUntil: null,
  credentialId: null,
  rpId: null,
  biometricsAvailable: false,
})

describe('roadboard lock', () => {
  beforeEach(() => localStorage.clear())

  it('round-trips base64url', () => {
    const bytes = new Uint8Array([0, 1, 250, 251, 252, 253, 254, 255])
    expect(Array.from(fromB64url(b64url(bytes)))).toEqual(Array.from(bytes))
    expect(b64url(bytes)).not.toMatch(/[+/=]/)
  })

  it('checks the PIN against the local hash, and keeps the hash when PNMT’s info arrives', async () => {
    mergeLock(info('Pin'))
    expect(await checkPinLocally('4826')).toBeNull()
    await rememberPin('4826')
    expect(await checkPinLocally('4826')).toBe(true)
    expect(await checkPinLocally('4827')).toBe(false)
    mergeLock(info('Pin', true))
    expect(await checkPinLocally('4826')).toBe(true)
    mergeLock(info('Off'))
    expect(await checkPinLocally('4826')).toBeNull()
  }, 30_000)

  it('refuses the 20 most common PINs', () => {
    expect(commonPins.size).toBe(20)
    for (const pin of ['0000', '1111', '1234', '2580']) expect(commonPins.has(pin)).toBe(true)
    expect(commonPins.has('4826')).toBe(false)
  })
})
