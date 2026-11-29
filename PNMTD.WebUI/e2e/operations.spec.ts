import { expect, test } from '@playwright/test'
import { api, collectProblems, signIn } from './support'

/**
 * The menu group Operations (docs/checklists-plan.md §3): right after Overview and open, with the availability plan and the
 * responsibilities, which left Admin. Their old paths under /admin still open them, with the tab, the id and the query.
 */
test('Operations in the drawer, and the old Admin paths open the pages at their new ones', async ({ page }) => {
  const problems = collectProblems(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await signIn(page)

  const drawer = page.locator('aside.drawer')
  const groups = drawer.locator('button.group-label')
  await expect(groups.nth(0)).toHaveText('Overview')
  await expect(groups.nth(1)).toHaveText('Operations')
  await expect(drawer.getByRole('button', { name: 'Operations' })).toHaveAttribute('aria-expanded', 'true')
  const operations = page.locator('#nav-Operations')
  await expect(operations.getByRole('link', { name: 'Availability plan' })).toHaveAttribute(
    'href',
    '/pnmt-admin/operations/availability',
  )
  await expect(operations.getByRole('link', { name: 'Responsibilities' })).toHaveAttribute(
    'href',
    '/pnmt-admin/operations/responsibilities',
  )
  // Admin keeps its other entries, and these two are no longer among them.
  const admin = drawer.getByRole('button', { name: 'Admin', exact: true })
  if ((await admin.getAttribute('aria-expanded')) === 'false') await admin.click()
  await expect(page.locator('#nav-Admin').getByRole('link', { name: 'Users' })).toBeVisible()
  await expect(page.locator('#nav-Admin').getByRole('link', { name: 'Availability plan' })).toHaveCount(0)
  await expect(page.locator('#nav-Admin').getByRole('link', { name: 'Responsibilities' })).toHaveCount(0)

  await operations.getByRole('link', { name: 'Responsibilities' }).click()
  await expect(page).toHaveURL(/\/pnmt-admin\/operations\/responsibilities$/)
  await expect(page.getByRole('heading', { level: 1, name: 'Responsibilities' })).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toContainText('Operations')

  // A tab, and a tab with its query.
  await page.goto('/pnmt-admin/admin/availability/settings')
  await expect(page).toHaveURL(/\/pnmt-admin\/operations\/availability\/settings$/)
  await expect(page.getByRole('heading', { level: 1, name: 'Availability plan' })).toBeVisible()
  await page.goto('/pnmt-admin/admin/responsibilities/overview?layers=people,hosts,notes')
  await expect(page).toHaveURL(
    /\/pnmt-admin\/operations\/responsibilities\/overview\?layers=people(,|%2C)hosts(,|%2C)notes/,
  )
  await expect(page.getByTestId('responsibilities-map')).toBeVisible()

  // A responsibility by its id, and its editing page.
  const { items } = await api<{ items: { id: string; name: string }[] }>(page, 'GET', '/api/v1/responsibilities')
  const network = items.find((r) => r.name === 'Network')
  expect(network, 'the seed has Network').toBeTruthy()
  await page.goto(`/pnmt-admin/admin/responsibilities/${network!.id}`)
  await expect(page).toHaveURL(new RegExp(`/pnmt-admin/operations/responsibilities/${network!.id}$`))
  await expect(page.getByRole('heading', { level: 1, name: 'Network' })).toBeVisible()
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toContainText('Operations')
  await page.goto(`/pnmt-admin/admin/responsibilities/${network!.id}/edit`)
  await expect(page).toHaveURL(new RegExp(`/pnmt-admin/operations/responsibilities/${network!.id}/edit$`))
  await expect(page.locator('.responsibility-edit span.title')).toContainText('Network')
  expect(problems).toEqual([])
})
