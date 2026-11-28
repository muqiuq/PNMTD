import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import PrimeVue from 'primevue/config'
import { describe, expect, it, vi } from 'vitest'
import { api } from '@/api/resources'
import { mountWithUi } from '@/test/mount'
import ServerLoginsForm from '../agent/ServerLoginsForm.vue'
import { fullSettings } from '../agent/serverSettings'
import { newLoginsDraft } from './mikrotikDraft'
import RouterLoginFields from './RouterLoginFields.vue'

/**
 * The login warnings' level (docs/fix-run1-plan.md §5.4, §6.2), a router's and a server's: the select is named by its label, which
 * a label element can't do for PrimeVue's Select (its combobox is a span: unnamed, it reads as its value, "Off"). A WireGuard only
 * router has no log, so its warnings are greyed out.
 */
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))
vi.spyOn(api.system, 'statusCodes').mockResolvedValue([])

const global = {
  plugins: [
    [PrimeVue, { unstyled: true }],
    [VueQueryPlugin, { queryClient: new QueryClient() }],
  ] as never,
}

describe("the login warnings' level", () => {
  it("is named on a router's settings, and greyed out for WireGuard only", () => {
    const direct = mountWithUi(RouterLoginFields, {
      props: { modelValue: { ...newLoginsDraft(), level: 'Warning' }, errors: {} },
      global,
    })
    expect(direct.find('[role="combobox"]').attributes('aria-label')).toBe('Raise on logins')
    expect(direct.find('fieldset').attributes('disabled')).toBeUndefined()
    expect(direct.text()).not.toContain('WireGuard only routers have no log')

    const tunnel = mountWithUi(RouterLoginFields, {
      props: { modelValue: { ...newLoginsDraft(), level: 'Warning' }, errors: {}, wireGuardOnly: true },
      global,
    })
    expect(tunnel.find('fieldset').attributes('disabled')).toBeDefined()
    expect(tunnel.text()).toContain("WireGuard only routers have no log: PNMT can't see their logins.")
  })

  it("is named on a server's Settings tab", () => {
    const form = mountWithUi(ServerLoginsForm, {
      props: { platform: 'Linux', settings: fullSettings(null), readonly: false },
      global,
    })
    expect(form.find('[role="combobox"]').attributes('aria-label')).toBe('Raise on logins')
  })
})
