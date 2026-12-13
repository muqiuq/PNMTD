import { describe, expect, it } from 'vitest'
import { moveRefusal, movesAlong } from './moveRules'

describe('moveRefusal', () => {
  it('lets ordinary sensors move', () => {
    for (const type of ['SIMPLE', 'PING', 'MIKROTIK', 'ZABBIX', 'WINDOWS', 'ENCAPSULADED'] as const)
      expect(moveRefusal(type, false)).toBeNull()
  })
  it('names who places the others', () => {
    expect(moveRefusal('CHECKLIST', false)).toMatch(/checklist assignment/)
    expect(moveRefusal('LICENSE', false)).toMatch(/licence/)
    expect(moveRefusal('DNS', false)).toMatch(/DNS zone/)
    expect(moveRefusal('SYSTEM', false)).toMatch(/PNMT's host/)
    expect(moveRefusal('DIAGNOSTICS', false)).toMatch(/server/)
    expect(moveRefusal('SIMPLE', true)).toMatch(/ENCAPSULADED/)
  })
})

describe('movesAlong', () => {
  it('counts the children and names a server’s diagnostics', () => {
    expect(movesAlong({ type: 'ENCAPSULADED', children: [{}, {}] as never })).toBe('Its 2 sensors go with it.')
    expect(movesAlong({ type: 'ENCAPSULADED', children: [{}] as never })).toBe('Its 1 sensor goes with it.')
    expect(movesAlong({ type: 'LINUX', children: [] })).toMatch(/diagnostics/)
    expect(movesAlong({ type: 'SIMPLE', children: [] })).toBeNull()
  })
})
