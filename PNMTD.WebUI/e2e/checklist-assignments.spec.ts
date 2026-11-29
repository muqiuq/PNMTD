import { expect, test, type Page } from '@playwright/test'
import { api, collectProblems, shot, signIn } from './support'

/**
 * Checklists' assignments and days (docs/checklists-plan.md §6 to §8, §15) on the seed: Morning check, Evening check and Server room
 * weekly, assigned to the day's responsible and the first admin, with 30 days of runs and today's morning run open. An assignment made
 * for the day's responsible; Today with the seeded run; the Log with a handover note; the plan's day marks; the assignment's sensor
 * on PNMT's host; the assignee without a right seeing Checklists, the dashboard line and their run; a viewer's view with
 * Checklists: View.
 */
interface DayRun {
  id: string
  checklistId: string
  checklistName: string
  assignmentName: string | null
  date: string | null
  state: string
}
interface Today {
  date: string
  mine: DayRun[]
  everyone: DayRun[] | null
  startable: { id: string; name: string }[] | null
}
interface Assignment {
  id: string
  name: string
  sensor: { id: string; hostName: string } | null
}

async function today(page: Page): Promise<Today> {
  return api<Today>(page, 'GET', '/api/v1/checklists/today')
}

async function checklist(page: Page, name: string): Promise<string> {
  const id = (await today(page)).startable?.find((c) => c.name === name)?.id
  expect(id, `the seed's ${name}`).toBeTruthy()
  return id!
}

test('Today shows the seeded open run, and an assignment is made for the day’s responsible', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)
  const t = await today(page)
  expect(
    t.everyone?.some((r) => r.checklistName === 'Morning check' && r.state === 'Open'),
    'the seed opens today’s morning run',
  ).toBe(true)

  await page.goto('/pnmt-admin/operations/checklists')
  await expect(page.getByRole('heading', { level: 1, name: 'Checklists' })).toBeVisible()
  const everyone = page.getByRole('table', { name: 'Every run of today' })
  await expect(everyone.locator('tr', { hasText: 'Morning check · Morning' })).toContainText('Open')
  await expect(page.getByRole('list', { name: 'Checklists to start' })).toContainText('Server room weekly')
  await shot(page, 'checklists-today')

  // A new assignment of the walk, for the day's responsible at 13:00 on workdays.
  const walk = await checklist(page, 'Server room weekly')
  await page.goto(`/pnmt-admin/operations/checklists/${walk}`)
  const list = page.getByRole('region', { name: 'Assignments' })
  await expect(list.getByRole('list', { name: 'Assignments' })).toContainText('Weekly walk')
  await list.getByRole('button', { name: 'New' }).click()
  const dialog = page.getByRole('dialog', { name: 'New assignment' })
  await dialog.getByLabel('Name').fill('E2E midday')
  await dialog.getByRole('combobox', { name: 'When' }).click()
  await page.getByRole('option', { name: 'At a time' }).click()
  await dialog.getByLabel('Time').fill('13:00')
  await expect(dialog).toContainText('13:00 on Mon–Fri')
  await dialog.getByRole('button', { name: 'Save' }).click()
  await expect(dialog).toHaveCount(0)
  const item = list.getByRole('listitem').filter({ hasText: 'E2E midday' })
  await expect(item).toContainText('13:00 on Mon–Fri, due in 60 min')
  await expect(item).toContainText("The day's responsible")
  await expect(item).toContainText('Next')
  await shot(page, 'checklists-assignments')
  const made = (await api<Assignment[]>(page, 'GET', `/api/v1/checklists/${walk}/assignments`)).find(
    (a) => a.name === 'E2E midday',
  )!
  await api(page, 'DELETE', `/api/v1/checklists/${walk}/assignments/${made.id}`)
  expect(problems).toEqual([])
})

test('the Log with its handover notes, and the plan’s day marks', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)
  await page.goto('/pnmt-admin/operations/checklists/log')
  const log = page.getByRole('list', { name: 'The shift log' })
  await expect(log.getByText('Handover note').first()).toBeVisible()
  await expect(log.locator('blockquote').first()).not.toBeEmpty()
  await expect(log).toContainText('Responsible:')
  await expect(page.getByRole('link', { name: 'CSV' })).toHaveAttribute(
    'href',
    /\/api\/v1\/checklists\/log\/export\.csv\?from=/,
  )
  await shot(page, 'checklists-log')

  // The availability plan: the day's runs of the day's responsible as marks, each a link to its run.
  await page.goto('/pnmt-admin/admin/availability')
  const grid = page.getByRole('region', { name: 'The plan' })
  const mark = grid.getByRole('link', { name: /^Morning check \(Morning\): / }).first()
  await expect(mark).toBeVisible()
  await shot(page, 'checklists-plan-marks')
  await mark.click()
  await page.waitForURL(/\/operations\/checklists\/runs\/[0-9a-f-]{36}$/)

  // The Status tab: the runs against the days as the responsible.
  await page.goto('/pnmt-admin/admin/availability/status')
  await expect(page.getByRole('table', { name: 'Checklists done' })).toBeVisible()
  expect(problems).toEqual([])
})

test('the assignment’s sensor on PNMT’s host, made and kept by it', async ({ page }) => {
  test.setTimeout(150_000)
  await signIn(page)
  const morning = await checklist(page, 'Morning check')
  // The scheduler's round, every minute from 20 seconds after the start, makes the sensors.
  let sensor: Assignment['sensor'] = null
  await expect
    .poll(
      async () => {
        const list = await api<Assignment[]>(page, 'GET', `/api/v1/checklists/${morning}/assignments`)
        sensor = list.find((a) => a.name === 'Morning')?.sensor ?? null
        return sensor?.hostName ?? null
      },
      { timeout: 120_000, intervals: [5_000] },
    )
    .toBe('PNMT')
  await page.goto(`/pnmt-admin/operations/checklists/${morning}`)
  await page.getByRole('region', { name: 'Assignments' }).getByRole('link', { name: 'PNMT' }).click()
  await page.waitForURL(new RegExp(`/sensors/${sensor!.id}`))
  await expect(page.getByText('Checklist · made by its assignment')).toBeVisible()
  await expect(page.getByText('Follows the checklist and its assignment.')).toBeVisible()
  await shot(page, 'checklists-sensor')
})

test('the assignee without a right sees Checklists, the dashboard line and their run', async ({ page, browser }) => {
  test.setTimeout(120_000)
  await signIn(page)
  const walk = await checklist(page, 'Server room weekly')
  const users = await api<{ items: { id: string; username: string }[] }>(
    page,
    'GET',
    '/api/v1/users?search=e2e-viewer&pageSize=5',
  )
  const viewerId = users.items.find((u) => u.username === 'e2e-viewer')!.id
  // A run of the viewer's that is open now: a time two minutes ago in PNMT's zone, every day.
  const zone = (await api<{ timeZone: string }>(page, 'GET', '/api/v1/availability/stats')).timeZone || 'UTC'
  const local = (at: Date) =>
    new Intl.DateTimeFormat('en-GB', { timeZone: zone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(
      at,
    )
  const now = local(new Date())
  const before = local(new Date(Date.now() - 2 * 60_000))
  const time = before > now ? '00:00' : before
  const name = `E2E viewer ${Date.now()}`
  const assignment = await api<Assignment>(page, 'POST', `/api/v1/checklists/${walk}/assignments`, {
    name,
    assignee: 'Person',
    assigneeId: viewerId,
    schedule: {
      kind: 'AtTime',
      offsetMinutes: 0,
      time,
      weekdays: ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'],
    },
    enabled: true,
    dueAfterMinutes: 120,
    dueAtDayEnd: false,
    noReminder: true,
    noEscalation: true,
    alsoOnClosedDays: true,
    alertLevel: 'Off',
  })
  const run = (await today(page)).everyone?.find((r) => r.assignmentName === name)
  expect(run?.state, 'opened at once').toBe('Open')

  const viewer = await browser.newPage()
  try {
    const problems = collectProblems(viewer)
    await viewer.setViewportSize({ width: 1440, height: 900 })
    await signIn(viewer, 'viewer')
    const line = viewer.getByRole('region', { name: 'Your checklists today' })
    await expect(line).toContainText(/Your server room weekly is due at \d\d:\d\d/)
    await shot(viewer, 'checklists-dashboard-line')
    await viewer.locator('aside.drawer').getByRole('link', { name: 'Checklists' }).click()
    await viewer.waitForURL(/\/operations\/checklists$/)
    const mine = viewer.getByRole('list', { name: 'Your runs today' })
    await expect(mine.getByRole('listitem').filter({ hasText: name })).toBeVisible()
    await expect(viewer.getByRole('table', { name: 'Every run of today' })).toHaveCount(0)
    await expect(viewer.getByRole('navigation', { name: 'Checklists' }).getByRole('link')).toHaveCount(1)
    await mine.getByRole('link', { name: `Fill Server room weekly · ${name}` }).click()
    await viewer.waitForURL(new RegExp(`/operations/checklists/runs/${run!.id}$`))
    // The handover of its own assignment: none before this first run.
    expect(await (await viewer.request.get(`/api/v1/checklists/runs/${run!.id}/handover`)).status()).toBe(204)
    expect(problems).toEqual([])
  } finally {
    await viewer.close()
    await api(page, 'POST', `/api/v1/checklists/assignments/${assignment.id}/skip`, {
      occurrence: run!.date,
      reason: 'e2e',
    })
    await api(page, 'DELETE', `/api/v1/checklists/${walk}/assignments/${assignment.id}`)
  }
})

test("a viewer's view with Checklists: View", async ({ page, browser }) => {
  await signIn(page)
  const morning = await checklist(page, 'Morning check')
  const users = await api<{ items: { id: string; username: string }[] }>(
    page,
    'GET',
    '/api/v1/users?search=e2e-viewer&pageSize=5',
  )
  const viewerId = users.items.find((u) => u.username === 'e2e-viewer')!.id
  const group = await api<{ id: string }>(page, 'POST', '/api/v1/groups', {
    name: `e2e-checklist-viewers-${Date.now()}`,
    rights: { Checklists: 'View' },
  })
  await api(page, 'PUT', `/api/v1/groups/${group.id}/members`, { userIds: [viewerId] })
  const viewer = await browser.newPage()
  try {
    const problems = collectProblems(viewer)
    await viewer.setViewportSize({ width: 1440, height: 900 })
    await signIn(viewer, 'viewer')
    await viewer.goto('/pnmt-admin/operations/checklists')
    await expect(
      viewer.getByRole('table', { name: 'Every run of today' }).locator('tr', { hasText: 'Morning check · Morning' }),
    ).toBeVisible()
    await expect(viewer.getByRole('region', { name: 'Start a checklist' })).toHaveCount(0)
    await viewer.goto('/pnmt-admin/operations/checklists/settings')
    await expect(viewer.getByRole('region', { name: 'Defaults of new assignments' })).toContainText('Runs are kept')
    await expect(viewer.getByRole('button', { name: 'Save' })).toHaveCount(0)
    await viewer.goto(`/pnmt-admin/operations/checklists/${morning}`)
    const list = viewer.getByRole('region', { name: 'Assignments' })
    await expect(list).toContainText('Morning')
    await expect(list.getByRole('button', { name: 'New' })).toHaveCount(0)
    await expect(list.getByRole('button', { name: /^Edit / })).toHaveCount(0)
    await shot(viewer, 'checklists-viewer')
    expect(problems).toEqual([])
  } finally {
    await viewer.close()
    await api(page, 'DELETE', `/api/v1/groups/${group.id}`)
  }
})
