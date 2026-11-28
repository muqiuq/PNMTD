import { describe, expect, it } from 'vitest'
import { codeKind, isProblem, isSuccessCode } from './statusCodes'

describe('codeKind (docs/fix-run1-plan.md §3.1)', () => {
  it('splits the codes at the edges as the server does', () => {
    const at = (code: number) => codeKind(code)
    expect([0, 201, 399].map(at)).toEqual(['Success', 'Success', 'Success'])
    expect([400, 454, 899].map(at)).toEqual(['Failure', 'Failure', 'Failure'])
    expect([900, 954, 999].map(at)).toEqual(['Warning', 'Warning', 'Warning'])
    expect(at(1000)).toBe('Failure')
    expect(at(-1)).toBe('Success')
    expect(isSuccessCode(954)).toBe(false)
  })

  it('counts Failing and Warning as problems', () => {
    expect(['Failing', 'Warning', 'Ok', 'NoData', 'Disabled', null].map(isProblem)).toEqual([
      true,
      true,
      false,
      false,
      false,
      false,
    ])
  })
})
