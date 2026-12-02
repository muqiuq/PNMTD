import { expect, test } from '@playwright/test'
import { api, shot, signIn } from './support'
import type { KbNavigation, KbPage } from '../src/api/kb'

test('browse, search globally, drag an article and change its folder from About this page', async ({ page }) => {
  await signIn(page)
  const initial = await api<KbNavigation>(page, 'GET', '/api/v1/kb/navigation')
  try {
    await page.goto('/pnmt-admin/admin/knowledge-base/settings')
    await page.getByLabel('Enable folders').check()
    await page.getByLabel('Enable books').check()
    const savedSettings = page.waitForResponse(
      (r) => r.url().endsWith('/api/v1/kb/settings') && r.request().method() === 'PUT',
    )
    await page.getByRole('button', { name: 'Save' }).click()
    expect((await savedSettings).ok()).toBe(true)
    await expect(page.getByText('Not saved yet.')).toHaveCount(0)
    await expect(page.getByLabel('Enable folders')).toBeChecked()
    await expect(page.getByLabel('Enable books')).toBeChecked()
    await page.goto('/pnmt-admin/kb')
    const navigation = page.getByRole('navigation', { name: 'Knowledge base navigation' })
    await navigation.getByTitle('Choose a book').click()
    await page.getByRole('menuitem', { name: 'Add book' }).click()
    const dialog = page.getByRole('dialog')
    await dialog.getByLabel('Name').fill('Field handbook')
    await dialog.getByRole('button', { name: 'Save' }).click()
    await expect(navigation.getByTitle('Choose a book')).toHaveText('Field handbook')
    await page.getByRole('button', { name: 'Add folder' }).click()
    await dialog.getByLabel('Name').fill('Switch repair')
    await dialog.getByRole('button', { name: 'Save' }).click()
    const folder = page.getByRole('button', { name: 'Switch repair', exact: true })
    await expect(folder).toHaveAttribute('aria-current', 'true')
    await page.getByRole('button', { name: 'Add folder' }).click()
    await dialog.getByLabel('Name').fill('Night shift')
    await dialog.getByRole('combobox', { name: 'Parent folder' }).click()
    await page.getByRole('option', { name: 'Switch repair', exact: true }).click()
    await dialog.getByLabel('Folder colour', { exact: true }).fill('#195da3')
    await dialog.getByRole('button', { name: 'Save' }).click()
    const child = page.getByRole('button', { name: 'Night shift', exact: true })
    await expect(child).toHaveAttribute('aria-current', 'true')
    await expect(child.locator('.bar')).toHaveCSS('background-color', 'rgb(25, 93, 163)')
    await page.getByRole('button', { name: 'Add page', exact: true }).click()
    await expect(page).toHaveURL(/\/kb\/new\?folder=/)
    await page.goBack()
    await folder.click()
    const nav = await api<KbNavigation>(page, 'GET', '/api/v1/kb/navigation')
    const dest = nav.folders.find((f) => f.name === 'Switch repair')!
    const origin = nav.folders.find((f) => f.bookId === nav.defaultBookId && f.isDefault)!
    const { page: article } = await api<{ page: KbPage }>(page, 'POST', '/api/v1/kb/pages', {
      title: 'Repair article',
      content: 'sectionrepairuniqueword',
      folderId: origin.id,
    })
    const search = page.getByPlaceholder("Search the pages' content")
    const row = page
      .getByRole('list', { name: 'Pages', exact: true })
      .getByRole('listitem')
      .filter({ hasText: article.title })
    await expect(row).toHaveCount(0)
    const searchBox = (await search.boundingBox())!
    const filters = (await page.getByRole('combobox', { name: 'Order', exact: true }).boundingBox())!
    expect(searchBox.width).toBeGreaterThan(500)
    expect(filters.y).toBeGreaterThanOrEqual(searchBox.y + searchBox.height)
    await search.fill('sectionrepairuniqueword')
    await expect(row).toContainText(origin.path)
    await row.dragTo(folder)
    await expect(row).toContainText(dest.path)
    await search.clear()
    await expect(page).not.toHaveURL(/[?&]q=/)
    await expect(row).toHaveCount(1)
    await row.getByRole('link', { name: article.title }).click()
    await expect(page).toHaveURL(new RegExp('/kb/' + article.number))
    const picker = page.getByRole('combobox', { name: 'Move page to' })
    await shot(page, 'kb-notebook')
    await picker.click()
    await page.getByRole('option', { name: origin.path, exact: true }).click()
    await expect(picker).toContainText(origin.path)
    await page.reload()
    await expect(picker).toContainText(origin.path)
    await page.setViewportSize({ width: 390, height: 844 })
    await expect(page.getByRole('heading', { name: article.title })).toBeVisible()
    expect((await page.locator('.kb-page article.content').boundingBox())!.width).toBeGreaterThan(300)
    await page.getByRole('button', { name: 'Articles', exact: true }).click()
    await page.getByRole('button', { name: 'Browse folders and books' }).click()
    await expect(page.getByRole('navigation', { name: 'Knowledge base navigation' })).toBeVisible()
  } finally {
    await api(page, 'PUT', '/api/v1/kb/settings', initial.settings)
  }
})
