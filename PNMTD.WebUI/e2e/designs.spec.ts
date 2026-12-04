import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { expect, test, type Page } from '@playwright/test'
import {
  api,
  appearanceDifferences,
  appearanceSnapshot,
  collectProblems,
  shot,
  signIn,
  type AppearanceSnapshot,
} from './support'

/**
 * User designs (docs/user-designs-plan.md §7). Default, the main design, must look exactly as before the feature: its computed
 * variables and styles are compared with a baseline taken from the version before it (e2e/fixtures/default-appearance-*.json,
 * written by E2E_DESIGN_BASELINE=1). The named designs get a smoke test only.
 */

type Scheme = 'light' | 'dark'

interface Captured {
  dashboard: AppearanceSnapshot
  hosts: AppearanceSnapshot
  menu: string[]
}

const baselineMode = process.env.E2E_DESIGN_BASELINE === '1'
const fixture = (scheme: Scheme) => `e2e/fixtures/default-appearance-${scheme}.json`

async function settle(page: Page) {
  await page.evaluate(() => document.fonts.ready.then(() => undefined))
  await page.mouse.move(0, 0)
}

/** The dashboard, the hosts list and the user menu open on it, as Default shows them. */
async function capture(page: Page): Promise<Captured> {
  await page.goto('/pnmt-admin/')
  await expect(page.locator('.panel').first()).toBeVisible()
  await settle(page)
  const dashboard = await appearanceSnapshot(page)
  await page.goto('/pnmt-admin/hosts')
  await expect(page.locator('.p-datatable tbody tr').first()).toBeVisible()
  await page.locator('.user-button').click()
  await expect(page.locator('#user-menu')).toBeVisible()
  await settle(page)
  const hosts = await appearanceSnapshot(page)
  const menu = await page.locator('#user-menu .p-menu-item-label').allInnerTexts()
  await page.keyboard.press('Escape')
  await expect(page.locator('#user-menu')).toBeHidden()
  return { dashboard, hosts, menu }
}

function baseline(scheme: Scheme): Captured {
  return JSON.parse(readFileSync(fixture(scheme), 'utf8')) as Captured
}

/** Every difference from the baseline: the menu may only have gained Design. */
function differences(actual: Captured, scheme: Scheme): string[] {
  const expected = baseline(scheme)
  return [
    ...appearanceDifferences(actual.dashboard, expected.dashboard).map((d) => `dashboard: ${d}`),
    ...appearanceDifferences(actual.hosts, expected.hosts).map((d) => `hosts: ${d}`),
    ...(JSON.stringify(actual.menu.filter((l) => l !== 'Design')) === JSON.stringify(expected.menu)
      ? []
      : [`menu: ${actual.menu.join(', ')} ≠ ${expected.menu.join(', ')}`]),
  ]
}

test.describe('Default appearance baseline', () => {
  test.skip(!baselineMode, 'E2E_DESIGN_BASELINE=1 writes the baseline, on the version before the feature')

  for (const scheme of ['light', 'dark'] as const) {
    test(`writes the ${scheme} baseline`, async ({ page }) => {
      await page.setViewportSize({ width: 1440, height: 900 })
      await page.emulateMedia({ colorScheme: scheme, reducedMotion: 'reduce' })
      await signIn(page)
      const captured = await capture(page)
      expect(captured.dashboard.root.className.includes('pnmt-dark')).toBe(scheme === 'dark')
      if (!existsSync('e2e/fixtures')) mkdirSync('e2e/fixtures', { recursive: true })
      writeFileSync(fixture(scheme), `${JSON.stringify(captured, null, 2)}\n`)
      const missing = [captured.dashboard, captured.hosts].flatMap((s) =>
        Object.entries(s.elements)
          .filter(([, v]) => v === null)
          .map(([k]) => k),
      )
      console.log(
        `${scheme}: ${Object.keys(captured.hosts.variables).length} variables; not on the page: ${missing.join(', ')}`,
      )
    })
  }
})

// --- helpers for the rest ------------------------------------------------------------------------------------------------------

/** Users made here, deleted at the end: a saved design must never reach another spec's users. */
const made: string[] = []

/** A new admin with a password of its own (as e2e-admin, so the pages compare with its baseline), made by e2e-admin on this page. */
async function newUser(page: Page): Promise<{ username: string; password: string }> {
  const username = `e2e-design-${Math.random().toString(36).slice(2, 10)}`
  const created = await api<{ user: { id: string }; temporaryPassword: { password: string } }>(
    page,
    'POST',
    '/api/v1/users',
    {
      username,
      displayName: 'Dana Design',
      isAdmin: true,
      groupIds: [],
    },
  )
  made.push(created.user.id)
  await page.context().clearCookies()
  const login = await page.request.post('/api/v1/auth/login', {
    data: { username, password: created.temporaryPassword.password },
  })
  expect(login.ok(), await login.text()).toBeTruthy()
  const password = `e2e-design-${Math.random().toString(36).slice(2)}-pw`
  await api(page, 'POST', '/api/v1/account/password', {
    currentPassword: created.temporaryPassword.password,
    newPassword: password,
  })
  await page.context().clearCookies()
  return { username, password }
}

async function signInAs(page: Page, username: string, password: string) {
  await page.goto('/pnmt-admin/login')
  await page.getByLabel('Username').fill(username)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('button', { name: 'Later' }).click()
  await page.waitForURL(/\/pnmt-admin\/$/)
}

async function openPicker(page: Page) {
  await page.locator('.user-button').click()
  await page.locator('#user-menu').getByText('Design', { exact: true }).click()
  await expect(page.getByRole('dialog', { name: 'Design' })).toBeVisible()
}

const html = (page: Page) => page.locator('html')

test.afterAll(async ({ browser }, info) => {
  if (!made.length) return
  const page = await browser.newPage({ baseURL: info.project.use.baseURL })
  await signIn(page)
  for (const id of made.splice(0)) await api(page, 'DELETE', `/api/v1/users/${id}`)
  await page.close()
})

// --- Default: exactly as before (§7.1) ---------------------------------------------------------------------------------------

test.describe('Default as before the designs', () => {
  test.skip(baselineMode, 'the baseline is being written')

  test.beforeEach(async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 })
  })

  for (const scheme of ['light', 'dark'] as const) {
    test(`a fresh browser in system ${scheme}`, async ({ page }) => {
      await page.emulateMedia({ colorScheme: scheme, reducedMotion: 'reduce' })
      await signIn(page)
      expect(differences(await capture(page), scheme)).toEqual([])
    })

    const other = scheme === 'light' ? 'dark' : 'light'
    test(`${scheme} chosen in the browser on a ${other} system`, async ({ page }) => {
      await page.addInitScript((theme) => {
        if (!localStorage.getItem('pnmt.preferences'))
          localStorage.setItem('pnmt.preferences', JSON.stringify({ theme }))
      }, scheme)
      await page.emulateMedia({ colorScheme: other, reducedMotion: 'reduce' })
      await signIn(page)
      expect(differences(await capture(page), scheme)).toEqual([])
    })
  }

  test('after the picker: opened and cancelled, designs previewed and cancelled, closed with Esc', async ({ page }) => {
    await page.emulateMedia({ colorScheme: 'light', reducedMotion: 'reduce' })
    await signIn(page)
    await openPicker(page)
    await page.getByRole('button', { name: 'Cancel' }).click()
    await openPicker(page)
    for (const id of ['suse', 'terminal', 'win95', 'default', 'amiga']) {
      await page.locator(`[data-test="design-${id}"]`).click()
      if (id === 'default') await expect(html(page)).not.toHaveAttribute('data-pnmt-design')
      else await expect(html(page)).toHaveAttribute('data-pnmt-design', id)
    }
    await expect(page.locator('[data-test="design-preview"]')).toBeVisible()
    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(html(page)).not.toHaveAttribute('data-pnmt-design')
    await openPicker(page)
    await page.locator('[data-test="design-wtf"]').click()
    await page.keyboard.press('Escape')
    await expect(page.getByRole('dialog', { name: 'Design' })).toBeHidden()
    expect(differences(await capture(page), 'light')).toEqual([])
  })

  test('after saving a design, its counterpart, then Default saved and a reload', async ({ page }) => {
    await page.emulateMedia({ colorScheme: 'dark', reducedMotion: 'reduce' })
    await signIn(page)
    const { username, password } = await newUser(page)
    await signInAs(page, username, password)
    await openPicker(page)
    await page.locator('[data-test="design-ubuntu"]').click()
    await page.locator('[data-test="design-save"]').click()
    await expect(page.getByRole('dialog', { name: 'Design' })).toBeHidden()
    await page.getByRole('button', { name: 'Dark theme' }).click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'solaris-cde')
    await openPicker(page)
    await page.locator('[data-test="design-default"]').click()
    await page.locator('[data-test="design-save"]').click()
    await expect(page.getByRole('dialog', { name: 'Design' })).toBeHidden()
    await page.reload()
    expect(differences(await capture(page), 'dark')).toEqual([])
  })

  test('the sun/moon button, with the design API out of reach: as before, and nothing sent', async ({ page }) => {
    await page.emulateMedia({ colorScheme: 'light', reducedMotion: 'reduce' })
    let sent = 0
    await page.route('**/api/v1/account/design', (route) => {
      sent++
      return route.abort()
    })
    await signIn(page)
    await page.getByRole('button', { name: 'Dark theme' }).click()
    await expect(html(page)).toHaveClass(/pnmt-dark/)
    await page.reload()
    await expect(html(page)).toHaveClass(/pnmt-dark/)
    await page.getByRole('button', { name: 'Light theme' }).click()
    await expect(html(page)).not.toHaveClass(/pnmt-dark/)
    const stored = await page.evaluate(() => JSON.parse(localStorage.getItem('pnmt.preferences') ?? '{}'))
    expect(stored.theme).toBe('light')
    expect(stored).not.toHaveProperty('designFlip')
    expect(differences(await capture(page), 'light')).toEqual([])
    expect(sent).toBe(0)
  })
})

// --- the named designs: a smoke test (§7.4) ----------------------------------------------------------------------------------

test.describe('designs', () => {
  test.skip(baselineMode, 'the baseline is being written')

  test('saved on the account: after a reload, in another browser, its counterpart; never on the sign-in page', async ({
    page,
    browser,
  }, info) => {
    await signIn(page)
    const { username, password } = await newUser(page)
    await signInAs(page, username, password)

    // A failed save keeps the draft; the next one goes through.
    await openPicker(page)
    await page.locator('[data-test="design-suse"]').click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'suse')
    await page.route('**/api/v1/account/design', (route) => route.fulfill({ status: 500, body: '' }))
    await page.locator('[data-test="design-save"]').click()
    await expect(page.locator('[data-test="design-error"]')).toBeVisible()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'suse')
    await page.unroute('**/api/v1/account/design')
    await page.locator('[data-test="design-save"]').click()
    await expect(page.getByRole('dialog', { name: 'Design' })).toBeHidden()

    await page.reload()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'suse')
    const bar = await page.locator('.app-bar').evaluate((e) => getComputedStyle(e).backgroundColor)
    expect(bar).toBe('rgb(12, 50, 44)')

    // The sun/moon button: the counterpart, in this browser only, and back.
    await page.getByRole('button', { name: 'Dark theme' }).click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'terminal')
    await expect(html(page)).toHaveClass(/pnmt-dark/)
    await page.getByRole('button', { name: 'Light theme' }).click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'suse')

    // Cancel shows the saved design again.
    await openPicker(page)
    await page.locator('[data-test="design-amiga"]').click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'amiga')
    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(html(page)).toHaveAttribute('data-pnmt-design', 'suse')
    await expect(page.locator('.user-button')).toBeFocused()

    // Another browser: the same design.
    const other = await browser.newPage({ baseURL: info.project.use.baseURL })
    await signInAs(other, username, password)
    await expect(html(other)).toHaveAttribute('data-pnmt-design', 'suse')
    await other.close()

    // Signed out: Default.
    await page.locator('.user-button').click()
    await page.locator('#user-menu').getByText('Sign out', { exact: true }).click()
    await page.waitForURL(/\/login/)
    await expect(html(page)).not.toHaveAttribute('data-pnmt-design')
  })

  test('each design applies on the dashboard (screenshots for review)', async ({ page }) => {
    const problems = collectProblems(page)
    await page.setViewportSize({ width: 1440, height: 900 })
    await signIn(page)
    await openPicker(page)
    const tiles = page.locator('.design-picker label[data-test^="design-"]')
    await expect(tiles).toHaveCount(21)
    const ids = (
      await tiles.evaluateAll((ls) => ls.map((l) => l.getAttribute('data-test')!.slice('design-'.length)))
    ).filter((id) => id !== 'default')
    for (const id of ids) {
      await page.locator(`[data-test="design-${id}"]`).click()
      await expect(html(page)).toHaveAttribute('data-pnmt-design', id)
      await shot(page, `design-${id}`)
    }
    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(html(page)).not.toHaveAttribute('data-pnmt-design')
    expect(problems).toEqual([])
  })
})
