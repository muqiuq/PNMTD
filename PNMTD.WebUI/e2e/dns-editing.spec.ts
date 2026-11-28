import { expect, test, type Page } from '@playwright/test'
import { startFakeDns, type FakeDns } from './fakeDns'
import { collectProblems, shot, signIn } from './support'

/**
 * Editing DNS zones (docs/fix-run1-plan.md §10) on a zone of the test's own, made in the form, checked against a resolver of
 * the test's own (fakeDns.ts), which the key value DNS_SERVERS names while the spec runs: the mismatches first, the answers
 * the zone file lacks under *Not in the zone file*, *All records* folded and remembered; a value and TTL edited where they
 * show; *Add record* filled by *Look up*; the resolvers' answer accepted and an extra answer added behind the warning and
 * its checkbox; a record deleted after its question; every change in the zone file's text, its serial up; and a viewer
 * without any of these controls. The zone has no host, so no DNS sensor joins the dashboard's problems.
 */
// Each edit waits for the check it starts: DnsCheckTask runs every 15 seconds.
test.describe.configure({ mode: 'serial', timeout: 120_000 })

let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

async function api(page: Page, method: 'GET' | 'POST' | 'PUT' | 'DELETE', url: string, data?: unknown) {
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(url, {
    method,
    data,
    headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  })
  expect(response.ok(), `${method} ${url}: ${response.status()} ${await response.text()}`).toBe(true)
  return response.status() === 204 ? null : response.json()
}

const run = Date.now().toString(36)
const zone = `e2e-${run}.test`
const zoneFile = [
  `; ${zone}: the browser tests' zone`,
  `$ORIGIN ${zone}.`,
  '$TTL 3600',
  `@       IN SOA  ns1.${zone}. hostmaster.${zone}. 2026010101 3600 900 1209600 300`,
  '@               IN NS     ns1',
  '@               IN A      192.0.2.10',
  'www             IN A      192.0.2.11',
  'mail            IN A      192.0.2.25',
  '@               IN TXT    "v=spf1 mx -all"',
  '',
].join('\n')

let dns: FakeDns | undefined
let zoneId = ''
/** DNS_SERVERS as it was: put back at the end. */
let servers: { id: string; key: string; value: string; note: string; enabled: boolean } | null = null

test.beforeAll(async () => {
  dns = await startFakeDns()
  dns.set(zone, [
    { type: 'NS', value: `ns1.${zone}` },
    // One more than the zone file has: "Not in the zone file".
    { type: 'A', value: '192.0.2.10' },
    { type: 'A', value: '192.0.2.12' },
    { type: 'TXT', value: 'v=spf1 mx -all' },
  ])
  // Another address than the zone file's: a mismatch.
  dns.set(`www.${zone}`, [{ type: 'A', value: '192.0.2.99' }])
  dns.set(`mail.${zone}`, [{ type: 'A', value: '192.0.2.25' }])
  // Not in the zone file: what *Look up* finds.
  dns.set(`api.${zone}`, [{ type: 'A', value: '192.0.2.30' }])
})

/** What the specs read of a zone (DnsZoneDetail). */
interface Zone {
  zoneFileContent: string
  recordsMatch: boolean
  forceUpdate: boolean
  requiresProcessing: boolean
  lastChecked: string | null
  answersChecked: string | null
  records: { name: string; ignore: boolean }[]
}

/**
 * The zone once DnsCheckTask has read it and asked the resolvers (it runs every 15 seconds). A check clears forceUpdate as it
 * starts and stores its answers, stamped with its start, as it ends: until then the answers are an older check's.
 */
async function checked(page: Page): Promise<Zone> {
  let detail: Zone | undefined
  await expect
    .poll(
      async () => {
        detail = (await api(page, 'GET', `/api/v1/dns-zones/${zoneId}`)) as Zone
        return (
          !detail.forceUpdate &&
          !detail.requiresProcessing &&
          !!detail.lastChecked &&
          !!detail.answersChecked &&
          Date.parse(detail.lastChecked) - Date.parse(detail.answersChecked) < 2_000
        )
      },
      { timeout: 60_000, intervals: [1_000] },
    )
    .toBe(true)
  return detail!
}

const serialOf = (text: string) => Number(/IN SOA\s+\S+\s+\S+\s+(\d+)/.exec(text)![1])
const mismatches = (page: Page) => page.getByRole('table', { name: 'Mismatches' })
const allRecords = (page: Page) => page.getByRole('table', { name: 'All records' })
const extras = (page: Page) => page.getByRole('table', { name: /Not in the zone file/ })

test('a zone made in the form: the mismatches first, the answers it lacks, all records folded', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  // The resolver of the test's own, for the checks and *Look up*.
  const found = await api(page, 'GET', '/api/v1/key-values?search=dns_servers&pageSize=10')
  servers = found.items.find((k: { key: string }) => k.key === 'dns_servers') ?? null
  if (servers) {
    await api(page, 'PUT', `/api/v1/key-values/${servers.id}`, { ...servers, value: '127.0.0.1' })
  } else {
    await api(page, 'POST', '/api/v1/key-values', { key: 'dns_servers', value: '127.0.0.1', note: '', enabled: true })
  }

  await page.goto('/pnmt-admin/dns-zones/new')
  await page.getByRole('textbox', { name: 'Zone file' }).fill(zoneFile)
  await page.getByRole('button', { name: 'Create zone' }).click()
  await expect(page.getByRole('heading', { level: 1, name: zone })).toBeVisible()
  zoneId = /\/dns-zones\/([0-9a-f-]{36})/.exec(page.url())![1]!
  const detail = await checked(page)
  // The SOA is ignored from the start: its serial changes with every edit.
  expect(detail.records.filter((r) => r.ignore).map((r) => r.name)).toEqual([zone])
  await page.reload()

  // §10.1: the one mismatch, with what the resolvers answer.
  await expect(page.locator('#records-title')).toContainText('Mismatches 1')
  await expect(mismatches(page).getByRole('row')).toHaveCount(2)
  const www = mismatches(page).getByRole('row', { name: new RegExp(`www\\.${zone.replace(/\./g, '\\.')}`) })
  await expect(www).toContainText('192.0.2.11')
  await expect(www).toContainText('192.0.2.99')
  // §10.5: the answer the zone file lacks.
  await expect(page.getByRole('heading', { name: /Not in the zone file/ })).toContainText('1')
  await expect(extras(page).getByRole('row', { name: /192\.0\.2\.12/ })).toBeVisible()
  // All records: folded, opened, remembered by the browser.
  const toggle = page.getByRole('button', { name: 'All records (6)' })
  await expect(toggle).toHaveAttribute('aria-expanded', 'false')
  await expect(allRecords(page)).toHaveCount(0)
  await toggle.click()
  await expect(toggle).toHaveAttribute('aria-expanded', 'true')
  await expect(allRecords(page).locator('tbody tr')).toHaveCount(6)
  await expect(allRecords(page).locator('tbody tr.row-muted')).toHaveCount(1)
  // The rows' buttons in view at 1440: the SOA's long value wraps, as the resolvers' values do, instead of pushing them out
  // of the table, and a button's words stay on one line.
  const sideways = await allRecords(page).evaluate((t) => {
    const scroller = t.closest('.p-datatable-table-container')!
    return scroller.scrollWidth - scroller.clientWidth
  })
  expect(sideways, 'All records scrolls sideways').toBeLessThanOrEqual(1)
  const acceptHeight = (await www.getByRole('button', { name: 'Accept the actual value…' }).boundingBox())!.height
  const addHeight = (await extras(page).getByRole('button', { name: 'Add to zone file…' }).boundingBox())!.height
  expect(addHeight, '"Add to zone file…" on one line').toBe(acceptHeight)
  await shot(page, 'dns-zone-first-view')
  await page.reload()
  await expect(page.getByRole('button', { name: 'All records (6)' })).toHaveAttribute('aria-expanded', 'true')
  await page.getByRole('button', { name: 'All records (6)' }).click()
  await page.reload()
  await expect(page.getByRole('button', { name: 'All records (6)' })).toHaveAttribute('aria-expanded', 'false')
})

test('a viewer sees the mismatches, but no control to change the zone', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page, 'viewer')
  await page.goto(`/pnmt-admin/dns-zones/${zoneId}`)
  await expect(page.getByRole('heading', { level: 1, name: zone })).toBeVisible()
  await expect(mismatches(page)).toContainText('192.0.2.99')
  await expect(extras(page)).toContainText('192.0.2.12')
  await page.getByRole('button', { name: 'All records (6)' }).click()
  await expect(allRecords(page).locator('tbody tr')).toHaveCount(6)
  for (const name of ['Add record', 'Check now', 'Edit zone file', 'More actions for the zone']) {
    await expect(page.getByRole('button', { name })).toHaveCount(0)
  }
  await expect(page.getByRole('button', { name: 'Accept the actual value…' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Add to zone file…' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^Delete / })).toHaveCount(0)
  await expect(page.getByRole('button', { name: /^Edit / })).toHaveCount(0)
  await shot(page, 'dns-zone-viewer')
})

test("a record's value and TTL edited where they show, in the zone file's text", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const before = (await checked(page)).zoneFileContent
  await page.goto(`/pnmt-admin/dns-zones/${zoneId}`)
  await page.getByRole('button', { name: 'All records (6)' }).click()
  // The provider has the new address already: the check finds it matching.
  dns!.set(`mail.${zone}`, [{ type: 'A', value: '192.0.2.26' }])

  // The row's value opens its fields: the TTL and the address. Until the next check, the row shows the last answer.
  const mail = `mail.${zone} A`
  const all = allRecords(page)
  await all.getByRole('button', { name: `Edit ${mail}` }).click()
  const row = all.getByRole('row', { name: /^mail\./ })
  await row.getByRole('textbox', { name: 'IPv4 address' }).fill('192.0.2.26')
  await row.getByRole('spinbutton', { name: 'TTL (s)' }).fill('600')
  await shot(page, 'dns-record-editing')
  await all.getByRole('button', { name: `Save ${mail}` }).click()
  await expect(all.getByRole('button', { name: `Edit ${mail}` })).toHaveText('192.0.2.26')
  await expect(row).toContainText('600')

  // The zone file, as its form shows it: that line changed, its comment and the others kept, the serial up.
  await page.getByRole('button', { name: 'Edit zone file' }).click()
  const text = page.getByRole('textbox', { name: 'Zone file' })
  await expect(text).toHaveValue(/^mail\s+600\s+IN\s+A\s+192\.0\.2\.26$/m)
  const after = await text.inputValue()
  expect(after).not.toContain('192.0.2.25')
  expect(after).toContain(`; ${zone}: the browser tests' zone`)
  expect(after).toMatch(/^www\s+IN\s+A\s+192\.0\.2\.11$/m)
  expect(serialOf(after)).toBeGreaterThan(serialOf(before))
  await page.getByRole('button', { name: 'Cancel' }).click()

  // Checked within seconds: the provider's address matches the new one.
  const detail = await checked(page)
  expect(detail.zoneFileContent).toBe(after)
  await page.reload()
  await expect(mismatches(page).locator('tbody tr')).toHaveCount(1)
  await expect(mismatches(page)).not.toContainText('mail.')
})

test('Add record, filled by Look up', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await checked(page)
  await page.goto(`/pnmt-admin/dns-zones/${zoneId}`)
  await page.getByRole('button', { name: 'Add record' }).click()
  const dialog = page.getByRole('dialog', { name: 'Add record' })
  await dialog.getByRole('textbox', { name: 'Name' }).fill('api')
  await expect(dialog).toContainText(`api.${zone}`)
  // The zone's $TTL by default.
  await expect(dialog.getByRole('spinbutton', { name: 'TTL (s)' })).toHaveValue('3600')
  await dialog.getByRole('button', { name: 'Look up' }).click()
  const answer = dialog.getByRole('list', { name: "The resolvers' answer" }).getByRole('listitem')
  await expect(answer).toHaveCount(1)
  await expect(answer).toContainText('192.0.2.30')
  await answer.getByRole('button', { name: 'Use' }).click()
  await expect(dialog.getByRole('textbox', { name: 'IPv4 address' })).toHaveValue('192.0.2.30')
  await shot(page, 'dns-record-add')
  await dialog.getByRole('button', { name: 'Add record' }).click()
  await expect(dialog).toBeHidden()
  await expect(page.getByText(`api.${zone} A added`)).toBeVisible()
  await expect(page.getByRole('button', { name: 'All records (7)' })).toBeVisible()

  const detail = await checked(page)
  expect(detail.zoneFileContent).toMatch(/^api\s+(3600\s+)?IN\s+A\s+192\.0\.2\.30$/m)
  // After the others of its kind's name: at the end here, as no record is named api.
  expect(detail.zoneFileContent.trimEnd().split('\n').at(-1)).toMatch(/^api\s/)
})

test("the resolvers' answer accepted, and the answer the zone file lacks added, each behind the warning and its box", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await checked(page)
  await page.goto(`/pnmt-admin/dns-zones/${zoneId}`)

  // §10.4: the warning in full, both values, and Accept only with the box ticked; Cancel leaves the zone file alone.
  await mismatches(page).getByRole('button', { name: 'Accept the actual value…' }).click()
  const dialog = page.getByRole('dialog', { name: 'Make the resolvers’ answer the reference?' })
  await expect(dialog).toContainText('PNMT trusts the zone file. Accepting writes what the resolvers answer right now')
  await expect(dialog).toContainText("This changes PNMT's zone file only, not the zone at your provider.")
  await expect(dialog.locator('dd').nth(0)).toHaveText(`www.${zone} A`)
  await expect(dialog.locator('dd').nth(1)).toHaveText('192.0.2.11')
  await expect(dialog.locator('dd').nth(2)).toHaveText('192.0.2.99')
  const accept = dialog.getByRole('button', { name: 'Accept the actual value' })
  const box = dialog.getByLabel('I checked that 192.0.2.99 is right.')
  await expect(accept).toBeDisabled()
  await box.check()
  await expect(accept).toBeEnabled()
  await shot(page, 'dns-accept')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(dialog).toBeHidden()
  expect((await api(page, 'GET', `/api/v1/dns-zones/${zoneId}`)).zoneFileContent).toMatch(
    /^www\s+IN\s+A\s+192\.0\.2\.11$/m,
  )
  // Opened again, the box is unticked again.
  await mismatches(page).getByRole('button', { name: 'Accept the actual value…' }).click()
  await expect(box).not.toBeChecked()
  await expect(accept).toBeDisabled()
  await box.check()
  await accept.click()
  await expect(page.getByText(`www.${zone} A: the resolvers' answer accepted`)).toBeVisible()
  await expect(dialog).toBeHidden()
  let detail = await checked(page)
  expect(detail.zoneFileContent).toMatch(/^www\s+IN\s+A\s+192\.0\.2\.99$/m)
  expect(detail.zoneFileContent).not.toContain('192.0.2.11')

  // §10.5: the extra answer, added the same way.
  await page.reload()
  await expect(mismatches(page)).toHaveCount(0)
  await extras(page).getByRole('button', { name: 'Add to zone file…' }).click()
  const add = page.getByRole('dialog', { name: 'Add the resolvers’ answer to the zone file?' })
  await expect(add).toContainText('PNMT trusts the zone file. Adding writes what the resolvers answer right now')
  const addButton = add.getByRole('button', { name: 'Add to zone file' })
  await expect(addButton).toBeDisabled()
  await add.getByLabel('I checked that 192.0.2.12 is right.').check()
  await addButton.click()
  await expect(add).toBeHidden()
  await expect(page.getByText(`${zone} A added to the zone file`)).toBeVisible()
  detail = await checked(page)
  expect(detail.zoneFileContent).toMatch(/^@?\s+(3600\s+)?IN\s+A\s+192\.0\.2\.12$/m)

  // The history says who accepted what.
  await page.reload()
  const history = page.getByRole('region', { name: 'History' })
  await expect(history.getByRole('row', { name: /Answer accepted/ })).toContainText(
    `www.${zone} A: 192.0.2.11 → 192.0.2.99, the resolvers' answer accepted by e2e-admin`,
  )
})

test('a record deleted after its question; then every record matches', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await checked(page)
  await page.goto(`/pnmt-admin/dns-zones/${zoneId}`)
  await page.getByRole('button', { name: 'All records (8)' }).click()

  const remove = allRecords(page).getByRole('button', { name: `Delete api.${zone} A 192.0.2.30` })
  await remove.click()
  const ask = page.getByRole('alertdialog', { name: `Delete api.${zone} A?` })
  await expect(ask).toContainText(
    `PNMT deletes api.${zone} A 192.0.2.30 from its zone file and stops checking it. The zone at your provider stays as it is.`,
  )
  await ask.getByRole('button', { name: 'Cancel' }).click()
  await expect(ask).toBeHidden()
  await expect(remove).toBeVisible()
  expect((await api(page, 'GET', `/api/v1/dns-zones/${zoneId}`)).zoneFileContent).toContain('192.0.2.30')

  await remove.click()
  await ask.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByText(`api.${zone} A deleted`)).toBeVisible()
  await expect(page.getByRole('button', { name: 'All records (7)' })).toBeVisible()
  await expect(remove).toHaveCount(0)

  const detail = await checked(page)
  expect(detail.zoneFileContent).not.toContain('192.0.2.30')
  expect(detail.zoneFileContent).not.toMatch(/^api\s/m)
  // The six records PNMT asks for (the SOA is ignored) as the resolvers answer them.
  expect(detail.recordsMatch).toBe(true)
  await page.reload()
  await expect(page.getByText('All 6 records match')).toBeVisible()
  await expect(page.getByText('· 1 ignored')).toBeVisible()
  await shot(page, 'dns-zone-all-match')

  // The zone deleted again, as a person does.
  await page.getByRole('button', { name: 'More actions for the zone' }).click()
  await page.getByRole('menuitem', { name: 'Delete zone…' }).click()
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'DNS zones' })).toBeVisible()
  await expect(page.getByRole('link', { name: zone })).toHaveCount(0)
  zoneId = ''
})

/** DNS_SERVERS as it was, the zone gone if a test failed, and the resolver closed. */
test.afterAll(async ({ browser }) => {
  const page = await browser.newPage()
  try {
    await signIn(page)
    if (zoneId) await api(page, 'DELETE', `/api/v1/dns-zones/${zoneId}`)
    if (servers) {
      await api(page, 'PUT', `/api/v1/key-values/${servers.id}`, servers)
    } else {
      const found = await api(page, 'GET', '/api/v1/key-values?search=dns_servers&pageSize=10')
      const made = found.items.find((k: { key: string }) => k.key === 'dns_servers')
      if (made) await api(page, 'DELETE', `/api/v1/key-values/${made.id}`)
    }
  } finally {
    await page.close()
    await dns?.close()
  }
})
