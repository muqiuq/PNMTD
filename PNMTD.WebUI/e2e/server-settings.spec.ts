import { expect, test, type Locator, type Page } from '@playwright/test'
import { collectProblems, shot, signIn } from './support'

/**
 * A server's Settings tab (docs/fix-run1-plan.md §5.3 to §5.5) and Admin → Servers → Defaults (§5.7) on the seed's servers: the
 * conditions, the login warnings and (Linux) the OS update switches saved on pve-01 and there after a reload; Windows' own kinds;
 * the Windows defaults saved, previewed and applied to both Windows servers; and what a viewer sees: the tab read only, no Defaults.
 */
let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

async function openServer(page: Page, host: string, sensor: 'Linux' | 'Windows') {
  await page.goto('/pnmt-admin/hosts')
  await page.getByRole('link', { name: host, exact: true }).click()
  await page.getByRole('link', { name: sensor, exact: true }).first().click()
  await expect(page.getByRole('navigation', { name: 'Server pages' })).toBeVisible()
}

const tab = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Server pages' }).getByRole('link', { name: new RegExp(`^${name}`) })

/** Chooses an option of a PrimeVue Select, and waits for its list to go (the next Select's has the same options). */
async function choose(page: Page, select: Locator, option: string) {
  await select.click()
  await page.getByRole('option', { name: option, exact: true }).click()
  await expect(select).toHaveText(option)
  await expect(page.getByRole('listbox')).toHaveCount(0)
}

/** Types a number into a PrimeVue InputNumber, which takes it when the field is left. */
async function number(field: Locator, value: number) {
  await field.fill(String(value))
  await field.press('Tab')
}

const xsrf = async (page: Page) => (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''

test("a Linux server's conditions, logins and OS updates saved, and still there after a reload", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await openServer(page, 'pve-01', 'Linux')
  await tab(page, 'Settings').click()
  await expect(page).toHaveURL(/\/settings$/)

  // Conditions: a failure, a warning after 30 days, another threshold; each row's codes.
  const conditions = page.getByRole('region', { name: 'Conditions' })
  const save = conditions.getByRole('button', { name: 'Save' })
  await expect(save).toBeDisabled()
  await expect(conditions.getByRole('row', { name: /^Bursts of failed logins/ })).toContainText('464')
  await expect(conditions.getByRole('row', { name: /^Bursts of failed logins/ })).toContainText('964')
  await expect(conditions.getByRole('row', { name: /^Bursts of failed logins/ })).toContainText('when acknowledged')
  await expect(conditions.getByRole('row', { name: /^Security updates pending/ })).toContainText(
    'while they are pending',
  )
  await choose(page, conditions.getByRole('combobox', { name: 'Critical entries' }), 'Failure')
  await choose(page, conditions.getByRole('combobox', { name: 'Security updates pending' }), 'Warning')
  await number(conditions.getByLabel('Days pending'), 30)
  await number(conditions.getByLabel('Failed logins in 10 minutes'), 15)
  await save.click()
  await expect(page.getByText('Saved').first()).toBeVisible()
  await expect(save).toBeDisabled()

  // Logins: on as a warning, failed ones only, sudo too, admins only, with exceptions; a bad network is refused first.
  const logins = page.getByRole('region', { name: /^Logins/ })
  await expect(logins.getByRole('checkbox', { name: 'Successful logins' })).toBeDisabled()
  await choose(page, logins.getByRole('combobox', { name: 'Raise on logins' }), 'Warning')
  await logins.getByRole('checkbox', { name: 'Successful logins' }).uncheck()
  await expect(logins.getByRole('checkbox', { name: /^Network/ })).toHaveCount(0)
  await logins.getByRole('checkbox', { name: /^Elevation/ }).check()
  await logins.getByRole('radio', { name: 'Admins only' }).check()
  await logins.getByLabel('Except these accounts').fill('backup\nmonitor')
  await logins.getByLabel('Except these source networks').fill('10.8.0.0/33')
  await expect(logins.getByText('Not a network such as 10.8.0.0/16 or 2001:db8::/32: 10.8.0.0/33')).toBeVisible()
  await expect(logins.getByRole('button', { name: 'Save' })).toBeDisabled()
  await logins.getByLabel('Except these source networks').fill('10.8.0.0/16')
  await logins.getByRole('button', { name: 'Save' }).click()
  await expect(logins.getByRole('button', { name: 'Save' })).toBeDisabled()

  // OS updates (Servers: Manage): 467 off; its row in the conditions follows.
  const os = page.getByRole('region', { name: 'OS updates', exact: true })
  await os.getByRole('checkbox', { name: /^467 for a failed upgrade/ }).uncheck()
  await os.getByRole('button', { name: 'Save' }).click()
  await expect(os.getByRole('button', { name: 'Save' })).toBeDisabled()
  await expect(conditions.getByRole('row', { name: /^Failed upgrade/ })).toContainText('Off')
  await shot(page, 'server-settings-linux')

  await page.reload()
  await expect(conditions.getByRole('combobox', { name: 'Critical entries' })).toHaveText('Failure')
  await expect(conditions.getByRole('combobox', { name: 'Security updates pending' })).toHaveText('Warning')
  await expect(conditions.getByLabel('Days pending')).toHaveValue('30')
  await expect(conditions.getByLabel('Failed logins in 10 minutes')).toHaveValue('15')
  await expect(conditions.getByRole('combobox', { name: 'Bursts of failed logins' })).toHaveText('Warning')
  await expect(logins.getByRole('combobox', { name: 'Raise on logins' })).toHaveText('Warning')
  await expect(logins.getByRole('checkbox', { name: 'Successful logins' })).not.toBeChecked()
  await expect(logins.getByRole('checkbox', { name: /^Failed logins/ })).toBeChecked()
  await expect(logins.getByRole('checkbox', { name: /^Remote/ })).toBeChecked()
  await expect(logins.getByRole('checkbox', { name: /^Elevation/ })).toBeChecked()
  await expect(logins.getByRole('checkbox', { name: /^File transfer/ })).not.toBeChecked()
  await expect(logins.getByRole('radio', { name: 'Admins only' })).toBeChecked()
  await expect(logins.getByLabel('Except these accounts')).toHaveValue('backup\nmonitor')
  await expect(logins.getByLabel('Except these source networks')).toHaveValue('10.8.0.0/16')
  await expect(os.getByRole('checkbox', { name: /^467 for a failed upgrade/ })).not.toBeChecked()
  await expect(os.getByRole('checkbox', { name: /^466 while a pending update/ })).toBeChecked()
  await expect(conditions.getByRole('row', { name: /^Failed upgrade/ })).toContainText('Off')

  // A Windows server: its kinds (network, no elevation of its own), its codes, and no OS updates.
  await openServer(page, 'app-04', 'Windows')
  await tab(page, 'Settings').click()
  await expect(conditions.getByRole('row', { name: /^Bursts of failed logins/ })).toContainText('954')
  await expect(conditions.getByRole('row', { name: /^Security updates pending/ })).toHaveCount(0)
  await expect(logins.getByRole('checkbox', { name: /^Network/ })).toBeVisible()
  await expect(os).toHaveCount(0)
  await expect(page.getByText('What this server allows PNMT')).toBeVisible()
})

test('Admin → Servers → Defaults: the Windows defaults saved, previewed and applied to existing servers', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/servers')
  await page.getByRole('navigation', { name: 'Servers', exact: true }).getByRole('link', { name: 'Defaults' }).click()
  await expect(page).toHaveURL(/\/admin\/servers\/defaults$/)
  const column = (platform: string) =>
    page.locator('.column').filter({ has: page.getByRole('heading', { name: `${platform} servers` }) })
  const windows = column('Windows')
  const linux = column('Linux')
  await expect(linux.getByRole('region', { name: 'OS updates' })).toBeVisible()
  await expect(windows.getByRole('region', { name: 'OS updates' })).toHaveCount(0)
  await expect(windows.getByRole('combobox', { name: 'Bursts of failed logins' })).toHaveText('Warning')
  await expect(windows.getByRole('combobox', { name: 'Critical entries' })).toHaveText('Off')

  // Saved, and there after a reload, with who changed it.
  await choose(page, windows.getByRole('combobox', { name: 'Critical entries' }), 'Warning')
  await windows.getByRole('region', { name: 'Conditions' }).getByRole('button', { name: 'Save' }).click()
  await expect(windows.getByText(/^changed .* by e2e-admin$/)).toBeVisible()
  await page.reload()
  await expect(windows.getByRole('combobox', { name: 'Critical entries' })).toHaveText('Warning')
  await expect(linux.getByRole('combobox', { name: 'Critical entries' })).toHaveText('Off')
  await shot(page, 'server-defaults')

  // Apply to existing servers…: nothing before a preview; the conditions alone, to every Windows server.
  await windows.getByRole('button', { name: 'Apply to existing servers…' }).click()
  const dialog = page.getByRole('dialog', { name: 'Apply the Windows defaults to existing servers' })
  await expect(dialog.getByRole('checkbox', { name: 'OS updates' })).toHaveCount(0)
  await expect(dialog.getByRole('button', { name: 'Apply', exact: true })).toBeDisabled()
  await dialog.getByRole('checkbox', { name: 'Logins' }).uncheck()
  await dialog.getByRole('button', { name: 'Preview' }).click()
  await expect(dialog).toContainText('2 of 2 servers change.')
  const changes = dialog.getByRole('list', { name: 'What changes' })
  await expect(changes.getByRole('link', { name: 'backup-srv / Windows' })).toBeVisible()
  await expect(changes.getByRole('link', { name: 'app-04 / Windows' })).toBeVisible()
  await expect(changes).toContainText('Critical entries: Off → Warning')
  await shot(page, 'server-defaults-preview')

  // A change of the choices needs a new preview.
  await dialog.getByRole('checkbox', { name: 'Logins' }).check()
  await expect(dialog).toContainText('The choices changed since the preview: preview again.')
  await expect(dialog.getByRole('button', { name: /^Apply/ })).toBeDisabled()
  await dialog.getByRole('checkbox', { name: 'Logins' }).uncheck()
  await dialog.getByRole('button', { name: 'Apply to 2 servers' }).click()
  await expect(dialog).toBeHidden()

  // Both have it now: a server's Settings tab, and the next preview finds nothing to change.
  await windows.getByRole('button', { name: 'Apply to existing servers…' }).click()
  await dialog.getByRole('checkbox', { name: 'Logins' }).uncheck()
  await dialog.getByRole('button', { name: 'Preview' }).click()
  await expect(dialog).toContainText('None of the 2 servers changes: they have these settings already.')
  await expect(dialog.getByRole('button', { name: /^Apply/ })).toBeDisabled()
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await openServer(page, 'app-04', 'Windows')
  await tab(page, 'Settings').click()
  await expect(page.getByRole('combobox', { name: 'Critical entries' })).toHaveText('Warning')
})

test('a viewer: the Settings tab read only, and neither Defaults nor their API', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page, 'viewer')
  await openServer(page, 'web-01', 'Linux')
  await tab(page, 'Settings').click()
  await expect(page.getByText('Bursts of failed logins')).toBeVisible()
  await expect(page.getByRole('combobox', { name: 'Bursts of failed logins' })).toBeDisabled()
  await expect(page.getByLabel('Failed logins in 10 minutes')).toBeDisabled()
  await expect(page.getByRole('combobox', { name: 'Raise on logins' })).toBeDisabled()
  await expect(page.getByLabel('Except these source networks')).toBeDisabled()
  await expect(page.getByRole('button', { name: 'Save' })).toHaveCount(0)
  await expect(page.getByRole('region', { name: 'OS updates', exact: true })).toHaveCount(0)
  await expect(page.getByText('What this server allows PNMT')).toBeVisible()
  await shot(page, 'server-settings-viewer')
  const sensorId = page.url().match(/sensors\/([0-9a-f-]{36})/)![1]
  const settings = await page.request.get(`/api/v1/agents/servers/${sensorId}/settings`)
  expect(settings.status()).toBe(200)
  const put = await page.request.put(`/api/v1/agents/servers/${sensorId}/settings`, {
    data: await settings.json(),
    headers: { 'X-XSRF-TOKEN': await xsrf(page) },
  })
  expect(put.status()).toBe(403)

  // No Admin → Servers, so no Defaults: the page sends a viewer to the dashboard, and the API refuses.
  await page.goto('/pnmt-admin/admin/servers/defaults')
  await page.waitForURL(/\/pnmt-admin\/$/)
  expect((await page.request.get('/api/v1/agents/defaults')).status()).toBe(403)
})
