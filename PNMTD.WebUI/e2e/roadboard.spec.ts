import { expect, test, type Page } from '@playwright/test'
import { collectProblems, shot, signIn } from './support'

/**
 * The roadboard (docs/roadboard-plan.md §18): an admin sees Admin → Roadboard with its preview and makes a link on the account page; a
 * phone opens it, connects with the tap, and shows the numbers and the seed's status line; the plan's own day is set; a request that never
 * answers and a lost connection leave the app usable with the bar; a PIN locks it; removed from the admin UI, the phone logs out and its
 * storage is empty.
 */
async function api(page: Page, method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, data?: unknown) {
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    data,
    headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  })
  expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBeTruthy()
  return response.status() === 204 ? null : response.json()
}

test('a phone connects by the tap, never hangs, locks with a PIN, and logs out when removed', async ({
  page,
  browser,
}) => {
  test.setTimeout(240_000)
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1500, height: 1000 })
  await signIn(page)

  // Admin → Roadboard: the elements and the phone-sized preview.
  await page.goto('/pnmt-admin/admin/roadboard')
  await expect(page.getByRole('heading', { level: 1, name: 'Roadboard' })).toBeVisible()
  await expect(
    page.locator('[data-test="road-preview"]').getByRole('region', { name: 'Errors', exact: true }),
  ).toBeVisible()
  await shot(page, 'roadboard-admin')

  // Settings: changed, saved with the tab's Save, still there after a reload; then back.
  await page.getByRole('link', { name: 'Settings', exact: true }).click()
  const ddd = page.locator('#road-ddd')
  await expect(ddd).not.toBeChecked()
  await page.getByText('A connected device may connect further devices').click()
  await expect(page.getByText('Not saved yet.')).toBeVisible()
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText('Not saved yet.')).toHaveCount(0)
  await page.reload()
  await expect(page.locator('#road-ddd')).toBeChecked()
  await shot(page, 'roadboard-admin-settings')
  await page.getByText('A connected device may connect further devices').click()
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText('Not saved yet.')).toHaveCount(0)

  // A text box with the knowledge base's editor, hosts with errors, Cookie and Seraph, and messages to a board (§7.1, §8.4).
  const board = (await api(page, 'POST', '/api/v1/boards', { name: 'E2E road board', columns: 1, from: 'empty' })) as {
    id: string
    name: string
    revision: number
    layout: { look: Record<string, unknown> }
  }
  await api(page, 'PUT', `/api/v1/boards/${board.id}`, {
    name: board.name,
    description: null,
    enabled: true,
    networks: [],
    layout: { ...board.layout, look: { ...board.layout.look, messages: true } },
    revision: board.revision,
  })
  await page.getByRole('link', { name: 'Status page', exact: true }).click()
  await page.getByRole('button', { name: 'Add a text' }).click()
  await expect(page.locator('.road-admin-text')).toBeVisible()
  await shot(page, 'roadboard-admin-text')
  await page.getByRole('button', { name: 'Undo changes' }).first().click()
  type Config = { config: Record<string, unknown> & { elements: Record<string, unknown>[] }; revision: number }
  const before = (await api(page, 'GET', '/api/v1/roadboard/config')) as Config
  await api(page, 'PUT', '/api/v1/roadboard/config', {
    revision: before.revision,
    config: {
      ...before.config,
      elements: [
        {
          id: 'text-e2e001',
          type: 'Text',
          enabled: true,
          title: 'On the road',
          settings: {
            suppressed: false,
            warnings: true,
            messages: false,
            text: '**Keys** in the safe, room 2.\n\n- Call [the office](https://example.com) first\n- `ssh jump` for the VPN\n\n| Who | Phone |\n| --- | --- |\n| Desk | 100 |',
          },
        },
        ...before.config.elements.map((e) =>
          e.type === 'Problems' || e.type === 'Cookie' ? { ...e, enabled: true } : e,
        ),
      ],
      boardMessages: {
        enabled: true,
        boardIds: [board.id],
        kinds: ['Information', 'Warning', 'Maintenance'],
        maxMinutes: 60,
      },
    },
  })
  await page.reload()
  await expect(page.locator('[data-test="road-preview"] .road-md strong')).toHaveText('Keys')
  await shot(page, 'roadboard-admin-elements')
  await page.getByRole('link', { name: 'Settings', exact: true }).click()
  await expect(page.locator('[data-test="road-msg-boards"]')).toContainText('E2E road board')
  await page.getByRole('region', { name: 'Board messages from the roadboard' }).scrollIntoViewIfNeeded()
  await shot(page, 'roadboard-admin-messages')
  await page.getByRole('link', { name: 'Plan page', exact: true }).click()
  await expect(page.getByLabel('Team shows everyone in the plan')).toBeChecked()
  await shot(page, 'roadboard-admin-plan')

  // Account → Security: a one-time link with its QR code.
  await page.goto('/pnmt-admin/account/security')
  await page.getByRole('button', { name: 'Connect a device' }).click()
  const code = page.getByLabel('The link', { exact: true })
  await expect(code).toContainText('/pnmt-road/pnmr_')
  const link = (await code.textContent())!.trim()
  await shot(page, 'roadboard-link')

  // The phone: opening the link connects nothing; the tap does.
  const phoneContext = await browser.newContext({
    viewport: { width: 390, height: 844 },
    hasTouch: true,
    isMobile: true,
  })
  const phone = await phoneContext.newPage()
  const phoneProblems = collectProblems(phone)
  const path = new URL(link).pathname
  // A first visit without a link: nothing but a 404.
  const first = await phoneContext.request.get('/pnmt-road/')
  expect(first.status()).toBe(404)
  await phone.goto(path)
  await expect(phone.getByText('Connect this device to')).toBeVisible()
  await phone.goto(path)
  await expect(phone.getByRole('button', { name: 'Connect this device' })).toBeVisible()
  await phone.getByPlaceholder('e.g. iPhone · Safari').fill('E2E phone')
  await phone.getByRole('button', { name: 'Connect this device' }).click()
  await phone.waitForURL(/\/pnmt-road\/$/)
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()
  await expect(phone.getByRole('status')).toContainText('Planned maintenance')
  await shot(phone, 'roadboard-phone-status')
  // The new elements: the text in Markdown, across the width; Cookie and Seraph; the hosts with errors.
  await expect(phone.getByRole('region', { name: 'On the road' }).locator('.road-md table')).toBeVisible()
  await expect(phone.getByRole('region', { name: 'Cookie and Seraph' })).toBeVisible()
  await expect(phone.getByRole('region', { name: 'Hosts with errors' })).toBeVisible()
  await phone.getByRole('region', { name: 'On the road' }).scrollIntoViewIfNeeded()
  await shot(phone, 'roadboard-phone-elements')

  // A message to the board, and withdrawn again.
  await phone.getByRole('button', { name: /Message to a board/ }).click()
  await expect(phone.getByRole('button', { name: 'E2E road board' })).toHaveAttribute('aria-pressed', 'true')
  await phone.getByRole('button', { name: 'Warning', exact: true }).click()
  await phone.getByLabel('Title').fill('E2E water in the server room')
  await shot(phone, 'roadboard-phone-message')
  await phone.getByRole('button', { name: 'Send', exact: true }).click()
  await expect(phone.getByRole('status').filter({ hasText: 'Sent:' })).toBeVisible()
  const own = phone.locator('.road-list li').filter({ hasText: 'E2E water in the server room' })
  await expect(own).toBeVisible()
  await shot(phone, 'roadboard-phone-message-sent')
  phone.once('dialog', (d) => void d.accept())
  await own.getByRole('button', { name: 'Withdraw' }).click()
  await expect(own).toHaveCount(0)
  await phone.getByRole('button', { name: 'Back' }).click()

  // The plan: my own day, from today on (the e2e admin put into the plan first).
  const me = ((await api(page, 'GET', '/api/v1/auth/me')) as { user: { id: string } }).user
  await api(page, 'PUT', `/api/v1/availability/people/${me.id}`, {
    inPlan: true,
    shortCode: 'EEA',
    color: '#3b59a5',
    planOrder: 99,
  })
  await phone.getByRole('tab', { name: /Plan/ }).click()
  await expect(phone.getByRole('group', { name: 'View' })).toBeVisible()
  // Today, or the next open day when today is closed (a weekend, a holiday).
  await phone.locator('#road-today:not(.closed), #road-today ~ tr.day:not(.closed)').first().getByRole('button').click()
  await phone.getByRole('dialog').locator('.road-types button').first().click()
  await expect(phone.getByRole('dialog').getByText('Saved.')).toBeVisible()
  await phone.getByPlaceholder('Add a note').fill('E2E note')
  await phone.getByRole('dialog').getByRole('button', { name: 'Add', exact: true }).click()
  await expect(phone.getByRole('dialog').getByText('E2E note')).toBeVisible()
  await shot(phone, 'roadboard-phone-day')
  await phone.getByRole('button', { name: 'Close', exact: true }).click()
  // Team is the admin's plan table (§9.2): one's own column first, then the responsible, the fallback, the comment, the notes.
  await phone.getByRole('button', { name: 'Team', exact: true }).click()
  const team = phone.locator('.road-grid.team')
  await expect(team.locator('thead th.c-own')).toHaveText('EEA')
  await expect(team.locator('thead th').filter({ hasText: 'Fallback' })).toBeVisible()
  await expect(team.locator('td.c-notes').filter({ hasText: 'E2E note' }).first()).toBeVisible()
  // The type fills its whole cell, as in the admin's plan.
  await expect(team.locator('td.c-own.typed').first()).toHaveAttribute('style', /background/)
  await phone.locator('#road-today').scrollIntoViewIfNeeded()
  // The table scrolls inside the screen: scrolled down to today, the header row still names the columns.
  await expect(team.locator('thead th.c-own')).toBeInViewport()
  for (const th of await team.locator('thead th').all()) await expect(th).toHaveCSS('position', 'sticky')
  await expect(phone.getByRole('tab', { name: /Plan/ })).toBeInViewport()
  await shot(phone, 'roadboard-phone-team')
  // Team without the others (§9.1): one's own column only.
  const withTeam = (await api(page, 'GET', '/api/v1/roadboard/config')) as Config
  await api(page, 'PUT', '/api/v1/roadboard/config', {
    revision: withTeam.revision,
    config: { ...withTeam.config, plan: { ...(withTeam.config.plan as object), team: false } },
  })
  await phone.getByRole('button', { name: '↑ Earlier' }).first().click()
  await expect(team.locator('thead th.c-person:not(.c-own)')).toHaveCount(0)
  await expect(team.locator('thead th.c-own')).toHaveText('EEA')
  await phone.getByRole('button', { name: 'Later ↓' }).first().click()
  // A desktop window: the whole width, the tabs at the top.
  await phone.setViewportSize({ width: 1440, height: 900 })
  await shot(phone, 'roadboard-desktop-plan')
  await phone.getByRole('tab', { name: /Status/ }).click()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()
  await shot(phone, 'roadboard-desktop-status')
  await phone.setViewportSize({ width: 390, height: 844 })

  // A request that never answers: the page stays usable, and the bar shows within the timeout.
  await phoneContext.route('**/pnmt-road/api/view', () => new Promise(() => {}))
  await phone.reload()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible({ timeout: 1500 })
  await phone.getByRole('button', { name: 'Info & settings' }).click()
  await expect(phone.getByText('Roadboard', { exact: true }).first()).toBeVisible({ timeout: 1000 })
  await expect(phone.locator('.road-bar')).toContainText('No connection', { timeout: 12_000 })
  await shot(phone, 'roadboard-phone-no-connection')
  await phoneContext.unroute('**/pnmt-road/api/view')

  // Offline: the app starts from its own cache, with the last data and the bar.
  await phone.goto('/pnmt-road/')
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()
  await phoneContext.setOffline(true)
  await phone.reload()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()
  await expect(phone.locator('.road-bar')).toContainText('No connection', { timeout: 12_000 })
  await phoneContext.setOffline(false)

  // A PIN: the app starts locked, and the pad unlocks it.
  await phone.goto('/pnmt-road/lock')
  await phone.getByLabel('PIN, 4 digits').fill('4826')
  await phone.getByLabel('The PIN again').fill('4826')
  await phone.getByRole('button', { name: 'Lock this device' }).click()
  await expect(phone.getByText('Saved.')).toBeVisible()
  await phone.goto('/pnmt-road/')
  await expect(phone.getByRole('heading', { name: 'Roadboard locked' })).toBeVisible()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toHaveCount(0)
  await shot(phone, 'roadboard-phone-locked')
  for (const digit of '4826') await phone.getByRole('button', { name: digit, exact: true }).click()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()
  // A design, as the admin UI's: chosen here, kept in this browser.
  await phone.getByRole('button', { name: 'Info & settings' }).click()
  await expect(phone.locator('[data-test="github"]')).toBeVisible()
  await shot(phone, 'roadboard-phone-info')
  await phone.locator('[data-test="design-win95"]').click()
  await expect(phone.locator('.road-app')).toHaveAttribute('style', /--road-bg/)
  await phone.reload()
  // The PIN is set by now: a reload opens locked, in the design.
  await expect(phone.getByRole('heading', { name: 'Roadboard locked' })).toBeVisible()
  await shot(phone, 'roadboard-phone-design-locked')
  for (const digit of '4826') await phone.getByRole('button', { name: digit, exact: true }).click()
  await expect(phone.locator('[data-test="design-win95"]')).toHaveAttribute('aria-pressed', 'true')
  await shot(phone, 'roadboard-phone-design')
  await phone.getByRole('group', { name: 'Design' }).scrollIntoViewIfNeeded()
  await shot(phone, 'roadboard-phone-design-picker')
  // Every box of Info & settings as wide as the others, the design's too.
  const widths = await phone
    .locator('.road-columns > section')
    .evaluateAll((all) =>
      all.map((el) => `${el.querySelector('h2')?.textContent}:${Math.round(el.getBoundingClientRect().width)}`),
    )
  expect(new Set(widths.map((w) => w.split(':')[1])).size, widths.join(', ')).toBe(1)
  await phone.locator('[data-test="design-default"]').click()
  await phone.getByRole('button', { name: 'Back' }).click()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()

  // Lock now, from Info & settings.
  await phone.getByRole('button', { name: 'Info & settings' }).click()
  await phone.locator('[data-test="lock-now"]').click()
  await expect(phone.getByRole('heading', { name: 'Roadboard locked' })).toBeVisible()
  for (const digit of '4826') await phone.getByRole('button', { name: digit, exact: true }).click()
  await expect(phone.getByRole('region', { name: 'Errors', exact: true })).toBeVisible()

  // Removed in the admin UI: the phone logs out and deletes its data.
  const account = (await api(page, 'GET', '/api/v1/account/roadboard')) as { devices: { id: string; name: string }[] }
  const device = account.devices.find((d) => d.name === 'E2E phone')!
  await api(page, 'DELETE', `/api/v1/account/roadboard/devices/${device.id}`)
  await phone.reload()
  await expect(phone.getByText('This device isn’t connected')).toBeVisible({ timeout: 15_000 })
  const left = await phone.evaluate(() => Object.keys(localStorage).filter((k) => k.startsWith('pnmt.road.')))
  expect(left).toEqual([])
  await shot(phone, 'roadboard-phone-removed')

  // Back as the seed made it: its elements, no texts, no messages, no extra board.
  const after = (await api(page, 'GET', '/api/v1/roadboard/config')) as Config
  await api(page, 'PUT', '/api/v1/roadboard/config', {
    revision: after.revision,
    config: {
      ...after.config,
      elements: before.config.elements,
      boardMessages: before.config.boardMessages,
      plan: before.config.plan,
    },
  })
  await api(page, 'DELETE', `/api/v1/boards/${board.id}`)

  expect(problems).toEqual([])
  expect(phoneProblems).toEqual([])
  await phoneContext.close()
})
