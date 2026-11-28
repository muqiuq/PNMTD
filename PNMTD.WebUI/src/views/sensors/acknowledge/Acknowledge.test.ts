import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import PrimeVue from 'primevue/config'
import ConfirmationService from 'primevue/confirmationservice'
import ToastService from 'primevue/toastservice'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { api, type S } from '@/api/resources'
import type { Level } from '@/api/rights'
import { useSession } from '@/stores/session'
import { mountWithUi } from '@/test/mount'
import AcknowledgeBox from './AcknowledgeBox.vue'
import AcknowledgeDialog from './AcknowledgeDialog.vue'

/**
 * Acknowledging a sensor (docs/fix-run1-plan.md §4.3): the box only for an acknowledgeable sensor that isn't OK and a person with
 * Monitoring: Acknowledge; the dialog says what PNMT writes and sends the note, trimmed, or null. A server's or router's alarms
 * (§5.6, §6.2) are rows of the same box, acknowledged in the same dialog.
 */
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))

vi.mock('@/api/resources', async (original) => {
  const actual = await original<typeof import('@/api/resources')>()
  return {
    ...actual,
    api: {
      ...actual.api,
      sensors: { ...actual.api.sensors, acknowledge: vi.fn() },
      alarms: { ...actual.api.alarms, list: vi.fn(), acknowledge: vi.fn(), acknowledgeAll: vi.fn() },
    },
  }
})
const acknowledge = vi.mocked(api.sensors.acknowledge)
const alarmList = vi.mocked(api.alarms.list)
const alarmAcknowledge = vi.mocked(api.alarms.acknowledge)

function sensor(patch: Partial<S['SensorDetail']> = {}): S['SensorDetail'] {
  return {
    id: 's1',
    host: { id: 'h1', name: 'backup-01' },
    parentSensorId: null,
    name: 'Nightly backup',
    type: 'SIMPLE',
    enabled: true,
    ignore: false,
    interval: 0,
    gracePeriod: 0,
    parameters: null,
    textId: null,
    status: null,
    created: '2026-11-01T00:00:00Z',
    state: 'Failing',
    lastCode: 500,
    lastMessage: 'disk full',
    lastEventAt: '2026-11-28T08:00:00Z',
    failingSince: '2026-11-28T07:00:00Z',
    uptime24Hours: 1,
    uptime30Days: 1,
    days: { start: '2026-10-18', values: [] },
    children: [],
    integration: null,
    acknowledgeable: true,
    acknowledgeCode: 201,
    acknowledgeMessage: 'Acknowledged',
    ...patch,
  }
}

const plugins = (queryClient = new QueryClient()) => [
  [PrimeVue, { unstyled: true }],
  ToastService,
  ConfirmationService,
  [VueQueryPlugin, { queryClient }],
]

function signIn(level: Level | null) {
  const pinia = createPinia()
  setActivePinia(pinia)
  useSession().set(
    {
      id: 'u1',
      username: 'amuster',
      displayName: 'Anna Muster',
      isAdmin: false,
      rights: level ? { Monitoring: level } : {},
      isTotpEnabled: false,
    } as never,
    null,
  )
  return pinia
}

function box(
  s: S['SensorDetail'],
  level: Level | null = 'Acknowledge',
  alarms = false,
  queryClient = new QueryClient(),
) {
  const pinia = signIn(level)
  return mountWithUi(AcknowledgeBox, {
    props: { sensor: s, alarms },
    global: { plugins: [...plugins(queryClient), pinia] as never, stubs: { teleport: true } },
  })
}

describe('the acknowledge box', () => {
  beforeEach(() => acknowledge.mockReset())

  it('shows for an acknowledgeable sensor that fails or warns, with Monitoring: Acknowledge', () => {
    expect(box(sensor()).text()).toContain('Acknowledge…')
    expect(box(sensor({ state: 'Warning', lastCode: 954 })).text()).toContain('Acknowledge…')
    expect(box(sensor(), 'Edit').text()).toContain('Acknowledge…')
  })

  it('stays away when there is nothing to acknowledge or no right to', () => {
    expect(
      box(sensor({ state: 'Ok', lastCode: 200 }))
        .find('.acknowledge-box')
        .exists(),
    ).toBe(false)
    expect(
      box(sensor({ acknowledgeable: false }))
        .find('.acknowledge-box')
        .exists(),
    ).toBe(false)
    expect(box(sensor(), 'Details').find('.acknowledge-box').exists()).toBe(false)
  })

  it('acknowledges with the note and confirmed: true', async () => {
    acknowledge.mockResolvedValue(sensor({ state: 'Ok', lastCode: 201 }))
    const b = box(sensor())
    await b.find('button').trigger('click')
    await flushPromises()
    b.findComponent(AcknowledgeDialog).vm.$emit('confirm', 'disk replaced')
    await flushPromises()
    expect(acknowledge).toHaveBeenCalledWith('s1', { note: 'disk replaced', confirmed: true })
  })
})

describe("a router's alarms in the box (docs/fix-run1-plan.md §6.2)", () => {
  const login: S['SensorAlarmItem'] = {
    id: 'a1',
    kind: 'login',
    level: 'Warning',
    code: 944,
    message: 'admin logged in from 10.0.0.5 via winbox',
    raisedAt: '2026-11-28T10:00:00Z',
    lastSeenAt: '2026-11-28T10:00:00Z',
    count: 1,
    endedAt: null,
    endedBy: null,
    acknowledgedByName: null,
    note: null,
  }
  const router = () =>
    sensor({ id: 'r1', type: 'MIKROTIK', name: 'gw', host: { id: 'h2', name: 'office' }, acknowledgeable: false })

  beforeEach(() => {
    alarmList.mockReset()
    alarmAcknowledge.mockReset()
  })

  it('shows an open alarm in the same box, and acknowledges it in the shared dialog', async () => {
    alarmList.mockResolvedValue({ sensorId: 'r1', open: [login], ended: [] })
    alarmAcknowledge.mockResolvedValue({ sensorId: 'r1', open: [], ended: [] })
    const b = box(router(), 'Acknowledge', true)
    await flushPromises()
    const boxes = b.findAll('.acknowledge-box')
    expect(boxes).toHaveLength(1)
    expect(boxes[0]!.text()).toContain('admin logged in from 10.0.0.5 via winbox')
    await b
      .findAll('button')
      .find((x) => x.text() === 'Acknowledge…')!
      .trigger('click')
    await flushPromises()
    const dialog = b.findComponent(AcknowledgeDialog)
    expect(dialog.props('quote')).toBe('admin logged in from 10.0.0.5 via winbox')
    expect(dialog.props('name')).toBe('this alarm of office / gw')
    dialog.vm.$emit('confirm', 'that was me')
    await flushPromises()
    expect(alarmAcknowledge).toHaveBeenCalledWith('r1', 'a1', { note: 'that was me', confirmed: true })
  })

  it('refreshes the events after acknowledging: the condition, written at once, names who', async () => {
    alarmList.mockResolvedValue({ sensorId: 'r1', open: [login], ended: [] })
    alarmAcknowledge.mockResolvedValue({ sensorId: 'r1', open: [], ended: [] })
    const queryClient = new QueryClient()
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries')
    const b = box(router(), 'Acknowledge', true, queryClient)
    await flushPromises()
    await b
      .findAll('button')
      .find((x) => x.text() === 'Acknowledge…')!
      .trigger('click')
    await flushPromises()
    b.findComponent(AcknowledgeDialog).vm.$emit('confirm', null)
    await flushPromises()
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['events'] })
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['sensor', 'r1'] })
  })

  it('stays away while the router has no alarms', async () => {
    alarmList.mockResolvedValue({ sensorId: 'r1', open: [], ended: [] })
    const b = box(router(), 'Acknowledge', true)
    await flushPromises()
    expect(b.find('.acknowledge-box').exists()).toBe(false)
  })
})

describe('the acknowledge dialog', () => {
  async function dialog() {
    const d = mountWithUi(AcknowledgeDialog, {
      props: { visible: true, name: 'backup-01 / Nightly backup', code: 201, message: 'Acknowledged' },
      global: { plugins: plugins() as never, stubs: { teleport: true } },
    })
    await flushPromises()
    return d
  }
  type Dialog = Awaited<ReturnType<typeof dialog>>
  const button = (d: Dialog, label: string) => d.findAll('button').find((b) => b.text() === label)!

  it('says what PNMT writes and that it fixes nothing', async () => {
    const text = (await dialog()).text()
    expect(text).toContain('Acknowledge backup-01 / Nightly backup?')
    expect(text).toContain('201 Acknowledged by you')
    expect(text).toContain('doesn’t fix the cause')
  })

  it('says what an alarm’s acknowledgement writes, with the alarm quoted', async () => {
    const d = mountWithUi(AcknowledgeDialog, {
      props: {
        visible: true,
        name: 'this alarm of office / gw',
        writes: 'Acknowledged by you',
        quote: 'admin logged in from 10.0.0.5 via winbox',
      },
      global: { plugins: plugins() as never, stubs: { teleport: true } },
    })
    await flushPromises()
    expect(d.text()).toContain('Acknowledge this alarm of office / gw? PNMT writes Acknowledged by you.')
    expect(d.find('.quoted').text()).toBe('admin logged in from 10.0.0.5 via winbox')
  })

  it('emits confirm with the trimmed note, or null without one', async () => {
    const d = await dialog()
    await button(d, 'Acknowledge').trigger('click')
    expect(d.emitted('confirm')).toEqual([[null]])
    await d.find('textarea').setValue('  disk replaced  ')
    await button(d, 'Acknowledge').trigger('click')
    expect(d.emitted('confirm')?.[1]).toEqual(['disk replaced'])
  })
})
