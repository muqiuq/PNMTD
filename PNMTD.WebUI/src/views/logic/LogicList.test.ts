import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import PrimeVue from 'primevue/config'
import ConfirmationService from 'primevue/confirmationservice'
import DataTable from 'primevue/datatable'
import Toast from 'primevue/toast'
import ToastService from 'primevue/toastservice'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { h } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { logicApi, logicKeys, type LogicListItem } from '@/api/logic'
import { useSession } from '@/stores/session'
import { mountWithUi } from '@/test/mount'
import LogicList from './LogicList.vue'
import { usedByText } from './usedBy'

/**
 * The list (docs/logic-plan.md §8.1) with a seeded QueryClient: a row per logic with its sentence, the filters, the order saved whole
 * by dragging (and not while filtered), and the switch that names a circle when switching on would close one.
 */
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))
vi.mock('@/api/logic', async (original) => {
  const actual = await original<typeof import('@/api/logic')>()
  return {
    ...actual,
    logicApi: Object.fromEntries(
      Object.keys(actual.logicApi).map((k) => [k, vi.fn()]),
    ) as unknown as typeof actual.logicApi,
  }
})
const api = vi.mocked(logicApi)

const item = (id: string, parts: Partial<LogicListItem>): LogicListItem => ({
  id,
  name: id,
  description: null,
  enabled: true,
  position: 0,
  mode: 'WhileItLasts',
  definition: { trigger: { scope: { sensorIds: ['ups'] }, codes: '471' }, actions: [{ kind: 'Acknowledge' }] },
  names: [{ kind: 'Sensor', id: 'ups', name: 'UPS cellar', exists: true, detail: 'Cellar' }],
  openNow: 0,
  lastRun: null,
  runs24h: 0,
  problems: [],
  updatedAt: '2026-11-29T10:00:00Z',
  updatedByName: null,
  ...parts,
})
const list = [
  item('a', { name: 'UPS on battery', openNow: 1, runs24h: 4 }),
  item('b', { name: 'Uplink down', enabled: false, definition: { actions: [{ kind: 'Pushover' }] } }),
  item('c', { name: 'Flapping', problems: ['Throttled at 10:42'] }),
]

async function open(rights: Record<string, string> = { Logic: 'Edit' }) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  queryClient.setQueryData(logicKeys.list, list)
  api.list.mockResolvedValue(list)
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/:any(.*)*', name: 'any', component: { template: '<div />' } }],
  })
  await router.push('/logic')
  const pinia = createPinia()
  setActivePinia(pinia)
  useSession().set(
    {
      id: 'u1',
      username: 'ops',
      displayName: 'Ops',
      isAdmin: false,
      rights: rights as never,
      isTotpEnabled: false,
      designId: null,
      passkeyCount: 0,
    },
    null,
  )
  // With the toasts, which say what a switch refused.
  const page = mountWithUi(
    { render: () => h('div', [h(Toast), h(LogicList)]) },
    {
      attachTo: document.body,
      global: {
        plugins: [
          [PrimeVue, { unstyled: true }],
          ToastService,
          ConfirmationService,
          [VueQueryPlugin, { queryClient }],
          router,
          pinia,
        ],
        stubs: { teleport: true, RouterLink: { template: '<a><slot /></a>' } },
      },
    },
  )
  await flushPromises()
  return page
}
const rows = (page: VueWrapper) => page.findAll('tbody tr').map((r) => r.text())

describe('the list of logics', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('shows a row per logic with its sentence, open now, runs and problems', async () => {
    const page = await open()
    const [a, b, c] = rows(page)
    expect(a).toContain('UPS on battery')
    expect(a).toContain('When UPS cellar sends 471: acknowledge it.')
    expect(b).toContain('Uplink down')
    expect(c).toContain('Throttled at 10:42')
    expect(page.find('[data-test="logic-new"]').exists()).toBe(true)
    page.unmount()
  })

  it('saves the whole order when a row is dragged, and not while filtered', async () => {
    api.order.mockResolvedValue(undefined as never)
    const page = await open()
    page.findComponent(DataTable).vm.$emit('row-reorder', { value: [list[2], list[0], list[1]] })
    await flushPromises()
    expect(api.order).toHaveBeenCalledWith(['c', 'a', 'b'])

    await page
      .findAll('button')
      .find((b) => b.text() === 'Off')!
      .trigger('click')
    await flushPromises()
    expect(rows(page)).toHaveLength(1)
    expect(page.text()).toContain('Clear the filters to reorder.')
    expect(page.find('[aria-label="Drag to reorder"]').exists()).toBe(false)
    page.unmount()
  })

  it('switches a logic, and names the circle when switching on would close one', async () => {
    const page = await open()
    api.setEnabled.mockRejectedValueOnce(
      new ApiError(409, {
        code: 'logic_cycle',
        detail: 'Would loop.',
        cycle: ['Uplink down', 'Internet', 'Uplink down'],
      }),
    )
    await page.find('[data-test="logic-switch-b"] input').setValue(true)
    await flushPromises()
    expect(api.setEnabled).toHaveBeenCalledWith('b', true)
    expect(document.body.textContent).toContain('Would loop: Uplink down → Internet → Uplink down')
    page.unmount()
  })

  it('has no switch, order or New without Logic: Edit', async () => {
    const page = await open({ Logic: 'View' })
    expect(page.find('[data-test="logic-new"]').exists()).toBe(false)
    expect(page.find('[aria-label="Drag to reorder"]').exists()).toBe(false)
    expect((page.find('[data-test="logic-switch-a"] input').element as HTMLInputElement).disabled).toBe(true)
    page.unmount()
  })
})

describe('Used by, in a delete confirmation (§8.5)', () => {
  it('says how many logics use what goes, and their names', () => {
    expect(usedByText(null)).toBe('')
    expect(usedByText({ logics: [], open: [] })).toBe('')
    expect(usedByText({ logics: [{ id: 'a', name: 'UPS on battery', enabled: true }], open: [] })).toBe(
      ' Used by 1 logic: UPS on battery; it skips it afterwards.',
    )
    const four = ['A', 'B', 'C', 'D'].map((name) => ({ id: name, name, enabled: true }))
    expect(usedByText({ logics: four, open: [] })).toBe(' Used by 4 logics: A, B, C, …; they skip it afterwards.')
  })
})
