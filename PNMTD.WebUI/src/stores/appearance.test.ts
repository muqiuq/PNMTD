import { createPinia, setActivePinia } from 'pinia'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import type { CurrentUser } from '@/api/auth'
import { useAppearance } from './appearance'
import { usePreferences } from './preferences'
import { useSession } from './session'

/** docs/user-designs-plan.md §3.2, §7.2: what the page shows, and that Default stays as it was. */

const root = document.documentElement

function user(designId: string | null | undefined, id = 'u1'): CurrentUser {
  return {
    id,
    username: id,
    displayName: id,
    isAdmin: false,
    rights: {},
    isTotpEnabled: false,
    designId,
  } as CurrentUser
}

function start(stored?: object) {
  localStorage.clear()
  if (stored) localStorage.setItem('pnmt.preferences', JSON.stringify(stored))
  setActivePinia(createPinia())
  const session = useSession()
  const preferences = usePreferences()
  const appearance = useAppearance()
  return { session, preferences, appearance }
}

describe('appearance', () => {
  beforeEach(() => {
    root.className = ''
    root.removeAttribute('data-pnmt-design')
  })
  afterEach(() => localStorage.clear())

  it('is Default without a design: no attribute, the browser mode', () => {
    const { session, preferences } = start({ theme: 'dark' })
    expect(root.classList.contains('pnmt-dark')).toBe(true)
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
    session.set(user(null), null)
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
    preferences.theme = 'light'
    expect(root.classList.contains('pnmt-dark')).toBe(false)
  })

  it('takes Default for an unknown design and for an older server without the field', () => {
    const { session } = start()
    session.set(user('retired-design'), null)
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
    session.set(user(undefined), null)
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
  })

  it('shows the saved design with its scheme, and leaves the browser mode alone', () => {
    const { session, preferences, appearance } = start({ theme: 'light' })
    session.set(user('terminal'), null)
    expect(root.getAttribute('data-pnmt-design')).toBe('terminal')
    expect(root.classList.contains('pnmt-dark')).toBe(true)
    expect(preferences.theme).toBe('light')
    expect(document.head.querySelector("style[data-pnmt-design-style='terminal']")).not.toBeNull()
    expect(appearance.key).toBe('terminal:dark')
    session.set(user('suse'), null)
    expect(root.classList.contains('pnmt-dark')).toBe(false)
    expect(appearance.key).toBe('suse:light')
  })

  it('previews over the saved design, and back on cancel; a change of account drops the preview', () => {
    const { session, appearance } = start({ theme: 'dark' })
    session.set(user('suse'), null)
    appearance.preview = 'amiga'
    expect(root.getAttribute('data-pnmt-design')).toBe('amiga')
    appearance.preview = 'default'
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
    expect(root.classList.contains('pnmt-dark')).toBe(true)
    appearance.preview = undefined
    expect(root.getAttribute('data-pnmt-design')).toBe('suse')
    appearance.preview = 'win95'
    session.set(user('suse', 'u2'), null)
    expect(appearance.preview).toBeUndefined()
    expect(root.getAttribute('data-pnmt-design')).toBe('suse')
    session.set(null, null)
    expect(root.hasAttribute('data-pnmt-design')).toBe(false)
  })

  it('toggles Default as ever, and a design to its counterpart in this browser only', () => {
    const { session, preferences, appearance } = start({ theme: 'light' })
    session.set(user(null), null)
    appearance.toggle()
    expect(preferences.theme).toBe('dark')
    expect(preferences.designFlip).toBeUndefined()
    expect(JSON.parse(localStorage.getItem('pnmt.preferences') ?? '{}')).not.toHaveProperty('designFlip')

    session.set(user('slay'), null)
    appearance.toggle()
    expect(preferences.theme).toBe('dark')
    expect(root.getAttribute('data-pnmt-design')).toBe('solaris-cde')
    expect(appearance.toggleTarget?.id).toBe('slay')
    appearance.toggle()
    expect(root.getAttribute('data-pnmt-design')).toBe('slay')

    appearance.toggle()
    // Another design saved elsewhere: the flag was for slay.
    session.set(user('ubuntu'), null)
    expect(root.getAttribute('data-pnmt-design')).toBe('ubuntu')
  })

  it('writes nothing while previewing', () => {
    const { session, appearance } = start()
    session.set(user(null), null)
    appearance.preview = 'suse'
    appearance.preview = 'terminal'
    appearance.preview = undefined
    expect(localStorage.getItem('pnmt.preferences')).toBeNull()
  })
})
