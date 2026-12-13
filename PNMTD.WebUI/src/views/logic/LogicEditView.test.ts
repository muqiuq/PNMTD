import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import PrimeVue from 'primevue/config'
import ConfirmationService from 'primevue/confirmationservice'
import ToastService from 'primevue/toastservice'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter, RouterView } from 'vue-router'
import { ApiError } from '@/api/client'
import { logicApi, logicKeys, type LogicDetail, type LogicRequest } from '@/api/logic'
import { useSession } from '@/stores/session'
import { mountWithUi } from '@/test/mount'
import LogicEditView from './LogicEditView.vue'

/**
 * The editor (docs/logic-plan.md §8.2) with a seeded QueryClient and the API mocked: the draft is a deep copy (the query's data stays as
 * the server sent it), actions are added and removed, the mode decides the fields, the server's refusals show at their places, and
 * without Logic: Edit the page only reads.
 */
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))

vi.stubGlobal(
  'ResizeObserver',
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
)

vi.mock('@/api/logic', async (original) => {
  const actual = await original<typeof import('@/api/logic')>()
  return {
    ...actual,
    logicApi: Object.fromEntries(
      Object.keys(actual.logicApi).map((k) => [k, vi.fn()]),
    ) as unknown as typeof actual.logicApi,
  }
})
vi.mock('@/api/resources', async (original) => {
  const actual = await original<typeof import('@/api/resources')>()
  return {
    ...actual,
    api: {
      ...actual.api,
      search: vi.fn(async () => ({ sensors: [] })),
      system: { ...actual.api.system, statusCodes: vi.fn(async () => []), tasks: vi.fn(async () => []) },
    },
  }
})
const api = vi.mocked(logicApi)

const id = '11111111-1111-1111-1111-111111111111'
function seeded(): LogicDetail {
  return {
    id,
    name: 'UPS on battery',
    description: null,
    enabled: true,
    position: 0,
    mode: 'WhileItLasts',
    definition: {
      v: 1,
      trigger: { scope: { sensorIds: ['ups'] }, codes: '471', change: 'Starts' },
      actions: [
        { kind: 'BoardMessage', boardIds: ['wall'], boardKind: 'Alert', seconds: 3600, withdrawWhenOver: true },
        { kind: 'Pushover', who: { kind: 'DayResponsible', fallbacks: true } },
      ],
      endActions: [{ kind: 'Pushover', who: { kind: 'Same' } }],
    },
    names: [
      { kind: 'Sensor', id: 'ups', name: 'UPS cellar', exists: true, detail: 'Cellar' },
      { kind: 'Board', id: 'wall', name: 'Office wall', exists: true, detail: null },
    ],
    openNow: 0,
    lastRun: null,
    runs24h: 0,
    problems: [],
    createdAt: '2026-11-29T10:00:00Z',
    createdByName: 'Anna',
    updatedAt: '2026-11-29T10:00:00Z',
    updatedByName: 'Anna',
    reactsTo: [],
    reactedBy: [],
  }
}

let detail: LogicDetail
async function open(rights: Record<string, string> = { Logic: 'Edit' }, path = `/logic/${id}`) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  detail = seeded()
  queryClient.setQueryData(logicKeys.one(id), detail)
  api.get.mockResolvedValue(seeded())
  api.who.mockResolvedValue({
    steps: [],
    now: 'Anna Muster (the day’s responsible), Pushover ✓',
    ifNot: 'Ben Keller (fallback)',
  })
  api.loungeAudience.mockResolvedValue({ users: 23, withoutMonitoringView: 5, closed: null })
  api.testEvents.mockResolvedValue([])
  api.templates.mockResolvedValue([])
  api.runs.mockResolvedValue({ items: [], page: 1, pageSize: 50, totalCount: 0 })
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/logic/:tab(runs)?', name: 'logic', component: { template: '<div />' } },
      { path: '/logic/new', name: 'logic-new', component: LogicEditView },
      {
        path: '/logic/:id/:tab(runs)?',
        name: 'logic-edit',
        component: LogicEditView,
        props: (to) => ({ id: String(to.params.id) }),
      },
      { path: '/:any(.*)*', name: 'any', component: { template: '<div />' } },
    ],
  })
  await router.push(path)
  await router.isReady()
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
  // Through a RouterView, as the app shows it: the leave guard needs its route record.
  const page = mountWithUi(RouterView, {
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
  })
  await flushPromises()
  return { page, queryClient, router }
}

const sentence = (page: VueWrapper) => page.find('[data-test="logic-sentence"]').text()
const button = (page: VueWrapper, text: string) => page.findAll('button').find((b) => b.text() === text)!
async function menuPick(page: VueWrapper, opener: string, item: string) {
  await page.find(`[data-test="${opener}"]`).trigger('click')
  await flushPromises()
  const entry = page.findAll('[role="menuitem"]').find((i) => i.text() === item)!
  await entry.find('[data-pc-section="itemcontent"]').trigger('click')
  await flushPromises()
}
async function save(page: VueWrapper) {
  await page.find('[data-test="save-logic"]').trigger('click')
  await flushPromises()
}
const sent = () => api.update.mock.calls.at(-1)![1] as LogicRequest

describe('the logic editor', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it("shows the sentence, adds and removes actions on a deep copy, and leaves the query's data as it was", async () => {
    const { page, queryClient } = await open()
    expect(sentence(page)).toBe(
      "When UPS cellar sends 471: an alert on Office wall, and Pushover to the day's responsible (with fallbacks). When it's over: withdraw, resolved.",
    )
    await menuPick(page, 'add-action', 'Acknowledge')
    expect(page.find('[data-test="action-2"]').exists()).toBe(true)
    expect(sentence(page)).toContain('and acknowledge it.')

    await page.find('button[aria-label="Remove action 1: Board message"]').trigger('click')
    await flushPromises()
    expect(sentence(page)).toBe(
      "When UPS cellar sends 471: Pushover to the day's responsible (with fallbacks), and acknowledge it. When it's over: resolved.",
    )
    await page.find('#logic-name').setValue('UPS: on battery')
    // The seeded data is untouched: the editor edits its own copy.
    const cached = queryClient.getQueryData<LogicDetail>(logicKeys.one(id))!
    expect(cached.definition.actions!.map((a) => a.kind)).toEqual(['BoardMessage', 'Pushover'])
    expect(cached.name).toBe('UPS on battery')
    expect(detail.definition.actions).toHaveLength(2)

    api.update.mockResolvedValue({ ...seeded(), name: 'UPS: on battery' })
    await save(page)
    expect(api.update).toHaveBeenCalledOnce()
    expect(api.update.mock.calls[0]![0]).toBe(id)
    expect(sent().name).toBe('UPS: on battery')
    expect(sent().updatedAt).toBe('2026-11-29T10:00:00Z')
    expect(sent().definition.actions!.map((a) => a.kind)).toEqual(['Pushover', 'Acknowledge'])
    page.unmount()
  })

  it('shows today for the who picker, as the server resolves it', async () => {
    const { page } = await open()
    const today = page.findAll('[data-test="who-today"]')
    expect(today.length).toBeGreaterThan(0)
    expect(today[0]!.text()).toContain('Now: Anna Muster')
    expect(today[0]!.text()).toContain('If not: Ben Keller (fallback)')
    expect(api.who).toHaveBeenCalledWith(
      expect.objectContaining({ kind: 'DayResponsible', fallbacks: true, ifNobody: 'Warn' }),
      'Pushover',
    )
    page.unmount()
  })

  it("shows the mode's fields: the wait and When it's over while it lasts, the cooldown each time", async () => {
    const { page } = await open()
    expect(page.find('[data-test="logic-over"]').exists()).toBe(true)
    expect(page.find('[data-test="logic-waits"]').exists()).toBe(true)
    expect(page.find('[data-test="logic-cooldown"]').exists()).toBe(false)
    expect(page.find('[data-test="action-withdraw"]').exists()).toBe(true)

    const mode = page.find('[data-test="logic-mode"]')
    await mode
      .findAll('button')
      .find((b) => b.text() === 'Each time')!
      .trigger('click')
    await flushPromises()
    expect(page.find('[data-test="logic-over"]').exists()).toBe(false)
    expect(page.find('[data-test="logic-waits"]').exists()).toBe(false)
    expect(page.find('[data-test="logic-cooldown"]').exists()).toBe(true)
    expect(page.find('[data-test="action-withdraw"]').exists()).toBe(false)
    expect(sentence(page)).toMatch(/^Each time UPS cellar sends 471: /)
    expect(sentence(page)).not.toContain("When it's over")

    api.update.mockResolvedValue(seeded())
    await save(page)
    expect(sent().mode).toBe('EachTime')
    expect(sent().definition.endActions).toEqual([])
    expect(sent().definition.waitMinutes).toBeNull()
    expect(sent().definition.actions![0]!.withdrawWhenOver).toBe(false)

    // Back to while it lasts: the end action was kept in the draft.
    await mode
      .findAll('button')
      .find((b) => b.text() === 'While it lasts')!
      .trigger('click')
    await flushPromises()
    expect(page.find('[data-test="end-action-0"]').exists()).toBe(true)
    page.unmount()
  })

  it("puts the server's 400 field errors at their fields and cards", async () => {
    const { page } = await open()
    api.update.mockRejectedValue(
      new ApiError(400, {
        code: 'validation_failed',
        detail: 'One or more fields are invalid.',
        errors: {
          name: ['This name is too plain.'],
          'definition.actions[0].title': ['Unknown placeholder {sensr}.'],
          'definition.actions[1]': ['Pushover needs Pushover configured.'],
          'definition.trigger.codes': ['Not a code: 47.'],
          'definition.endActions[0].text': ['Too long.'],
        },
      }),
    )
    await save(page)
    const name = page.find('#logic-name').element.closest('.field')!
    expect(name.textContent).toContain('This name is too plain.')
    expect(page.find('[data-test="action-0"]').text()).toContain('Unknown placeholder {sensr}.')
    expect(page.find('[data-test="action-1"]').text()).toContain('Pushover needs Pushover configured.')
    expect(page.find('[data-test="logic-when"]').text()).toContain('Not a code: 47.')
    expect(page.find('[data-test="end-action-0"]').text()).toContain('Too long.')
    expect(page.find('[data-test="logic-problems"]').text()).toContain('see the marked fields')
    page.unmount()
  })

  it('names the circle of a 409 logic_cycle, the right of a 403, and who saved in between', async () => {
    const { page } = await open()
    api.update.mockRejectedValueOnce(
      new ApiError(409, {
        code: 'logic_cycle',
        detail: 'Would loop.',
        cycle: ['Internet combined', 'Internet down', 'Internet combined'],
      }),
    )
    await save(page)
    expect(page.find('[data-test="logic-cycle"]').text()).toContain(
      'Would loop: Internet combined → Internet down → Internet combined',
    )

    api.update.mockRejectedValueOnce(
      new ApiError(403, { code: 'action_right', detail: 'Board message needs Boards: Message.', index: 0 }),
    )
    await save(page)
    expect(page.find('[data-test="logic-cycle"]').exists()).toBe(false)
    expect(page.find('[data-test="logic-right"]').text()).toBe('Not saved: Board message needs Boards: Message.')
    expect(page.find('[data-test="action-0"]').text()).toContain('Board message needs Boards: Message.')

    api.update.mockRejectedValueOnce(new ApiError(409, { code: 'edit_conflict', detail: 'Changed.', by: 'Ben' }))
    await save(page)
    expect(page.find('[data-test="logic-conflict"]').text()).toContain('Ben saved this logic in the meantime')
    // Save mine anyway: with the updatedAt the server has now.
    api.get.mockResolvedValue({ ...seeded(), updatedAt: '2026-11-29T11:00:00Z' })
    api.update.mockResolvedValueOnce(seeded())
    await button(page, 'Save mine anyway').trigger('click')
    await flushPromises()
    expect(sent().updatedAt).toBe('2026-11-29T11:00:00Z')
    expect(page.find('[data-test="logic-conflict"]').exists()).toBe(false)

    api.update.mockRejectedValueOnce(
      new ApiError(409, { code: 'duplicate_name', detail: 'A logic of this name exists.' }),
    )
    await save(page)
    expect(page.find('#logic-name').element.closest('.field')!.textContent).toContain('A logic of this name exists.')
    page.unmount()
  })

  it('loads the other logic when the page moves to it (a duplicate opened from here), asking first when edited', async () => {
    const { page, queryClient, router } = await open()
    const other = '22222222-2222-2222-2222-222222222222'
    const copy = { ...seeded(), id: other, name: 'UPS on battery (copy)', enabled: false }
    copy.definition = { ...copy.definition, actions: [{ kind: 'Acknowledge' }], endActions: [] }
    queryClient.setQueryData(logicKeys.one(other), copy)
    await router.push(`/logic/${other}`)
    await flushPromises()
    expect(sentence(page)).toBe('When UPS cellar sends 471: acknowledge it.')
    expect((page.find('#logic-name').element as HTMLInputElement).value).toBe('UPS on battery (copy)')

    // Its runs tab keeps the draft; another logic asks first.
    await page.find('#logic-name').setValue('Edited')
    await router.push(`/logic/${other}/runs`)
    await flushPromises()
    await router.push(`/logic/${other}`)
    await flushPromises()
    expect((page.find('#logic-name').element as HTMLInputElement).value).toBe('Edited')
    // The guard asks (the confirmation isn't drawn here, so it never answers): the page stays on the edited logic.
    void router.push(`/logic/${id}`)
    await flushPromises()
    expect(router.currentRoute.value.params.id).toBe(other)
    expect((page.find('#logic-name').element as HTMLInputElement).value).toBe('Edited')
    page.unmount()
  })

  it('reads only without Logic: Edit', async () => {
    const { page } = await open({ Logic: 'View' })
    expect(page.find('[data-test="save-logic"]').exists()).toBe(false)
    expect(page.find('[data-test="logic-read-only"]').exists()).toBe(true)
    expect(page.find('[data-test="add-action"]').exists()).toBe(false)
    expect(page.find('[data-test="add-condition"]').exists()).toBe(false)
    expect((page.find('#logic-name').element as HTMLInputElement).disabled).toBe(true)
    expect(page.find('button[aria-label^="Remove action"]').exists()).toBe(false)
    expect(page.find('[data-test="test-send"]').exists()).toBe(false)
    expect(page.find('[data-test="test-dry-run"]').exists()).toBe(true)
    page.unmount()
  })

  it("checks a new logic's name, sensors and actions before asking the server", async () => {
    const { page } = await open({ Logic: 'Edit' }, '/logic/new')
    expect(sentence(page)).toBe('When no sensor yet turns not OK: nothing yet.')
    await save(page)
    expect(api.create).not.toHaveBeenCalled()
    const problems = page.find('[data-test="logic-problems"]').text()
    expect(problems).toContain('A name is needed.')
    expect(problems).toContain('When: choose sensors, hosts or everything.')
    expect(problems).toContain('Then: add an action.')

    await page.find('#logic-name').setValue('Everything')
    await page.find('#logic-scope-everything').setValue(true)
    await menuPick(page, 'add-action', 'Lounge message')
    // The lounge message's preview and the gap (§4.7).
    expect(page.find('[data-test="lounge-audience"]').text()).toContain(
      "5 of 23 users don't have Monitoring: View: they will read what this logic writes about these sensors.",
    )
    expect(page.find('[data-test="logic-lounge-preview"]').text()).toContain('Logic · Everything')
    api.create.mockResolvedValue({ ...seeded(), id, name: 'Everything' })
    await save(page)
    expect(api.create).toHaveBeenCalledOnce()
    const body = api.create.mock.calls[0]![0]
    expect(body.updatedAt).toBeNull()
    expect(body.definition.trigger!.scope!.everything).toBe(true)
    expect(body.definition.actions).toEqual([
      { kind: 'LoungeMessage', title: null, text: null, boardKind: 'Warning', forVoices: false },
    ])
    page.unmount()
  })
})
