import { describe, expect, it } from 'vitest'
import { cancelled, fromBase64Url, passkeyMessage, toBase64Url } from './webauthn'

describe('webauthn (docs/more-features-2-plan.md §3.6)', () => {
  it('round-trips base64url without padding', () => {
    for (let length = 0; length <= 40; length++) {
      const bytes = new Uint8Array(length).map((_, i) => (i * 37 + 251) % 256)
      const text = toBase64Url(bytes)
      expect(text).not.toMatch(/[+/=]/)
      expect(new Uint8Array(fromBase64Url(text))).toEqual(bytes)
    }
    expect(toBase64Url(new Uint8Array([0xfb, 0xff]))).toBe('-_8')
    expect(new Uint8Array(fromBase64Url('-_8'))).toEqual(new Uint8Array([0xfb, 0xff]))
  })

  it('takes a view on part of a buffer as just that part', () => {
    const whole = new Uint8Array([1, 2, 3, 4, 5])
    expect(toBase64Url(whole.subarray(1, 3))).toBe(toBase64Url(new Uint8Array([2, 3])))
  })

  it('stays quiet when the user cancels, and says why the browser refused', () => {
    const cancel = new DOMException('The operation either timed out or was not allowed.', 'NotAllowedError')
    expect(cancelled(cancel)).toBe(true)
    expect(passkeyMessage(cancel)).toBeNull()
    expect(passkeyMessage(new DOMException('x', 'InvalidStateError'))).toMatch(/registered already/)
    expect(passkeyMessage(new Error('other'))).toBeNull()
  })
})
