import type { SessionFlags } from '@/api/auth'
import type { Right } from '@/api/rights'

/** What the guard needs to know about the session. */
export interface GuardState {
  signedIn: boolean
  flags: SessionFlags | null
  allows: (right: Right) => boolean
  /** Whether a feature is on (GET /system/info); without, every one is. */
  has?: (feature: GuardFeature) => boolean
}

/** What the guard needs to know about the target route. */
export interface GuardTarget {
  name: string | symbol | null | undefined
  fullPath: string
  public?: boolean
  /** What the route needs (docs/audit-redmine-zabbix-plan.md §5.4). */
  right?: Right
  /**
   * What the deployment must have turned on: Licences & services (docs/licences-plan.md §13.2), Git repositories
   * (docs/git-repositories-plan.md §9).
   */
  feature?: GuardFeature
}

/** The features a route can need: GET /system/info's flags of the same names. */
export type GuardFeature = 'licenses' | 'repositories'

export type GuardResult = true | { name: string; query?: Record<string, string>; params?: Record<string, string[]> }

/**
 * A return URL that stays inside the app (§4.5): a path of the router (which lives under
 * /pnmt-admin/), never another origin ("//evil", "/\\evil", "https://…").
 */
export function safeReturnUrl(value: unknown): string | null {
  if (typeof value !== 'string' || !value.startsWith('/') || value.startsWith('//') || value.includes('\\')) {
    return null
  }
  if (/^\/(login|change-password|account\/setup-2fa|account\/setup-passkey)(\/|\?|$)/.test(value)) {
    return null
  }
  return value
}

/**
 * Where a navigation may go (§3.6 is the server's protection; this only spares the user dead ends):
 * signed out → login; a password to change → that screen first; 2FA required and not set up → its
 * setup; a right it lacks → the dashboard.
 */
export function decide(to: GuardTarget, state: GuardState): GuardResult {
  const returnUrl = { returnUrl: to.fullPath }
  if (to.public) {
    return state.signedIn && to.name === 'login' ? { name: 'dashboard' } : true
  }
  if (!state.signedIn) {
    return { name: 'login', query: safeReturnUrl(to.fullPath) ? returnUrl : {} }
  }
  if (state.flags?.mustChangePassword) {
    return to.name === 'change-password'
      ? true
      : { name: 'change-password', query: safeReturnUrl(to.fullPath) ? returnUrl : {} }
  }
  if (to.name === 'change-password') {
    return { name: 'account' }
  }
  if (state.flags?.totpSetupRequired) {
    return to.name === 'setup-2fa' ? true : { name: 'setup-2fa', query: safeReturnUrl(to.fullPath) ? returnUrl : {} }
  }
  // A passkey required first (docs/more-features-2-plan.md §3.2): Auth__PasskeyPolicy, or the mode PasskeyAndOtp.
  if (state.flags?.passkeySetupRequired) {
    return to.name === 'setup-passkey'
      ? true
      : { name: 'setup-passkey', query: safeReturnUrl(to.fullPath) ? returnUrl : {} }
  }
  if (to.name === 'setup-passkey') {
    return { name: 'account-security' }
  }
  // A feature that is off (docs/licences-plan.md §13.2): its pages are as unknown paths are, not found.
  if (to.feature && state.has && !state.has(to.feature)) {
    return { name: 'not-found', params: { pathMatch: to.fullPath.split('?')[0].split('/').filter(Boolean) } }
  }
  if (to.right && !state.allows(to.right)) {
    return { name: 'dashboard' }
  }
  return true
}

/**
 * After a complete sign-in or a forced password change (§4.5, §4.6): the password first, then a
 * required 2FA setup, then the prompt that suggests it (once per sign-in), then where the user wanted to go.
 */
export function nextAfterSignIn(
  flags: SessionFlags,
  returnUrl: string | null,
  prompt = true,
): { name: string; query: Record<string, string> } | string {
  const query: Record<string, string> = returnUrl ? { returnUrl } : {}
  if (flags.mustChangePassword) {
    return { name: 'change-password', query }
  }
  if (flags.totpSetupRequired) {
    return { name: 'setup-2fa', query }
  }
  if (flags.passkeySetupRequired) {
    return { name: 'setup-passkey', query }
  }
  if (flags.totpSetupSuggested && prompt) {
    return { name: 'setup-2fa', query: { ...query, prompt: '1' } }
  }
  return returnUrl ?? '/'
}
