import { expect, test, type Locator, type Page } from '@playwright/test'
import { collectProblems, shot, signIn } from './support'

/**
 * MikroTik routers' polls and login warnings (docs/fix-run1-plan.md §6) on the seed's office gateways, polled daily: *Poll every*
 * with its presets in the settings dialog and the Configuration row, and what each poll does on the strip and the Setup tab
 * (geneva); the login warnings saved in the settings, greyed out for WireGuard only (st-gallen); lugano's open login alarm (944)
 * acknowledged on its Events tab, which a viewer sees without a button.
 */
let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

async function openRouter(page: Page, host: string) {
  await page.goto('/pnmt-admin/hosts')
  await page.getByRole('link', { name: host, exact: true }).click()
  await page.getByRole('link', { name: 'router', exact: true }).first().click()
  await expect(page.getByRole('navigation', { name: 'Router pages' })).toBeVisible()
}

const tab = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Router pages' }).getByRole('link', { name })

/** Chooses an option of a PrimeVue Select, and waits for its list to go. */
async function choose(page: Page, select: Locator, option: string | RegExp) {
  await select.click()
  await page.getByRole('option', { name: option, exact: typeof option === 'string' }).click()
  await expect(page.getByRole('listbox')).toHaveCount(0)
}

/** The settings dialog, from the Setup tab. */
async function openSettings(page: Page) {
  await tab(page, 'Setup').click()
  await page.getByRole('button', { name: 'Edit settings…' }).click()
  const dialog = page.getByRole('dialog', { name: 'Settings of router' })
  await expect(dialog).toBeVisible()
  return dialog
}

test("a router's poll: Poll every in its settings and its Configuration row, and what each poll does", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await openRouter(page, 'office-geneva-gw')

  // The strip: the last poll's SSH time, the next poll, that each poll connects over SSH.
  const status = page.getByRole('region', { name: 'Router status' })
  await expect(status).toContainText('took 0.7 s')
  await expect(status).toContainText('Daily · Connects over SSH for each poll')
  await expect(status).toContainText(/Next poll\s*in \d+ (h|d)/)
  await tab(page, 'Setup').click()
  const polling = page.getByLabel('Polling')
  await expect(polling).toContainText('Daily. Connects over SSH for each poll. The last took 0.7 s. Next in')

  // The settings dialog: Poll every first, a day is a custom value; Hourly saved.
  const dialog = await openSettings(page)
  const poll = dialog.getByRole('combobox', { name: 'Poll every' })
  await expect(poll).toHaveText('Custom…')
  await expect(dialog.getByRole('spinbutton', { name: 'Interval' })).toHaveValue('24')
  await expect(dialog.getByRole('combobox', { name: 'Unit' })).toHaveText('hours')
  await poll.click()
  for (const preset of ['Every minute', 'Every 5 minutes', 'Every 15 minutes', 'Hourly', 'Custom…']) {
    await expect(page.getByRole('option', { name: preset, exact: true })).toBeVisible()
  }
  await page.getByRole('option', { name: 'Hourly', exact: true }).click()
  await expect(dialog).toContainText('Connects over SSH for each poll.')
  await shot(page, 'mikrotik-poll-every')
  await dialog.getByRole('button', { name: 'Save' }).click()
  await expect(dialog).toBeHidden()
  await expect(polling).toContainText('Hourly. Connects over SSH for each poll.')
  await expect(status).toContainText('Hourly · Connects over SSH for each poll')

  // The Configuration row: Every 15 minutes, then back to a day as a custom value.
  await tab(page, 'Events').click()
  const config = page.getByRole('region', { name: 'Configuration' })
  await expect(config.getByRole('button', { name: 'Edit Poll every' })).toHaveText(/Hourly/)
  await expect(config).toContainText('Connects over SSH for each poll.')
  await config.getByRole('button', { name: 'Edit Poll every' }).click()
  await choose(page, config.getByRole('combobox', { name: 'Poll every' }), 'Every 15 minutes')
  await config.getByRole('button', { name: 'Save Poll every' }).click()
  await expect(config.getByRole('button', { name: 'Edit Poll every' })).toHaveText(/Every 15 minutes/)
  await expect(status).toContainText('Every 15 minutes · Connects over SSH for each poll')
  await config.getByRole('button', { name: 'Edit Poll every' }).click()
  await choose(page, config.getByRole('combobox', { name: 'Poll every' }), 'Custom…')
  await config.getByRole('spinbutton', { name: 'Interval' }).fill('24')
  await choose(page, config.getByRole('combobox', { name: 'Unit' }), 'hours')
  await config.getByRole('button', { name: 'Save Poll every' }).click()
  await expect(config.getByRole('button', { name: 'Edit Poll every' })).toHaveText(/Daily/)

  await page.reload()
  await expect(config.getByRole('button', { name: 'Edit Poll every' })).toHaveText(/Daily/)
  await expect(status).toContainText('Daily · Connects over SSH for each poll')
})

test("a router's login warnings: saved in its settings, and greyed out for WireGuard only", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await openRouter(page, 'office-st-gallen-gw')
  let dialog = await openSettings(page)
  const level = dialog.getByRole('combobox', { name: 'Raise on logins' })
  await expect(level).toHaveText('Off')
  await expect(dialog.getByRole('checkbox', { name: 'Successful' })).toBeDisabled()
  await choose(page, level, 'Warning')
  await dialog.getByRole('checkbox', { name: 'Successful' }).uncheck()
  await dialog.getByRole('checkbox', { name: 'Telnet' }).uncheck()
  await dialog.getByRole('checkbox', { name: 'FTP' }).uncheck()
  await dialog.getByLabel('Except these accounts').fill('backup')
  await dialog.getByLabel('Except these source networks').fill('10.8.0.0/16\nnot a network')
  await expect(dialog.getByText('Not a network such as 10.8.0.0/16 or 2001:db8::/32: not a network')).toBeVisible()
  await expect(dialog.getByRole('button', { name: 'Save' })).toBeDisabled()
  await dialog.getByLabel('Except these source networks').fill('10.8.0.0/16')
  await expect(dialog).toContainText('A login shows up to one poll interval late')
  await shot(page, 'mikrotik-login-warnings')
  await dialog.getByRole('button', { name: 'Save' }).click()
  await expect(dialog).toBeHidden()

  await page.reload()
  dialog = await openSettings(page)
  await expect(dialog.getByRole('combobox', { name: 'Raise on logins' })).toHaveText('Warning')
  await expect(dialog.getByRole('checkbox', { name: 'Successful' })).not.toBeChecked()
  await expect(dialog.getByRole('checkbox', { name: /^Failed/ })).toBeChecked()
  await expect(dialog.getByRole('checkbox', { name: 'WinBox' })).toBeChecked()
  await expect(dialog.getByRole('checkbox', { name: 'Telnet' })).not.toBeChecked()
  await expect(dialog.getByRole('checkbox', { name: 'FTP' })).not.toBeChecked()
  await expect(dialog.getByLabel('Except these accounts')).toHaveValue('backup')
  await expect(dialog.getByLabel('Except these source networks')).toHaveValue('10.8.0.0/16')
  await dialog.getByRole('button', { name: 'Cancel' }).click()

  // WireGuard only has no log to read: the warnings grey out (with the gateway running, which the stack has not: its info says so).
  await page.route('**/api/v1/system/info', async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, json: { ...(await response.json()), wireGuard: true } })
  })
  await page.reload()
  dialog = await openSettings(page)
  // The mode's Select is named by its value, as PrimeVue's are without an aria-label: found by its id.
  await choose(page, dialog.locator('#mikrotik-mode'), /^WireGuard only/)
  await expect(dialog.getByRole('combobox', { name: 'Raise on logins' })).toBeDisabled()
  await expect(dialog.getByRole('checkbox', { name: 'WinBox' })).toBeDisabled()
  await expect(dialog.getByLabel('Except these accounts')).toBeDisabled()
  await expect(dialog).toContainText("WireGuard only routers have no log: PNMT can't see their logins.")
  await shot(page, 'mikrotik-login-warnings-wireguard-only')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await page.unroute('**/api/v1/system/info')
})

test("a router's login alarm: a viewer sees it without a button, an admin acknowledges it on the Events tab", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page, 'viewer')
  await openRouter(page, 'office-lugano-gw')
  const status = page.getByRole('region', { name: 'Router status' })
  const tag = status.getByRole('link', { name: '1 alarm to acknowledge' })
  await expect(tag).toBeVisible()
  const box = page.getByRole('group', { name: 'To acknowledge' })
  const alarm = box.getByRole('list', { name: 'Open alarms' }).getByRole('listitem')
  await expect(alarm).toContainText('admin logged in from 10.0.4.17 via winbox')
  await expect(alarm).toContainText('944')
  await expect(alarm).toContainText('Login')
  await expect(box.getByRole('button', { name: /^Acknowledge/ })).toHaveCount(0)
  await expect(box.getByText('Acknowledging needs Monitoring: Acknowledge.')).toBeVisible()

  await page.context().clearCookies()
  await signIn(page)
  await openRouter(page, 'office-lugano-gw')
  await expect(tag).toBeVisible()
  await box.getByRole('button', { name: 'Acknowledge: admin logged in from 10.0.4.17 via winbox' }).click()
  const dialog = page.getByRole('dialog', { name: 'Acknowledge this alarm?' })
  await expect(dialog).toContainText('this alarm of office-lugano-gw / router')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(alarm).toHaveCount(1)
  await box.getByRole('button', { name: 'Acknowledge: admin logged in from 10.0.4.17 via winbox' }).click()
  await dialog.getByLabel('A note for the event').fill('the office manager, on site')
  await dialog.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(box.getByText('No open alarms.')).toBeVisible()
  await expect(tag).toHaveCount(0)
  const newest = page.getByRole('region', { name: 'Events', exact: true }).locator('tbody tr').first()
  await expect(newest).toContainText(
    'Acknowledged by Ada Admin (e2e-admin): admin logged in from 10.0.4.17 via winbox; note: the office manager, on site',
  )
  await expect(newest).toContainText('240')
  await box.getByRole('button', { name: 'Ended (1)' }).click()
  await expect(box.getByRole('list', { name: 'Ended alarms' })).toContainText('acknowledged by Ada Admin (e2e-admin)')
  await shot(page, 'mikrotik-alarm-acknowledged')
})
