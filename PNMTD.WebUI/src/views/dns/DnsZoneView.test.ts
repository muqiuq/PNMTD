import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import PrimeVue from 'primevue/config'
import ConfirmationService from 'primevue/confirmationservice'
import ToastService from 'primevue/toastservice'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { api, type S } from '@/api/resources'
import { useSession } from '@/stores/session'
import { mountWithUi } from '@/test/mount'
import DnsZoneView from './DnsZoneView.vue'

/**
 * A zone's page (docs/fix-run1-plan.md §10.1, §10.3 to §10.5): the mismatches alone, the answers the zone file lacks,
 * all records folded and remembered; a row edited in place from the page's zone version; the resolvers' answer accepted
 * only with the box ticked; no edit controls for read-only users.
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
      dns: { ...actual.api.dns, get: vi.fn(), zoneLog: vi.fn(), record: vi.fn(), accept: vi.fn(), addRecord: vi.fn() },
    },
  }
})
const get = vi.mocked(api.dns.get)
const record = vi.mocked(api.dns.record)
const accept = vi.mocked(api.dns.accept)

const row = (r: Partial<S['DnsRecord']>): S['DnsRecord'] => ({
  id: 'mail',
  name: 'mail.example.org',
  recordType: 'A',
  ttl: 3600,
  referenceValue: '203.0.113.25',
  actualValue: '203.0.113.25',
  isMatch: true,
  ignore: false,
  failuresInARow: 0,
  updated: null,
  priority: null,
  actualPriority: null,
  ...r,
})

function zone(records: S['DnsRecord'][], answers: S['DnsAnswerSetItem'][] = []): S['DnsZoneDetail'] {
  return {
    id: 'z1',
    zoneName: 'example.org',
    host: null,
    enabled: true,
    recordsMatch: false,
    requiresProcessing: false,
    forceUpdate: false,
    interval: 3600,
    lastChecked: new Date().toISOString(),
    nextCheck: null,
    zoneFileContent: '',
    records,
    zoneVersion: 'v1',
    defaultTtl: 3600,
    answersChecked: new Date().toISOString(),
    answers,
  }
}

const mismatch = row({
  id: 'www',
  name: 'www.example.org',
  referenceValue: '203.0.113.11',
  actualValue: '203.0.113.99',
  isMatch: false,
})
const ignored = row({
  id: 'txt',
  name: 'example.org',
  recordType: 'TXT',
  referenceValue: 'v=spf1 -all',
  ignore: true,
  isMatch: false,
})
const withExtra: S['DnsAnswerSetItem'][] = [
  {
    name: 'www.example.org',
    recordType: 'A',
    failed: false,
    answers: [
      { value: '203.0.113.99', priority: null, inZoneFile: false, extra: false },
      { value: '203.0.113.12', priority: null, inZoneFile: false, extra: true },
    ],
  },
]

async function open(detail: S['DnsZoneDetail'], rights: Record<string, string> = { Monitoring: 'Edit' }) {
  get.mockResolvedValue(detail)
  vi.mocked(api.dns.zoneLog).mockResolvedValue({ items: [], page: 1, pageSize: 10, totalCount: 0 })
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/dns-zones/:id', name: 'dns-zone', component: DnsZoneView },
      { path: '/:any(.*)*', name: 'any', component: { template: '<div />' } },
    ],
  })
  await router.push('/dns-zones/z1')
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
  const page = mountWithUi(DnsZoneView, {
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
  return page
}

describe("a DNS zone's records", () => {
  beforeEach(() => {
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('shows the mismatches alone, the answers the zone file lacks, and all records folded and remembered', async () => {
    const page = await open(zone([mismatch, row({}), ignored], withExtra))
    const tables = page.findAll('table')
    expect(tables[0]!.attributes('aria-label')).toBe('Mismatches')
    expect(tables[0]!.text()).toContain('203.0.113.99')
    expect(tables[0]!.text()).not.toContain('mail.example.org')
    expect(page.text()).toContain('Not in the zone file')
    expect(tables[1]!.text()).toContain('203.0.113.12')
    const toggle = page.find('button[aria-controls="all-records"]')
    expect(toggle.text()).toBe('All records (3)')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(page.find('#all-records').exists()).toBe(false)

    await toggle.trigger('click')
    expect(toggle.attributes('aria-expanded')).toBe('true')
    const all = page.find('#all-records')
    expect(all.text()).toContain('mail.example.org')
    expect(all.text()).toContain('Ignore')
    expect(all.find('tr.row-muted').text()).toContain('v=spf1 -all')
    expect(localStorage.getItem('pnmt.dns.allRecords')).toBe('open')
    page.unmount()

    const again = await open(zone([row({})]))
    expect(again.find('button[aria-controls="all-records"]').attributes('aria-expanded')).toBe('true')
    again.unmount()
  })

  it('says so when every record matches', async () => {
    const page = await open(zone([row({}), row({ id: 'apex', name: 'example.org' }), ignored]))
    expect(page.text()).toContain('All 2 records match · 1 ignored')
    expect(page.find('table[aria-label="Mismatches"]').exists()).toBe(false)
    page.unmount()
  })

  it('has no edit controls for read-only users', async () => {
    const page = await open(zone([mismatch, row({})], withExtra), { Monitoring: 'View' })
    expect(page.text()).not.toContain('Add record')
    expect(page.text()).not.toContain('Accept the actual value')
    expect(page.text()).not.toContain('Add to zone file')
    expect(page.find('button[aria-label^="Edit "]').exists()).toBe(false)
    expect(page.find('button[aria-label^="Delete "]').exists()).toBe(false)
    page.unmount()
  })

  it("edits a row in place and sends its TTL, value and the page's zone version", async () => {
    record.mockResolvedValue(mismatch)
    const page = await open(zone([mismatch, row({})]))
    await page.find('button[aria-label="Edit www.example.org A"]').trigger('click')
    await flushPromises()
    await page.find('#dns-row-www-ttl').setValue('300')
    await page.find('#dns-row-www-ttl').trigger('blur')
    await page.find('#dns-row-www-value').setValue('203.0.113.99')
    await page.find('button[aria-label="Save www.example.org A"]').trigger('click')
    await flushPromises()
    expect(record).toHaveBeenCalledWith('z1', 'www', { ttl: 300, value: '203.0.113.99', zoneVersion: 'v1' })
    page.unmount()
  })

  it("accepts the resolvers' answer only with the box ticked", async () => {
    accept.mockResolvedValue(zone([row({ id: 'www', name: 'www.example.org', referenceValue: '203.0.113.99' })]))
    const page = await open(zone([mismatch, row({})], withExtra))
    await page
      .findAll('button')
      .find((b) => b.text() === 'Accept the actual value…')!
      .trigger('click')
    await flushPromises()
    expect(document.body.textContent).toContain('PNMT trusts the zone file.')
    expect(document.body.textContent).toContain("This changes PNMT's zone file only, not the zone at your provider.")
    expect(document.body.textContent).toContain('I checked that 203.0.113.99 and 203.0.113.12 are right.')
    const confirmButton = () =>
      page.findAll('button').find((b) => b.text() === 'Accept the actual value' && !b.text().endsWith('…'))!
    expect(confirmButton().attributes('disabled')).toBeDefined()
    await page.find('#dns-accept-confirmed').setValue(true)
    expect(confirmButton().attributes('disabled')).toBeUndefined()
    await confirmButton().trigger('click')
    await flushPromises()
    expect(accept).toHaveBeenCalledWith('z1', {
      name: 'www.example.org',
      type: 'A',
      confirmed: true,
      zoneVersion: 'v1',
      values: ['203.0.113.99', '203.0.113.12'],
    })
    page.unmount()
  })
})
