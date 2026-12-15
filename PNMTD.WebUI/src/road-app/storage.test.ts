import { beforeEach, describe, expect, it } from 'vitest'
import { dropOld, read, wipe, write } from './storage'

/** docs/roadboard-plan.md §10.3, §5.5: one prefix, deleted entirely; old data goes after offlineDays. */
describe('roadboard storage', () => {
  beforeEach(() => localStorage.clear())

  it('deletes only its own keys', () => {
    write('view', { a: 1 })
    write('lock', { kind: 'Pin' })
    localStorage.setItem('pnmt.theme', 'dark')
    wipe()
    expect(read('view')).toBeNull()
    expect(read('lock')).toBeNull()
    expect(localStorage.getItem('pnmt.theme')).toBe('dark')
  })

  it('drops data older than offlineDays when the app opens', () => {
    const now = Date.now()
    write('view', { a: 1 }, now - 31 * 86_400_000)
    write('plan', { b: 2 }, now - 2 * 86_400_000)
    dropOld(30, now)
    expect(read('view')).toBeNull()
    expect(read('plan')?.data).toEqual({ b: 2 })
  })
})
