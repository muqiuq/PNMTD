import { expect, test, type Page } from '@playwright/test'
import { collectProblems, shot, signIn } from './support'

/**
 * Git repositories (docs/git-repositories-plan.md §5, §6, §7) against `pnmtd dev fake-git` beside the stack (tools/e2e.sh): its
 * fixture host `fixtures.test` serves `network-docs` and `runbooks`; SSH offers a host key PNMT doesn't know until it is trusted;
 * HTTPS with basic auth takes `pnmt` / `fixture-token`; `selfsigned.fixtures.test` fails certificate verification unless it is
 * skipped. Skipped while the stack has no git service.
 */

async function skipWithoutGitService(page: Page) {
  const info = await (await page.request.get('/api/v1/system/info')).json()
  test.skip(!info.repositories, 'The git service is not configured for this stack')
}

/** The network quiet and nothing left loading. */
async function settle(page: Page) {
  await page.waitForLoadState('networkidle')
  await expect(page.getByText('Loading…')).toHaveCount(0)
}

/** Fills the wizard's first step and goes on. */
async function startAdding(page: Page, url: string, name: string) {
  await page.goto('/pnmt-admin/admin/repositories')
  await expect(page.getByRole('heading', { level: 1, name: 'Git repositories' })).toBeVisible()
  await page.locator('[data-test="repository-add"]').click()
  await expect(page.getByRole('heading', { level: 1, name: 'Add a git repository' })).toBeVisible()
  await page.locator('[data-test="repo-url"]').fill(url)
  await page.locator('[data-test="repo-name"]').fill(name)
}

test('an SSH repository: its key, trusting the host, browsing, a page from a file, read-only, unlinked', async ({
  page,
}) => {
  const problems = collectProblems(page)
  await signIn(page)
  await skipWithoutGitService(page)
  const name = `Network docs ${Date.now().toString(36)}`

  await startAdding(page, 'ssh://git@fixtures.test/network-docs.git', name)
  await page.locator('[data-test="repo-next"]').click()
  await expect(page.locator('[data-test="repo-public-key"]')).toContainText('ssh-ed25519')
  await shot(page, 'repository-new-key')

  // The fixture host's key is unknown until a person trusts it.
  await page.locator('[data-test="repo-test"]').click()
  await expect(page.locator('[data-test="host-fingerprint"]')).toContainText('SHA256:')
  await shot(page, 'repository-new-host-key')
  await page.locator('[data-test="trust-host-key"]').click()
  await expect(page.locator('[data-test="test-ok"]')).toBeVisible()
  await page.locator('[data-test="repo-add"]').click()

  // The repository's page, until the first fetch is done.
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.locator('[data-test="repository-state"]')).toHaveText('Up to date', { timeout: 60_000 })
  await settle(page)
  await shot(page, 'repository-files')

  // Into docs/, then vpn.md.
  await page.locator('[data-test="repository-entries"]').getByRole('link', { name: 'docs', exact: true }).click()
  await page.locator('[data-test="repository-entries"]').getByRole('link', { name: 'vpn.md', exact: true }).click()
  const file = page.locator('[data-test="repository-file"]')
  await expect(file.getByRole('heading', { level: 1 })).toHaveText('VPN setup for branch offices')
  await shot(page, 'repository-file')

  // A page from it: the title is the first heading, shown, not entered.
  await page.locator('[data-test="file-create-page"]').click()
  await expect(page.locator('[data-test="create-page-title"]')).toContainText('VPN setup for branch offices')
  await page.locator('[data-test="create-page"]').click()
  await expect(page.getByRole('heading', { level: 1, name: 'VPN setup for branch offices' })).toBeVisible()
  await expect(page.locator('[data-test="kb-source"]')).toContainText(name)
  await expect(page.locator('[data-test="kb-source"]')).toContainText('docs/vpn.md')
  await shot(page, 'repository-linked-page')

  // Edit details: title and content read-only, a tag added.
  await page.locator('[data-test="kb-edit"]').click()
  await expect(page.locator('[data-test="kb-linked-title"]')).toContainText('VPN setup for branch offices')
  await expect(page.getByRole('textbox', { name: 'Title' })).toHaveCount(0)
  await expect(page.locator('[data-test="kb-linked-content"]')).toBeVisible()
  await page.getByRole('button', { name: /^Details/ }).click()
  await page.locator('#kb-tags').fill('e2e-repo')
  await page.locator('#kb-tags').press('Enter')
  await page.getByRole('button', { name: 'Save details' }).click()
  await expect(page.getByRole('link', { name: '#e2e-repo' })).toBeVisible()
  await shot(page, 'repository-linked-details')

  // Unlinked: an ordinary page again.
  await page.getByRole('button', { name: 'More actions for the page' }).click()
  await page.getByRole('menuitem', { name: 'Unlink…' }).click()
  await page.locator('[data-test="kb-unlink"]').click()
  await expect(page.locator('[data-test="kb-source"]')).toHaveCount(0)
  await expect(page.locator('[data-test="kb-edit"]')).toHaveText('Edit')

  expect(problems).toEqual([])
})

test('HTTPS with a token on a self-signed server: verification skipped after the warning', async ({ page }) => {
  const problems = collectProblems(page)
  await signIn(page)
  await skipWithoutGitService(page)
  const name = `Runbooks ${Date.now().toString(36)}`

  await startAdding(page, 'https://selfsigned.fixtures.test/runbooks.git', name)
  await page.getByText('HTTPS, user name and password').click()
  await page.locator('[data-test="repo-user"]').fill('pnmt')
  await page.locator('#repo-password').fill('fixture-token')
  await page.locator('[data-test="repo-next"]').click()

  // Tested at once: the certificate isn't trusted, and the warning comes before verification goes off.
  await expect(page.locator('[data-test="test-failed"]')).toContainText('certificate')
  await page.getByRole('button', { name: 'Skip certificate verification…' }).click()
  await expect(page.getByText('and read the password')).toBeVisible()
  await page.getByRole('button', { name: 'Skip verification' }).click()
  await expect(page.locator('[data-test="test-ok"]')).toBeVisible()
  await page.locator('[data-test="repo-add"]').click()
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByText('Certificate not verified').first()).toBeVisible()

  await page.goto('/pnmt-admin/admin/repositories')
  await settle(page)
  await expect(page.locator('[data-test="tls-skipped"]').first()).toBeVisible()
  await shot(page, 'repositories-list')

  expect(problems).toEqual([])
})
