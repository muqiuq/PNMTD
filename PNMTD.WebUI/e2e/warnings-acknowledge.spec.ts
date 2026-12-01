import { expect, test, type Page } from '@playwright/test'
import type { S } from '@/api/resources'
import { collectProblems, shot, signIn } from './support'

/**
 * The Warning state and acknowledging plain sensors (docs/fix-run1-plan.md §3, §4), on a host of the test's own: a SIMPLE
 * sensor made acknowledgeable in its Configuration box, failing through the sensor API, acknowledged with a note in the
 * dialog (OK, and the event naming the admin); a 954 a warning on the sensor, in its events and among the dashboard's
 * problems, after the failing hosts; the Notification manager's warnings no rule sends, until a rule with *Warnings* on,
 * made in the form, covers the sensor; a viewer, without Monitoring: Acknowledge, with neither the button nor the settings
 * to change; and the same viewer acknowledging, in a group with that level made on Admin → Groups, and changing nothing
 * else. The host and the group are deleted at the end, so the other specs' problem counts and rights stay the seed's.
 */
test.describe.configure({ mode: 'serial' })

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
const hostName = `e2e-warn-${run}`
const ruleName = `e2e-warnings-${run}`
const groupName = `e2e-on-call-${run}`
let hostId = ''
let groupId = ''
let sensorId = ''
let writePath = ''

/** A report through the frozen sensor API, as a script sends it. */
async function report(page: Page, code: number, message: string) {
  const response = await page.request.get(`${writePath}/${code}/${encodeURIComponent(message)}`)
  expect(response.status(), `${code} ${message}`).toBe(200)
}

const configuration = (page: Page) => page.getByRole('region', { name: 'Configuration' })
const toAcknowledge = (page: Page) => page.getByRole('group', { name: 'To acknowledge' })
const headerState = (page: Page) => page.locator('.page-header .status-badge').first()
const unsent = (page: Page) => page.getByRole('region', { name: 'Warnings no rule sends' })

test('a plain sensor made acknowledgeable, failing, and acknowledged with a note', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  hostId = (await api(page, 'POST', '/api/v1/hosts', { name: hostName, enabled: true })).id
  const sensor = await api(page, 'POST', '/api/v1/sensors', {
    hostId,
    type: 'SIMPLE',
    name: 'raid',
    enabled: true,
    ignore: false,
    interval: 0,
    gracePeriod: 0,
  })
  sensorId = sensor.id
  writePath = new URL(sensor.integration.writeUrl.replace('/{code}/{message}', '')).pathname
  expect(writePath).toMatch(/\/event\/[A-Za-z0-9-]+$/)

  // A type that can't be acknowledged (§4.1) has no such rows: a ping of the seed.
  const ping = (await api(page, 'GET', '/api/v1/sensors?type=PING&pageSize=1')).items[0]
  await page.goto(`/pnmt-admin/sensors/${ping.id}`)
  await expect(configuration(page).getByText('Importance', { exact: true })).toBeVisible()
  await expect(configuration(page).getByText('Acknowledgeable', { exact: true })).toHaveCount(0)

  // Off by default; switched on in the Configuration box, its code and message show.
  await page.goto(`/pnmt-admin/sensors/${sensorId}`)
  await expect(page.getByRole('heading', { level: 1, name: 'raid' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Edit Acknowledgeable' })).toHaveText('No')
  await expect(configuration(page).getByText('Acknowledgement code', { exact: true })).toHaveCount(0)
  await page.getByRole('button', { name: 'Edit Acknowledgeable' }).click()
  await page.getByRole('switch', { name: 'Acknowledgeable' }).click()
  await page.getByRole('button', { name: 'Save Acknowledgeable' }).click()
  await expect(page.getByRole('button', { name: 'Edit Acknowledgeable' })).toHaveText('Yes')
  await expect(page.getByRole('button', { name: 'Edit Acknowledgement code' })).toHaveText('201')
  await expect(page.getByRole('button', { name: 'Edit Acknowledgement message' })).toHaveText('Acknowledged')
  await page.reload()
  await expect(page.getByRole('button', { name: 'Edit Acknowledgeable' })).toHaveText('Yes')
  // Nothing to acknowledge yet: no event.
  await expect(toAcknowledge(page)).toHaveCount(0)

  // A failure: Failing, and the box at the top of the Configuration box.
  await report(page, 500, 'RAID degraded')
  await page.reload()
  await expect(headerState(page)).toHaveAttribute('data-status', 'Failing')
  const box = configuration(page).getByRole('group', { name: 'To acknowledge' })
  await expect(box.locator('.status-badge')).toHaveAttribute('data-status', 'Failing')
  await expect(box).toContainText('since')
  await shot(page, 'acknowledge-box')

  // The dialog: what PNMT writes, that it doesn't fix the cause; Cancel changes nothing.
  await box.getByRole('button', { name: 'Acknowledge…' }).click()
  const dialog = page.getByRole('dialog', { name: 'Acknowledge raid?' })
  await expect(dialog).toContainText(`Acknowledge ${hostName} / raid? PNMT writes 201 Acknowledged by you.`)
  await expect(dialog).toContainText('The sensor is OK until its next event; this doesn’t fix the cause.')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(dialog).toBeHidden()
  await expect(headerState(page)).toHaveAttribute('data-status', 'Failing')

  await box.getByRole('button', { name: 'Acknowledge…' }).click()
  await dialog.getByRole('textbox', { name: /A note for the event/ }).fill('disk replaced, rebuilding')
  await shot(page, 'acknowledge-dialog')
  await dialog.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(page.locator('.p-toast-message').getByText('Acknowledged', { exact: true })).toBeVisible()
  await expect(dialog).toBeHidden()
  await expect(headerState(page)).toHaveAttribute('data-status', 'Ok')
  await expect(toAcknowledge(page)).toHaveCount(0)

  // The event names the person, with the note: in the sensor's events, without a reload.
  const events = page.getByRole('region', { name: 'Events' })
  const acknowledged = events.getByRole('row', {
    name: /Acknowledged by Ada Admin \(e2e-admin\): disk replaced, rebuilding/,
  })
  await expect(acknowledged).toBeVisible()
  await expect(acknowledged.locator('.code-tag')).toHaveClass(/tone-ok/)
  await expect(acknowledged.locator('.code-tag')).toContainText('201')
  await shot(page, 'acknowledged')
  const latest = await api(page, 'GET', `/api/v1/sensors/${sensorId}`)
  expect(latest.lastCode).toBe(201)
  expect(latest.lastMessage).toBe('Acknowledged by Ada Admin (e2e-admin): disk replaced, rebuilding')
})

test("a 954 is a warning: on the sensor, among the dashboard's problems, and in what no rule sends", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await report(page, 954, '6 failed logins in 10 minutes')

  await page.goto(`/pnmt-admin/sensors/${sensorId}`)
  await expect(headerState(page)).toHaveAttribute('data-status', 'Warning')
  await expect(headerState(page)).toHaveText('Warning')
  // A warning is a problem to acknowledge too.
  await expect(toAcknowledge(page).locator('.status-badge')).toHaveAttribute('data-status', 'Warning')
  const events = page.getByRole('region', { name: 'Events' })
  const warned = events.getByRole('row', { name: /6 failed logins in 10 minutes/ })
  await expect(warned.locator('.code-tag')).toHaveClass(/tone-warn/)
  await expect(warned.locator('.code-tag')).toContainText('954')
  await shot(page, 'sensor-warning')
  // The events' filters: a warning is neither failed nor OK (§3.1).
  await events.getByRole('button', { name: 'Warning', exact: true }).click()
  await expect(events.locator('tbody tr')).toHaveCount(1)
  await expect(warned).toBeVisible()
  await events.getByRole('button', { name: 'Failed', exact: true }).click()
  await expect(events.getByRole('row', { name: /RAID degraded/ })).toBeVisible()
  await expect(warned).toHaveCount(0)
  await events.getByRole('button', { name: 'OK', exact: true }).click()
  await expect(events.getByRole('row', { name: /Acknowledged by Ada Admin/ })).toBeVisible()
  await expect(warned).toHaveCount(0)

  // The dashboard: the host with its warning, amber, after every failing host.
  await page.goto('/pnmt-admin/')
  // Refresh may reuse a dashboard built up to two seconds before the report.
  await expect
    .poll(
      async () => {
        const [response] = await Promise.all([
          page.waitForResponse((r) => r.url().endsWith('/api/v1/dashboard?fresh=true')),
          page.getByRole('button', { name: 'Refresh' }).click(),
        ])
        expect(response.status()).toBe(200)
        const dashboard: S['Dashboard'] = await response.json()
        return dashboard.problems.find((h) => h.id === hostId)?.sensors.find((s) => s.id === sensorId)?.code
      },
      { message: 'the refreshed dashboard includes the reported sensor code' },
    )
    .toBe(954)
  const host = page.locator('.problems .host').filter({ hasText: hostName })
  await expect(host).toBeVisible()
  await expect(host.locator('.host-line')).toContainText('1 warning')
  await expect(host.locator('.host-line .status-badge')).toHaveAttribute('data-status', 'Warning')
  await expect(host.locator('.sensor .status-badge')).toHaveAttribute('data-status', 'Warning')
  await expect(host.locator('.sensor .code-tag')).toHaveClass(/tone-warn/)
  await expect(host.locator('.sensor .code-tag')).toContainText('954')
  await expect(host.locator('.sensor')).toContainText('6 failed logins in 10 minutes')
  const order = await page
    .locator('.problems .host')
    .evaluateAll((els) =>
      els.map((e) => [
        e.querySelector('.host-name')?.textContent ?? '',
        e.querySelector('.status-badge')?.getAttribute('data-status') ?? '',
      ]),
    )
  const mine = order.findIndex(([name]) => name === hostName)
  expect(mine, 'the host among the problems').toBeGreaterThanOrEqual(0)
  expect(
    order.slice(mine).filter(([, state]) => state === 'Failing'),
    'failing hosts after the warning',
  ).toEqual([])
  await expect(page.getByRole('region', { name: 'Summary', exact: true })).toContainText(/\d+ warning/)
  await host.scrollIntoViewIfNeeded()
  await shot(page, 'dashboard-warning')

  // The Notification manager: no rule with Warnings on covers it.
  await page.goto('/pnmt-admin/notifications?tab=coverage')
  await expect(unsent(page)).toContainText('their warnings reach nobody')
  await expect(unsent(page).getByRole('listitem').filter({ hasText: hostName })).toContainText('raid')
  await shot(page, 'notifications-warnings-unsent')
})

test('a rule with Warnings on, made in the form, sends the warning; switched off, it no longer does', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto('/pnmt-admin/notification-rules/new')
  await page.getByRole('textbox', { name: 'Name', exact: true }).fill(ruleName)
  await page.getByRole('textbox', { name: 'Recipient', exact: true }).fill('oncall@example.com')
  const warnings = page.getByRole('switch', { name: 'Warnings' })
  // Off by default (§3.3.1).
  await expect(warnings).not.toBeChecked()
  await expect(page.getByText(/^Off: a warning \(900–999\) counts as OK for this rule/)).toBeVisible()
  await warnings.click()
  await expect(warnings).toBeChecked()
  await shot(page, 'rule-form-warnings')
  await page.getByRole('button', { name: 'Create rule' }).click()
  await expect(page.getByRole('heading', { level: 1, name: ruleName })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Edit Warnings' })).toHaveText('Yes')
  const ruleId = /\/notification-rules\/([0-9a-f-]{36})/.exec(page.url())![1]!
  expect((await api(page, 'GET', `/api/v1/notification-rules/${ruleId}`)).warnings).toBe(true)

  // Linked to the sensor on its page: its warnings are sent now.
  await page.goto(`/pnmt-admin/sensors/${sensorId}`)
  await page.getByRole('combobox', { name: 'Rule to link' }).click()
  await page.getByRole('option', { name: ruleName }).click()
  await page.getByRole('button', { name: 'Link', exact: true }).click()
  await expect(page.getByRole('region', { name: 'Notifications' }).getByRole('link', { name: ruleName })).toBeVisible()
  await page.goto('/pnmt-admin/notifications?tab=coverage')
  await expect(page.getByRole('region', { name: 'Sensors no rule covers' })).toBeVisible()
  await expect(page.getByRole('listitem').filter({ hasText: hostName })).toHaveCount(0)

  // Off in the rule's page, saved: the warning reaches nobody again.
  await page.goto(`/pnmt-admin/notification-rules/${ruleId}`)
  await page.getByRole('button', { name: 'Edit Warnings' }).click()
  await page.getByRole('switch', { name: 'Warnings' }).click()
  await page.getByRole('button', { name: 'Save Warnings' }).click()
  await expect(page.getByRole('button', { name: 'Edit Warnings' })).toHaveText('No')
  await page.reload()
  await expect(page.getByRole('button', { name: 'Edit Warnings' })).toHaveText('No')
  await page.goto('/pnmt-admin/notifications?tab=coverage')
  await expect(unsent(page).getByRole('listitem').filter({ hasText: hostName })).toContainText('raid')

  await page.goto(`/pnmt-admin/notification-rules/${ruleId}`)
  await page.getByRole('button', { name: 'More actions for the rule' }).click()
  await page.getByRole('menuitem', { name: 'Delete rule…' }).click()
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Notification rules' })).toBeVisible()
  await expect(page.getByRole('link', { name: ruleName })).toHaveCount(0)
})

test('a viewer sees the warning, but neither Acknowledge… nor the settings to change', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page, 'viewer')
  await page.goto(`/pnmt-admin/sensors/${sensorId}`)
  await expect(headerState(page)).toHaveAttribute('data-status', 'Warning')
  await expect(configuration(page).getByText('Acknowledgeable', { exact: true })).toBeVisible()
  await expect(toAcknowledge(page)).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Acknowledge…' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Edit Acknowledgeable' })).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Edit Acknowledgement code' })).toHaveCount(0)
  await shot(page, 'acknowledge-viewer')
  // Nor through the API: Monitoring: Acknowledge.
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const refused = await page.request.post(`/api/v1/sensors/${sensorId}/acknowledge`, {
    data: { note: null, confirmed: true },
    headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  })
  expect(refused.status()).toBe(403)
})

test('a group with Monitoring: Acknowledge, made on Admin → Groups: its member acknowledges, and changes nothing', async ({
  browser,
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/groups')
  await page.getByRole('button', { name: 'New group' }).click()
  const create = page.getByRole('dialog', { name: 'New group' })
  await create.getByRole('textbox', { name: 'Name' }).fill(groupName)
  await create.getByRole('button', { name: 'Create group' }).click()
  await expect(page.getByRole('heading', { level: 1, name: groupName })).toBeVisible()
  groupId = /\/admin\/groups\/([0-9a-f-]{36})/.exec(page.url())![1]!

  // Monitoring's levels (§4.2): Acknowledge between Details and Edit, with what it allows.
  const monitoring = page
    .getByRole('row')
    .filter({ has: page.getByRole('rowheader', { name: 'Monitoring', exact: true }) })
  await expect(monitoring.getByRole('button')).toHaveText(['None', 'View', 'Details', 'Acknowledge', 'Edit'])
  await monitoring.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(monitoring).toContainText(
    'Details, plus acknowledging sensors and their alarms: it ends their open problem and changes nothing about the sensor. Includes View and Details.',
  )
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText(`${groupName} saved`)).toBeVisible()
  await page.getByRole('combobox', { name: 'User to add' }).click()
  await page.getByRole('option', { name: 'e2e-viewer (Vera Viewer)' }).click()
  await page.getByRole('button', { name: 'Add', exact: true }).click()
  await expect(page.getByRole('region', { name: /^Members/ })).toContainText('e2e-viewer')
  await shot(page, 'group-acknowledge')

  // The viewer, now on call: Acknowledge…, but still no setting to change.
  const context = await browser.newContext()
  const viewer = await context.newPage()
  const viewerProblems = collectProblems(viewer)
  await viewer.setViewportSize({ width: 1440, height: 1000 })
  await signIn(viewer, 'viewer')
  await viewer.goto(`/pnmt-admin/sensors/${sensorId}`)
  await expect(headerState(viewer)).toHaveAttribute('data-status', 'Warning')
  await expect(viewer.getByRole('button', { name: 'Edit Acknowledgeable' })).toHaveCount(0)
  await expect(viewer.getByRole('button', { name: 'Edit Name' })).toHaveCount(0)
  await toAcknowledge(viewer).getByRole('button', { name: 'Acknowledge…' }).click()
  const dialog = viewer.getByRole('dialog', { name: 'Acknowledge raid?' })
  await dialog.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(headerState(viewer)).toHaveAttribute('data-status', 'Ok')
  // Without a note: the name alone.
  await expect(
    viewer
      .getByRole('region', { name: 'Events' })
      .getByRole('row', { name: /Acknowledged by Vera Viewer \(e2e-viewer\)$/ }),
  ).toBeVisible()
  await shot(viewer, 'acknowledged-by-on-call')
  await context.close()
  expect(viewerProblems).toEqual([])

  // The group deleted again, after its question.
  await page.getByRole('button', { name: 'Delete…' }).click()
  await page
    .getByRole('alertdialog', { name: `Delete ${groupName}?` })
    .getByRole('button', { name: 'Delete group' })
    .click()
  await expect(page.getByRole('heading', { level: 1, name: 'Groups' })).toBeVisible()
  await expect(page.getByRole('link', { name: groupName })).toHaveCount(0)
  groupId = ''
})

test('the host deleted again, with its sensor', async ({ page }) => {
  await signIn(page)
  await page.goto(`/pnmt-admin/hosts/${hostId}`)
  await expect(page.getByRole('heading', { level: 1, name: hostName })).toBeVisible()
  await page.getByRole('button', { name: 'More actions for the host' }).click()
  await page.getByRole('menuitem', { name: 'Delete host…' }).click()
  await expect(page.getByText(/Its 1 sensors? and \d+ events/)).toBeVisible()
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Hosts' })).toBeVisible()
  hostId = ''
})

/** What a failed test left: the host off the dashboard, the rule and the group gone. */
test.afterAll(async ({ browser }) => {
  const page = await browser.newPage()
  try {
    await signIn(page)
    if (hostId) await api(page, 'DELETE', `/api/v1/hosts/${hostId}`)
    if (groupId) await api(page, 'DELETE', `/api/v1/groups/${groupId}`)
    const rules = await api(page, 'GET', `/api/v1/notification-rules?search=${ruleName}&pageSize=10`)
    for (const rule of rules.items.filter((r: { name: string }) => r.name === ruleName)) {
      await api(page, 'DELETE', `/api/v1/notification-rules/${rule.id}`)
    }
  } finally {
    await page.close()
  }
})
