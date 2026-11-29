import { expect, test, type Page } from '@playwright/test'
import { api, collectProblems, shot, signIn } from './support'

/**
 * Checklists in the rest of PNMT (docs/checklists-plan.md §8.2, §8.4, §4.4), on the seed's checklists: the board element
 * *Checklists today* on a board of its own, the global search finding a checklist and a day's run of it, the knowledge map around one,
 * and the calendar and an item's history on its page's Runs tab. The board made here goes again.
 */

interface Checklist {
  id: string
  name: string
}

/** The seed's first checklist, as the list gives it (an array, or a page of items). */
async function firstChecklist(page: Page): Promise<Checklist> {
  const list = await api<Checklist[] | { items: Checklist[] }>(page, 'GET', '/api/v1/checklists')
  const items = Array.isArray(list) ? list : list.items
  expect(items.length, 'the seed has checklists').toBeGreaterThan(0)
  return items[0]!
}

const element = (type: string, settings: Record<string, unknown>) => ({
  id: Math.random().toString(16).slice(2, 10).padEnd(8, '0'),
  type,
  title: null,
  showTitle: true,
  height: null,
  settings,
})

test('Checklists today on a board: today’s runs with their state', async ({ page, browser }) => {
  const problems = collectProblems(page)
  await signIn(page)
  const checklist = await firstChecklist(page)
  const created = await api<{ id: string; name: string }>(page, 'POST', '/api/v1/boards', {
    name: `E2E checklists ${Date.now() % 100000}`,
    columns: 1,
    from: 'empty',
  })
  const detail = await api<{ name: string; layout: Record<string, unknown>; revision: number }>(
    page,
    'GET',
    `/api/v1/boards/${created.id}`,
  )
  await api(page, 'PUT', `/api/v1/boards/${created.id}`, {
    name: detail.name,
    enabled: true,
    networks: [],
    layout: {
      ...detail.layout,
      columns: [{ width: 1, elements: [element('ChecklistsToday', { checklistIds: [checklist.id] })] }],
    },
    revision: detail.revision,
  })

  // In the editor's preview, and at the board's URL.
  await page.goto(`/pnmt-admin/boards/${created.id}`)
  await expect(page.locator('[data-test="board-preview"] [data-type="ChecklistsToday"]')).toBeVisible()
  const url = (await api<{ url: string }>(page, 'GET', `/api/v1/boards/${created.id}/url`)).url
  const screen = await (await browser.newContext({ viewport: { width: 1600, height: 900 } })).newPage()
  await screen.goto(url)
  const today = screen.locator('[data-type="ChecklistsToday"]')
  await expect(today).toBeVisible()
  await expect(
    today
      .locator('.mark')
      .or(today.getByText(/No checklists today|Closed today/))
      .first(),
  ).toBeVisible()
  await shot(screen, 'checklists-today-board')
  await screen.context().close()
  await api(page, 'DELETE', `/api/v1/boards/${created.id}`)
  expect(problems).toEqual([])
})

test('the global search finds a checklist and a day’s run of it, and opens them', async ({ page }) => {
  const problems = collectProblems(page)
  await signIn(page)
  const checklist = await firstChecklist(page)
  await page.goto('/pnmt-admin/')
  // The checklist itself, not its assignments' sensors ("Checklist: … · Morning").
  await page.locator('#global-search').fill(checklist.name)
  const option = page
    .getByRole('option')
    .filter({ has: page.locator('[data-kind="checklist"]') })
    .filter({ hasText: checklist.name })
    .first()
  await expect(option).toBeVisible()
  await shot(page, 'checklists-search')
  await option.click()
  await expect(page).toHaveURL(new RegExp(`/operations/checklists/${checklist.id}`))

  // Its newest run, by the checklist's name and the run's day (§8.4).
  const newest = await api<{ items: { id: string; day: string }[] }>(
    page,
    'GET',
    `/api/v1/checklists/runs?checklist=${checklist.id}&pageSize=1`,
  )
  if (newest.items.length) {
    await page.locator('#global-search').fill(`${checklist.name} ${newest.items[0]!.day}`)
    const run = page.getByRole('option').filter({ has: page.locator('[data-kind="checklist-run"]') })
    await expect(run.first()).toBeVisible()
    await run.first().click()
    await expect(page).toHaveURL(/\/operations\/checklists\/runs\/[0-9a-f-]{36}$/)
  }
  expect(problems).toEqual([])
})

test('the knowledge map around a checklist shows it with what it links', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)
  const checklist = await firstChecklist(page)
  await page.goto(`/pnmt-admin/kb/map?focus=checklist:${checklist.id}`)
  const map = page.getByTestId('knowledge-map')
  const node = map.locator(`[data-node="checklist:${checklist.id}"]`)
  await expect(node).toBeVisible()
  await expect(page.getByLabel('Focus', { exact: true })).toContainText(checklist.name)
  await node.click()
  const panel = page.getByRole('complementary').or(page.locator('.map-panel'))
  await expect(panel.getByText('Checklist', { exact: true }).first()).toBeVisible()
  await shot(page, 'checklists-knowledge-map')
  await panel.getByRole('button', { name: 'Open' }).click()
  await expect(page).toHaveURL(new RegExp(`/operations/checklists/${checklist.id}`))
  expect(problems).toEqual([])
})

test('a checklist’s Runs tab: the calendar and each item’s history, each linking to its run', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const checklist = await firstChecklist(page)
  await page.goto(`/pnmt-admin/operations/checklists/${checklist.id}`)
  await page
    .getByRole('tab', { name: 'Runs' })
    .or(page.getByRole('link', { name: 'Runs', exact: true }))
    .first()
    .click()

  const calendar = page.locator('[data-test="checklist-calendar"]')
  await expect(calendar).toBeVisible()
  await expect(calendar.getByRole('list', { name: 'Legend' })).toContainText('Late or with problems')
  await expect(calendar.locator('table.month').first()).toBeVisible()
  const history = page.locator('[data-test="item-history-list"]')
  await expect(history).toBeVisible()
  await expect(history.locator('[data-test="item-history"]').first()).toBeVisible()
  await shot(page, 'checklists-runs-tab')

  // A run of the calendar opens its page.
  const run = calendar.locator('[data-test="calendar-run"]').first()
  if (await run.count()) {
    await run.click()
    await expect(page).toHaveURL(/\/operations\/checklists\/runs\//)
  }

  // Earlier months, then the item history's range.
  await page.goBack()
  await calendar.locator('[data-test="calendar-earlier"]').click()
  await expect(calendar.locator('table.month').first()).toBeVisible()
  await history
    .getByRole('radio', { name: 'A year' })
    .or(history.getByRole('button', { name: 'A year' }))
    .first()
    .click()
  await expect(history.locator('[data-test="item-history"]').first()).toBeVisible()
  expect(problems).toEqual([])
})
