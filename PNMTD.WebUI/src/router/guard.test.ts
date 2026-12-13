import { describe, expect, it } from 'vitest'
import type { SessionFlags } from '@/api/auth'
import { holds, meets, type Area, type Level, type Right } from '@/api/rights'
import { decide, nextAfterSignIn, safeReturnUrl } from './guard'

type Who = 'admin' | Partial<Record<Area, Level>>
// The groups the update makes from the roles (docs/audit-redmine-zabbix-plan.md §5.3), and an admin.
const viewers: Who = { Monitoring: 'View', Locations: 'View', KnowledgeBase: 'View' }
const operators: Who = {
  Monitoring: 'Edit',
  Mail: 'Read',
  Decisions: 'Decide',
  Locations: 'Edit',
  KnowledgeBase: 'Edit',
}
const flags = (f: Partial<SessionFlags> = {}): SessionFlags => ({
  mustChangePassword: false,
  totpSetupRequired: false,
  totpSetupSuggested: false,
  passkeySetupRequired: false,
  ...f,
})
const as = (who: Who | null, f?: Partial<SessionFlags>) => ({
  signedIn: who !== null,
  flags: who ? flags(f) : null,
  allows: (right: Right) =>
    who !== null && (who === 'admin' || meets(right, false, (area, level) => holds(false, who, area, level))),
})
const to = (name: string, fullPath: string, extra: { public?: boolean; right?: Right } = {}) => ({
  name,
  fullPath,
  ...extra,
})

describe('the route guard', () => {
  it('ranks Monitoring: Details between View and Edit', () => {
    expect(holds(false, { Monitoring: 'Details' }, 'Monitoring', 'View')).toBe(true)
    expect(holds(false, { Monitoring: 'Details' }, 'Monitoring', 'Edit')).toBe(false)
    expect(holds(false, { Monitoring: 'Edit' }, 'Monitoring', 'Details')).toBe(true)
    expect(holds(false, { Monitoring: 'View' }, 'Monitoring', 'Details')).toBe(false)
  })

  it('ranks Certificates: View, Edit and Manage (docs/ssl-certificate-plan.md §6.4)', () => {
    expect(holds(false, { Certificates: 'Manage' }, 'Certificates', 'View')).toBe(true)
    expect(holds(false, { Certificates: 'Edit' }, 'Certificates', 'View')).toBe(true)
    expect(holds(false, { Certificates: 'Edit' }, 'Certificates', 'Manage')).toBe(false)
    expect(holds(false, { Certificates: 'View' }, 'Certificates', 'Edit')).toBe(false)
    // Monitoring: Edit alone holds nothing of it: a certificate sensor's changes need both (§6.1).
    expect(holds(false, { Monitoring: 'Edit' }, 'Certificates', 'View')).toBe(false)
  })

  it('opens Admin → Certificates with its View, which the page reads with (§8.5)', () => {
    const page = to('certificates', '/admin/certificates', { right: ['Certificates', 'View'] })
    expect(decide(page, as({ Certificates: 'View' }))).toBe(true)
    expect(decide(page, as(operators))).toEqual({ name: 'dashboard' })
  })

  it('sends the pages of a feature that is off to not found, as unknown paths (docs/licences-plan.md §13.2)', () => {
    const page = to('licence', '/licences/12/hosts?x=1', { right: ['Licenses', 'View'] })
    const withFeature = { ...page, feature: 'licenses' as const }
    expect(decide(withFeature, { ...as('admin'), has: () => false })).toEqual({
      name: 'not-found',
      params: { pathMatch: ['licences', '12', 'hosts'] },
    })
    expect(decide(withFeature, { ...as('admin'), has: () => true })).toBe(true)
    expect(decide(withFeature, { ...as({ Licenses: 'View' }), has: () => true })).toBe(true)
    expect(decide(withFeature, { ...as(operators), has: () => true })).toEqual({ name: 'dashboard' })
  })

  it('sends a signed-out user to the login, with the page as returnUrl', () => {
    expect(decide(to('host', '/hosts/1'), as(null))).toEqual({ name: 'login', query: { returnUrl: '/hosts/1' } })
    expect(decide(to('login', '/login', { public: true }), as(null))).toBe(true)
  })

  it('sends a signed-in user away from the login', () => {
    expect(decide(to('login', '/login', { public: true }), as(viewers))).toEqual({ name: 'dashboard' })
  })

  it('opens Was this you? signed out, signed in, and before a password change (docs/cookie-access-plan.md §6.6)', () => {
    const page = to('was-this-you', '/was-this-you/t0k3n', { public: true })
    expect(decide(page, as(null))).toBe(true)
    expect(decide(page, as(viewers))).toBe(true)
    expect(decide(page, as(operators, { mustChangePassword: true }))).toBe(true)
  })

  it('holds everything until the password is changed, then until 2FA is set up', () => {
    expect(decide(to('hosts', '/hosts'), as(operators, { mustChangePassword: true, totpSetupRequired: true }))).toEqual(
      {
        name: 'change-password',
        query: { returnUrl: '/hosts' },
      },
    )
    expect(decide(to('setup-2fa', '/account/setup-2fa'), as(operators, { mustChangePassword: true }))).toMatchObject({
      name: 'change-password',
    })
    expect(decide(to('hosts', '/hosts'), as(operators, { totpSetupRequired: true }))).toEqual({
      name: 'setup-2fa',
      query: { returnUrl: '/hosts' },
    })
    expect(decide(to('setup-2fa', '/account/setup-2fa'), as(operators, { totpSetupRequired: true }))).toBe(true)
    expect(decide(to('change-password', '/change-password'), as(operators))).toEqual({ name: 'account' })
  })

  it('holds everything until a required passkey is added (docs/more-features-2-plan.md §3.2)', () => {
    expect(decide(to('hosts', '/hosts'), as(operators, { passkeySetupRequired: true }))).toEqual({
      name: 'setup-passkey',
      query: { returnUrl: '/hosts' },
    })
    expect(decide(to('setup-passkey', '/account/setup-passkey'), as(operators, { passkeySetupRequired: true }))).toBe(
      true,
    )
    expect(
      decide(to('setup-passkey', '/account/setup-passkey'), as(operators, { mustChangePassword: true })),
    ).toMatchObject({
      name: 'change-password',
    })
    expect(decide(to('setup-passkey', '/account/setup-passkey'), as(operators))).toEqual({ name: 'account-security' })
    expect(safeReturnUrl('/account/setup-passkey')).toBeNull()
    expect(nextAfterSignIn(flags({ passkeySetupRequired: true, totpSetupSuggested: true }), '/x')).toEqual({
      name: 'setup-passkey',
      query: { returnUrl: '/x' },
    })
  })

  it('keeps a user away from pages they lack the right for', () => {
    expect(decide(to('users', '/admin/users', { right: 'admin' }), as(operators))).toEqual({ name: 'dashboard' })
    expect(decide(to('users', '/admin/users', { right: 'admin' }), as('admin'))).toBe(true)
    expect(decide(to('mail-log', '/mail-log', { right: ['Mail', 'Read'] }), as(viewers))).toEqual({ name: 'dashboard' })
  })

  it('accepts only return URLs inside the app', () => {
    expect(safeReturnUrl('/hosts/1?x=2')).toBe('/hosts/1?x=2')
    for (const bad of [
      '//evil.example',
      'https://evil.example',
      '/\\evil',
      'hosts',
      '/login',
      '/login/2fa',
      42,
      null,
    ]) {
      expect(safeReturnUrl(bad)).toBeNull()
    }
  })

  it('orders what follows a sign-in: password, required 2FA, the prompt, the page', () => {
    expect(nextAfterSignIn(flags({ mustChangePassword: true, totpSetupSuggested: true }), '/x')).toEqual({
      name: 'change-password',
      query: { returnUrl: '/x' },
    })
    expect(nextAfterSignIn(flags({ totpSetupRequired: true }), null)).toEqual({ name: 'setup-2fa', query: {} })
    expect(nextAfterSignIn(flags({ totpSetupSuggested: true }), '/x')).toEqual({
      name: 'setup-2fa',
      query: { returnUrl: '/x', prompt: '1' },
    })
    expect(nextAfterSignIn(flags(), '/x')).toBe('/x')
    expect(nextAfterSignIn(flags(), null)).toBe('/')
  })
})
