/**
 * The one rule for status codes in the web UI (docs/fix-run1-plan.md §3.1), as the server's StatusCodeRules: 0 to 399 a success,
 * 900 to 999 a warning, every other code a failure (400 to 899, and 1000 and above). Nothing else compares a code with a range.
 */
export const SUCCESS_MAX = 399
export const WARNING_MIN = 900
export const WARNING_MAX = 999

/** A condition's warning twin is its failure code plus this (§3.4): 454 → 954. */
export const WARNING_OFFSET = 500

export type CodeKind = 'Success' | 'Warning' | 'Failure'

export function codeKind(code: number): CodeKind {
  if (code <= SUCCESS_MAX) return 'Success'
  if (code >= WARNING_MIN && code <= WARNING_MAX) return 'Warning'
  return 'Failure'
}

export const isSuccessCode = (code: number) => codeKind(code) === 'Success'

/** A state that isn't OK (§3.2): Failing or Warning. */
export const isProblem = (state: string | null | undefined) => state === 'Failing' || state === 'Warning'
