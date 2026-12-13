import { expect, test, type Locator, type Page } from '@playwright/test'
import { api, collectProblems, shot, signIn } from './support'

/**
 * The host page's two columns and moving a sensor to another host (docs/more-features-2-plan.md §1, §2). Two hosts of its own, an
 * ENCAPSULADED sensor with a child made by a report; moved from the sensor page's ⋯ menu to the other host, the child along. A system
 * sensor offers the move greyed out, saying why.
 */
interface Sensor {
  id: string
  name: string
  host: { id: string; name: string }
  children: { id: string; name: string }[]
  integration?: { writeToken: string } | null
}

async function host(page: Page, name: string) {
  return api<{ id: string; name: string }>(page, 'POST', '/api/v1/hosts', { name, enabled: true, importance: 'Normal' })
}

const box = async (l: Locator) => (await l.boundingBox())!

test('a sensor moves to another host from its ⋯ menu, its children with it', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)
  const stamp = Date.now()
  const from = await host(page, `e2e-move-from-${stamp}`)
  const to = await host(page, `e2e-move-to-${stamp}`)
  try {
    const sensor = await api<Sensor>(page, 'POST', '/api/v1/sensors', {
      hostId: from.id,
      type: 'ENCAPSULADED',
      name: 'disks',
      enabled: true,
    })
    const report = await page.request.post(`/event/${sensor.integration!.writeToken}/200`, {
      data: '[{"Name":"raid","Code":200,"Message":"ok"}]',
      headers: { 'Content-Type': 'text/plain' },
    })
    expect(report.status()).toBe(200)

    await page.goto(`/pnmt-admin/sensors/${sensor.id}`)
    await expect(page.getByRole('heading', { level: 1, name: 'disks' })).toBeVisible()
    await page.getByRole('button', { name: 'More actions for the sensor' }).click()
    await page.getByRole('menuitem', { name: 'Move to another host…' }).click()
    const dialog = page.getByRole('dialog', { name: 'Move to another host' })
    await expect(dialog).toContainText(`disks is on ${from.name}`)
    await expect(dialog).toContainText('Its 1 sensor goes with it. Its events')
    await expect(dialog.getByRole('button', { name: 'Move' })).toBeDisabled()
    await dialog.getByRole('combobox', { name: 'Host' }).click()
    // The host it is on isn't offered.
    await expect(page.getByRole('option', { name: from.name, exact: true })).toHaveCount(0)
    await page.getByRole('option', { name: to.name, exact: true }).click()
    await shot(page, 'sensor-move-dialog')
    await dialog.getByRole('button', { name: 'Move' }).click()
    await expect(dialog).toHaveCount(0)
    await expect(page.getByText(`disks moved to ${to.name}`)).toBeVisible()
    await expect(
      page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: to.name }),
    ).toBeVisible()

    const moved = await api<Sensor>(page, 'GET', `/api/v1/sensors/${sensor.id}`)
    expect(moved.host.id).toBe(to.id)
    const child = await api<Sensor>(page, 'GET', `/api/v1/sensors/${moved.children[0]!.id}`)
    expect(child.host.id).toBe(to.id)

    // The child goes with its parent: no move of its own.
    await page.goto(`/pnmt-admin/sensors/${child.id}`)
    await expect(page.getByRole('heading', { level: 1, name: 'raid' })).toBeVisible()
    const childMenu = page.getByRole('button', { name: 'More actions for the sensor' })
    if (await childMenu.count()) {
      await childMenu.click()
      await expect(page.getByRole('menuitem', { name: 'Move to another host…' })).toHaveCount(0)
      await page.keyboard.press('Escape')
    }

    // Both hosts' History has the move.
    await page.goto(`/pnmt-admin/hosts/${from.id}/history`)
    await expect(page.getByText(`disks: moved from ${from.name} to ${to.name}`).first()).toBeVisible()
    await page.goto(`/pnmt-admin/hosts/${to.id}/history`)
    await expect(page.getByText(`disks: moved from ${from.name} to ${to.name}`).first()).toBeVisible()
  } finally {
    await api(page, 'DELETE', `/api/v1/hosts/${from.id}`)
    await api(page, 'DELETE', `/api/v1/hosts/${to.id}`)
  }

  // PNMT's own sensors stay together on its host: the move is greyed out and says why.
  const system = await api<{ items: { id: string }[] }>(page, 'GET', '/api/v1/sensors?type=SYSTEM&pageSize=1')
  expect(system.items.length, 'PNMT makes its system sensors at start').toBeGreaterThan(0)
  await page.goto(`/pnmt-admin/sensors/${system.items[0]!.id}`)
  await page.getByRole('button', { name: 'More actions for the sensor' }).click()
  const item = page.getByRole('menuitem', { name: /Move to another host…/ })
  await expect(item).toHaveAttribute('aria-disabled', 'true')
  await expect(item).toContainText("PNMT's own sensors stay together on PNMT's host.")
  await page.keyboard.press('Escape')
  expect(problems).toEqual([])
})

test('the host page: two columns of their own, and on a phone the sensors right after the properties', async ({
  page,
}) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)
  const h = await host(page, `e2e-columns-${Date.now()}`)
  try {
    await api(page, 'POST', '/api/v1/sensors', { hostId: h.id, type: 'SIMPLE', name: 'nightly', enabled: true })
    await page.goto(`/pnmt-admin/hosts/${h.id}`)
    const properties = page.locator('section[aria-labelledby="props-title"]')
    const sensors = page.locator('section[aria-labelledby="sensors-title"]')
    await expect(sensors).toContainText('nightly')
    // Wide: the properties on the left, the sensors on the right, both at the top of their column.
    let p = await box(properties)
    let s = await box(sensors)
    expect(s.x).toBeGreaterThan(p.x + p.width - 1)
    expect(Math.abs(s.y - p.y)).toBeLessThan(2)
    // Every box of a column stands right under the one before it, whatever the other column holds.
    const gaps = await page.locator('.host-col').evaluateAll((cols) =>
      cols.flatMap((col) => {
        const boxes = [...col.children].filter((b) => (b as HTMLElement).offsetHeight > 0)
        return boxes.slice(1).map((b, i) => b.getBoundingClientRect().top - boxes[i]!.getBoundingClientRect().bottom)
      }),
    )
    for (const gap of gaps) expect(gap).toBeLessThan(20)
    await shot(page, 'host-columns')

    // A phone: one column, the sensors right after the properties.
    await page.setViewportSize({ width: 390, height: 844 })
    p = await box(properties)
    s = await box(sensors)
    expect(Math.abs(s.x - p.x)).toBeLessThan(2)
    expect(s.y).toBeGreaterThan(p.y + p.height - 1)
    expect(s.y - (p.y + p.height)).toBeLessThan(20)
    await shot(page, 'host-columns-phone')
  } finally {
    await api(page, 'DELETE', `/api/v1/hosts/${h.id}`)
  }
  expect(problems).toEqual([])
})
