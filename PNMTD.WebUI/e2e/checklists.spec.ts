import { expect, test, type Page } from '@playwright/test'
import { api, collectProblems, shot, signIn } from './support'

/**
 * Checklists and runs when needed (docs/checklists-plan.md §4, §5, §8): a checklist made in the editor, revised and printed; one
 * imported from a page's task list; runs started from a host's and a page's panel, one filled on a phone with a value, not
 * applicable, a problem, comments and a full-size phone photo (made to fit by the browser, §5.4) and completed with a handover note,
 * the other cancelled; the runs list and the history; a viewer reading only, and someone with Checklists: Run alone. Everything made
 * here is deleted again.
 */
const run = Date.now().toString(36)
const runId = (page: Page) => page.url().match(/\/runs\/([0-9a-f-]{36})/)![1]!
const checklistId = (page: Page) => page.url().match(/\/checklists\/([0-9a-f-]{36})/)![1]!

interface Checklist {
  id: string
  name: string
  sections: { key: string; title: string; items: { key: string; text: string }[] }[]
}

/** A checklist through the API, as the run tests need it. */
const sections = [
  {
    title: 'Monitoring',
    items: [{ text: 'Alarms read', notApplicableAllowed: true }, { text: 'UPS on mains' }],
  },
  {
    title: 'Server room',
    items: [
      { text: 'Temperature', kind: 'Value', unit: '°C', min: 18, max: 26 },
      { text: 'Door locked', photo: 'Optional' },
      { text: 'Tape label', kind: 'Text', required: false },
    ],
  },
]

/** A page of the test's own, archived first: only archived pages can be deleted. */
async function deletePage(page: Page, id: string) {
  await api(page, 'POST', `/api/v1/kb/pages/${id}/archive`, {})
  await api(page, 'DELETE', `/api/v1/kb/pages/${id}`)
}

async function groupWith(page: Page, rights: Record<string, string>) {
  const group = await api<{ id: string }>(page, 'POST', '/api/v1/groups', {
    name: `e2e checklists ${run} ${Object.values(rights).join(' ')}`,
    description: 'For the checklists spec',
    rights,
  })
  const users = await api<{ items: { id: string; username: string }[] }>(page, 'GET', '/api/v1/users?search=e2e-viewer')
  await api(page, 'PUT', `/api/v1/groups/${group.id}/members`, {
    userIds: [users.items.find((u) => u.username === 'e2e-viewer')!.id],
  })
  return group
}

async function completedRun(page: Page, c: Checklist) {
  const r = await api<{ id: string }>(page, 'POST', `/api/v1/checklists/${c.id}/runs`, {})
  for (const item of c.sections.flatMap((s) => s.items)) {
    if (item.text === 'Tape label') continue
    await api(page, 'PUT', `/api/v1/checklists/runs/${r.id}/items/${item.key}`, {
      outcome: item.text === 'Temperature' ? null : 'Done',
      value: item.text === 'Temperature' ? '22' : null,
      comment: null,
    })
  }
  await api(page, 'POST', `/api/v1/checklists/runs/${r.id}/complete`, { handoverNote: 'All quiet.', note: null })
  return r.id
}

test('a checklist made in the editor, revised, its history and printed', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto('/pnmt-admin/operations/checklists/checklists')
  await expect(page.locator('[data-test="checklists-table"]').getByText('Morning check')).toBeVisible()
  await page.locator('[data-test="new-checklist"]').click()
  await expect(page).toHaveURL(/\/operations\/checklists\/new$/)

  const name = `e2e Server room walk ${run}`
  await page.locator('#cl-name').fill(name)
  await page.locator('#cl-summary').fill('Once a week through Cage B')
  const first = page.locator('[data-test="section-0"]')
  await first.getByLabel('Section 1: title').fill('Climate')
  await first.getByLabel('Item 1 of section 1').fill('Temperature')
  await first.getByRole('combobox', { name: 'Kind of item 1' }).click()
  await page.getByRole('option', { name: 'Value', exact: true }).click()
  await first.getByLabel('Unit of item 1').fill('°C')
  await first.getByLabel('Minimum of item 1').fill('18')
  await first.getByLabel('Maximum of item 1').fill('26')
  await page.locator('[data-test="add-item-0"]').click()
  await first.getByLabel('Item 2 of section 1').fill('Air conditioning running')
  await first.locator('[data-test="item-0-1"] [data-test="item-more"]').click()
  await first.locator('[data-test="item-0-1"]').getByText('Not applicable allowed, with a reason').click()
  await page.locator('[data-test="add-section"]').click()
  const second = page.locator('[data-test="section-1"]')
  await second.getByLabel('Section 2: title').fill('Power')
  await second.getByLabel('Item 1 of section 2').fill('UPS battery date')
  const kind = second.getByRole('combobox', { name: 'Kind of item 1' })
  await kind.click()
  // Its own list: the first item's may still be closing.
  await expect(kind).toHaveAttribute('aria-controls', /_list$/)
  await page
    .locator(`#${await kind.getAttribute('aria-controls')}`)
    .getByRole('option', { name: 'Text', exact: true })
    .click()
  await second.locator('[data-test="item-1-0"]').getByText('Required').click()
  // The preview shows it as the run will.
  const preview = page.locator('[data-test="checklist-preview"]')
  await expect(preview).toContainText('Temperature')
  await expect(preview).toContainText('18–26 °C')
  await expect(preview).toContainText('N/A allowed')
  await expect(preview).toContainText('optional')
  await shot(page, 'checklist-editor')
  await page.locator('[data-test="save-checklist"]').click()

  await expect(page).toHaveURL(/\/operations\/checklists\/[0-9a-f-]{36}$/)
  const id = checklistId(page)
  try {
    await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
    await expect(page.locator('[data-test="checklist-preview"]')).toContainText('Air conditioning running')
    await expect(page.getByText('2 sections, 3 items')).toBeVisible()

    // Print: a plain page with empty boxes.
    await page.evaluate(() => (window.print = () => {}))
    await page.locator('[data-test="print-checklist"]').click()
    await page.emulateMedia({ media: 'print' })
    const printed = page.locator('.checklist-print')
    await expect(printed).toBeVisible()
    await expect(printed).toContainText('☐')
    await expect(printed).toContainText('Air conditioning running')
    await expect(page.locator('.checklist-screen')).toBeHidden()
    await page.emulateMedia({ media: 'screen' })

    // A change is a revision, with what it changed.
    await page.locator('[data-test="edit-checklist"]').click()
    await page
      .locator('[data-test="section-0"]')
      .getByLabel('Item 2 of section 1')
      .fill('Air conditioning on, no alarm')
    await page.locator('[data-test="save-checklist"]').click()
    await expect(page).toHaveURL(new RegExp(`/operations/checklists/${id}$`))
    await page.getByRole('link', { name: 'History' }).click()
    const revision = page.locator('[data-test="revision-2"]')
    await expect(revision).toContainText('Reworded Air conditioning running to Air conditioning on, no alarm')
    await expect(page.locator('[data-test="revision-1"]')).toContainText('The first revision.')
    await shot(page, 'checklist-history')
  } finally {
    await api(page, 'DELETE', `/api/v1/checklists/${id}`)
  }
  expect(problems).toEqual([])
})

test('a checklist imported from a page’s task list, from the page’s panel', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const kb = (
    await api<{ page: { id: string; number: number; title: string } }>(page, 'POST', '/api/v1/kb/pages', {
      title: `e2e Release day ${run}`,
      content:
        '## Before\n\n- [ ] Announce the window\n- [ ] Snapshot the VMs\n\n## After\n\n- [ ] Check the dashboard\n  Nothing red that wasn’t red before.\n',
    })
  ).page
  let id: string | null = null
  try {
    await page.goto(`/pnmt-admin/kb/${kb.number}`)
    const panel = page.locator('[data-test="checklists-panel"]')
    await panel.locator('[data-test="import-from-page"]').click()
    await expect(page.locator('[data-test="import-page"]')).toContainText(kb.title)
    await page.locator('[data-test="import-submit"]').click()
    await expect(page).toHaveURL(/\/operations\/checklists\/[0-9a-f-]{36}$/)
    id = checklistId(page)
    await expect(page.getByRole('heading', { level: 1, name: kb.title })).toBeVisible()
    const preview = page.locator('[data-test="checklist-preview"]')
    await expect(preview.getByRole('heading')).toHaveText(['Before', 'After'])
    await expect(preview).toContainText('Snapshot the VMs')
    await expect(page.locator('[data-test="checklist-links"]')).toContainText(kb.title)
    await shot(page, 'checklist-imported')
    // Back on the page, the panel lists it with Start.
    await page.goto(`/pnmt-admin/kb/${kb.number}`)
    await expect(panel.getByRole('link', { name: kb.title })).toBeVisible()
    await expect(panel.locator('[data-test="start-checklist"]')).toBeVisible()
  } finally {
    if (id) await api(page, 'DELETE', `/api/v1/checklists/${id}`)
    await deletePage(page, kb.id)
  }
  expect(problems).toEqual([])
})

test('runs from a host’s and a page’s panel: one filled on a phone and completed, one cancelled; the runs list', async ({
  page,
}) => {
  test.setTimeout(180_000)
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const host = await api<{ id: string }>(page, 'POST', '/api/v1/hosts', { name: `e2e-cl-${run}`, enabled: false })
  const kb = (
    await api<{ page: { id: string; number: number } }>(page, 'POST', '/api/v1/kb/pages', {
      title: `e2e Server room ${run}`,
      content: 'How the server room is checked.',
    })
  ).page
  const c = await api<Checklist>(page, 'POST', '/api/v1/checklists', {
    name: `e2e Room check ${run}`,
    description: '',
    sections,
  })
  await api(page, 'PUT', `/api/v1/checklists/${c.id}/links`, {
    links: [
      { kind: 'Host', id: host.id },
      { kind: 'Page', id: kb.id },
    ],
  })
  const runs: string[] = []
  try {
    // From the host's page: started there, then cancelled.
    await page.goto(`/pnmt-admin/hosts/${host.id}`)
    await page
      .locator('[data-test="checklists-panel"]')
      .getByRole('button', { name: `Start ${c.name}` })
      .click()
    await expect(page).toHaveURL(/\/operations\/checklists\/runs\/[0-9a-f-]{36}$/)
    runs.push(runId(page))
    await expect(page.getByRole('link', { name: `e2e-cl-${run}` })).toBeVisible()
    await page.locator('[data-test="run-more"]').click()
    await page.getByRole('menuitem', { name: 'Cancel run…' }).click()
    await page.locator('[data-test="run-reason"]').fill('Started on the wrong host')
    await page.locator('[data-test="run-reason-submit"]').click()
    await expect(page.locator('[data-test="run-state"]')).toHaveText('Cancelled')

    // From the page's panel, on a phone.
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(`/pnmt-admin/kb/${kb.number}`)
    await page
      .locator('[data-test="checklists-panel"]')
      .getByRole('button', { name: `Start ${c.name}` })
      .click()
    await expect(page).toHaveURL(/\/operations\/checklists\/runs\/[0-9a-f-]{36}$/)
    runs.push(runId(page))
    await expect(page.locator('[data-test="run-progress"]')).toHaveText('0 of 5')
    const item = (text: string) => page.locator('li.run-item', { hasText: text })

    await item('Door locked').locator('[data-test="run-item-box"]').click()
    await expect(item('Door locked')).toHaveAttribute('data-outcome', 'Done')
    await item('Door locked').locator('[data-test="run-item-more"]').click()
    await item('Door locked').locator('[data-test="run-item-comment-open"]').click()
    await item('Door locked').locator('[data-test="run-item-comment"]').fill('Key back in the cabinet')
    await item('Door locked').locator('[data-test="run-item-comment"]').press('Enter')

    // A phone's full-size photo, larger than PNMT takes (KnowledgeBase:MaxImageBytes): the browser makes it fit (§5.4).
    const original = await item('Door locked')
      .locator('[data-test="run-item-photo"]')
      .evaluate(async (input: HTMLInputElement) => {
        const canvas = document.createElement('canvas')
        canvas.width = 4032
        canvas.height = 3024
        const context = canvas.getContext('2d')!
        const pixels = context.createImageData(canvas.width, canvas.height)
        for (let i = 0; i < pixels.data.length; i += 4) {
          pixels.data[i] = ((i / 4) % canvas.width) % 256
          pixels.data[i + 1] = 96 + Math.random() * 96
          pixels.data[i + 2] = (i / 4 / canvas.width) % 256
          pixels.data[i + 3] = 255
        }
        context.putImageData(pixels, 0, 0)
        const blob = await new Promise<Blob>((resolve) => canvas.toBlob((b) => resolve(b!), 'image/jpeg', 0.95))
        const transfer = new DataTransfer()
        transfer.items.add(new File([blob], 'IMG_4032.jpg', { type: 'image/jpeg' }))
        input.files = transfer.files
        input.dispatchEvent(new Event('change', { bubbles: true }))
        return blob.size
      })
    expect(original, 'a photo larger than PNMT takes').toBeGreaterThan(2 * 1024 * 1024)
    await expect(item('Door locked').locator('.thumb img')).toBeVisible()
    const photo = (
      await api<{
        files: { itemKey: string | null; file: { size: number; width: number | null; height: number | null } }[]
      }>(page, 'GET', `/api/v1/checklists/runs/${runId(page)}`)
    ).files.find((f) => f.itemKey)!
    expect(photo.file.size).toBeLessThanOrEqual(2 * 1024 * 1024)
    expect([photo.file.width, photo.file.height]).toEqual([2048, 1536])

    await item('Alarms read').locator('[data-test="run-item-more"]').click()
    await item('Alarms read').locator('[data-test="run-item-na"]').click()
    await item('Alarms read').locator('[data-test="run-item-reason"]').fill('No alarms overnight')
    await item('Alarms read').locator('[data-test="run-item-reason-save"]').click()
    await expect(item('Alarms read')).toHaveAttribute('data-outcome', 'NotApplicable')

    await item('Temperature').locator('[data-test="run-item-value"]').fill('29')
    await item('Temperature').locator('[data-test="run-item-value"]').press('Enter')
    await expect(item('Temperature')).toHaveAttribute('data-outcome', 'Problem')
    await expect(item('Temperature')).toContainText('Out of range: a problem')
    await item('Temperature').locator('[data-test="run-item-comment"]').fill('Air conditioning unit 2 off')
    await item('Temperature').locator('[data-test="run-item-comment"]').press('Enter')

    await item('UPS on mains').locator('[data-test="run-item-more"]').click()
    await item('UPS on mains').locator('[data-test="run-item-problem"]').click()
    await item('UPS on mains').locator('[data-test="run-item-reason"]').fill('On battery since 07:40')
    await item('UPS on mains').locator('[data-test="run-item-reason-save"]').click()
    await expect(item('UPS on mains')).toHaveAttribute('data-outcome', 'Problem')
    await expect(page.locator('[data-test="run-progress"]')).toHaveText('4 of 5')

    // It fits the phone, with the bar in reach.
    const wide = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)
    expect(wide, 'the run page scrolls sideways').toBe(false)
    await expect(page.locator('[data-test="run-bar"]')).toBeInViewport()
    await shot(page, 'checklist-run-phone')

    await page.locator('[data-test="run-complete"]').click()
    const dialog = page.locator('[data-test="complete-dialog"]')
    await expect(dialog.locator('[data-test="complete-problems"]')).toContainText('Air conditioning unit 2 off')
    await expect(dialog.locator('[data-test="complete-problems"]')).toContainText('On battery since 07:40')
    await dialog.locator('[data-test="handover-note"]').fill('UPS on battery and Cage B warm: Facilities are on it.')
    await shot(page, 'checklist-complete-phone')
    await dialog.locator('[data-test="complete-submit"]').click()
    await expect(page.locator('[data-test="run-state"]')).toHaveText('Done with problems')
    await expect(page.locator('[data-test="run-completed"]')).toContainText('Facilities are on it.')
    await expect(item('Door locked')).toContainText('Key back in the cabinet')

    // The runs list and the checklist's Runs tab.
    await page.setViewportSize({ width: 1440, height: 1000 })
    await page.goto(`/pnmt-admin/operations/checklists/runs?checklist=${c.id}`)
    const list = page.locator('[data-test="runs-table"]')
    await expect(list.getByText('Done with problems')).toBeVisible()
    await expect(list.getByText('Cancelled')).toBeVisible()
    await shot(page, 'checklist-runs')
    await page.goto(`/pnmt-admin/operations/checklists/${c.id}?tab=runs`)
    await expect(page.locator('[data-test="runs-table"]').getByText('Done with problems')).toBeVisible()
    // The printed run shows the ticks, who and when.
    await page.goto(`/pnmt-admin/operations/checklists/runs/${runs[1]}`)
    await page.emulateMedia({ media: 'print' })
    await expect(page.locator('.checklist-print')).toContainText('☑')
    await expect(page.locator('.checklist-print')).toContainText('Air conditioning unit 2 off')
    await page.emulateMedia({ media: 'screen' })
  } finally {
    for (const id of runs) await api(page, 'DELETE', `/api/v1/checklists/runs/${id}`)
    await api(page, 'DELETE', `/api/v1/checklists/${c.id}`)
    await deletePage(page, kb.id)
    await api(page, 'DELETE', `/api/v1/hosts/${host.id}`)
  }
  expect(problems).toEqual([])
})

test('Checklists: View reads a checklist and a run, and changes nothing', async ({ page, browser }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const c = await api<Checklist>(page, 'POST', '/api/v1/checklists', {
    name: `e2e Viewed ${run}`,
    description: '',
    sections,
  })
  const done = await completedRun(page, c)
  const group = await groupWith(page, { Checklists: 'View' })
  try {
    const viewer = await browser.newPage()
    const problems = collectProblems(viewer)
    await viewer.setViewportSize({ width: 1440, height: 1000 })
    await signIn(viewer, 'viewer')
    await viewer.goto(`/pnmt-admin/operations/checklists/${c.id}`)
    await expect(viewer.getByRole('heading', { level: 1, name: c.name })).toBeVisible()
    await expect(viewer.locator('[data-test="start-run"]')).toHaveCount(0)
    await expect(viewer.locator('[data-test="edit-checklist"]')).toHaveCount(0)
    await expect(viewer.locator('[data-test="duplicate-checklist"]')).toHaveCount(0)
    await expect(viewer.getByRole('button', { name: 'Unlink' })).toHaveCount(0)
    await viewer.goto(`/pnmt-admin/operations/checklists/runs/${done}`)
    await expect(viewer.locator('[data-test="run-state"]')).toHaveText('Done')
    await expect(viewer.locator('[data-test="run-complete"]')).toHaveCount(0)
    await expect(viewer.locator('[data-test="run-item-box"]').first()).toBeDisabled()
    await expect(viewer.locator('[data-test="run-item-more"]')).toHaveCount(0)
    await shot(viewer, 'checklist-run-viewer')
    expect(problems).toEqual([])
    await viewer.close()
  } finally {
    await api(page, 'DELETE', `/api/v1/groups/${group.id}`)
    await api(page, 'DELETE', `/api/v1/checklists/runs/${done}`)
    await api(page, 'DELETE', `/api/v1/checklists/${c.id}`)
  }
})

test('Checklists: Run alone starts and completes a run, and edits nothing', async ({ page, browser }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const c = await api<Checklist>(page, 'POST', '/api/v1/checklists', {
    name: `e2e Runner ${run}`,
    description: '',
    sections,
  })
  const group = await groupWith(page, { Checklists: 'Run' })
  let started: string | null = null
  try {
    const runner = await browser.newPage()
    const problems = collectProblems(runner)
    await runner.setViewportSize({ width: 1440, height: 1000 })
    await signIn(runner, 'viewer')
    await runner.goto('/pnmt-admin/operations/checklists/checklists')
    await expect(runner.locator('[data-test="new-checklist"]')).toHaveCount(0)
    await runner.locator('[data-test="checklists-table"]').getByRole('link', { name: c.name }).click()
    await expect(runner.locator('[data-test="edit-checklist"]')).toHaveCount(0)
    await runner.locator('[data-test="start-run"]').click()
    await expect(runner).toHaveURL(/\/operations\/checklists\/runs\/[0-9a-f-]{36}$/)
    started = runId(runner)
    const item = (text: string) => runner.locator('li.run-item', { hasText: text })
    for (const text of ['Alarms read', 'UPS on mains', 'Door locked']) {
      await item(text).locator('[data-test="run-item-box"]').click()
      await expect(item(text)).toHaveAttribute('data-outcome', 'Done')
    }
    await item('Temperature').locator('[data-test="run-item-value"]').fill('21.5')
    await item('Temperature').locator('[data-test="run-item-value"]').press('Enter')
    await expect(item('Temperature')).toHaveAttribute('data-outcome', 'Done')
    await expect(item('Door locked')).toContainText('Vera Viewer')
    await runner.locator('[data-test="run-complete"]').click()
    await runner.locator('[data-test="complete-submit"]').click()
    await expect(runner.locator('[data-test="run-state"]')).toHaveText('Done')
    expect(problems).toEqual([])
    await runner.close()
  } finally {
    await api(page, 'DELETE', `/api/v1/groups/${group.id}`)
    if (started) await api(page, 'DELETE', `/api/v1/checklists/runs/${started}`)
    await api(page, 'DELETE', `/api/v1/checklists/${c.id}`)
  }
})
