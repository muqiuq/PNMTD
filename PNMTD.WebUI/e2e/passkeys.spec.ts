import { expect, test, type Page } from '@playwright/test'
import { api, collectProblems, shot, signIn } from './support'

/**
 * Passkeys and security keys (docs/more-features-2-plan.md §3.9) with Chromium's virtual authenticator: a new user adds a key on
 * Account → Security, signs out, and signs in with the password and the key; an admin then removes it. The other modes are covered
 * by the .NET tests: the stack runs the default, PasswordAndOtpOrPasskey.
 */
test.describe.configure({ mode: 'serial' })

/** A security key in the browser (a YubiKey 5 with its PIN set): CTAP2 over USB, discoverable credentials, user verification. */
async function securityKey(page: Page) {
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  const { authenticatorId } = await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: {
      protocol: 'ctap2',
      transport: 'usb',
      hasResidentKey: true,
      hasUserVerification: true,
      isUserVerified: true,
      automaticPresenceSimulation: true,
    },
  })
  return {
    async credentials() {
      return (await cdp.send('WebAuthn.getCredentials', { authenticatorId })).credentials
    },
  }
}

const username = `e2e-passkey-${Date.now()}`
const password = `e2e-passkey-pw-${Date.now()}`
let userId = ''

test('a new user adds a security key and signs in with the password and the key', async ({ page }) => {
  const problems = collectProblems(page)
  await signIn(page, 'admin')
  const created = await api<{ user: { id: string }; temporaryPassword: { password: string } }>(
    page,
    'POST',
    '/api/v1/users',
    {
      username,
      displayName: 'Paula Passkey',
      isAdmin: false,
      groupIds: [],
    },
  )
  userId = created.user.id
  await page.context().clearCookies()

  const key = await securityKey(page)
  await page.goto('/pnmt-admin/login')
  await page.getByLabel('Username').fill(username)
  await page.getByLabel('Password', { exact: true }).fill(created.temporaryPassword.password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByLabel('Password you signed in with').fill(created.temporaryPassword.password)
  await page.getByLabel('New password', { exact: true }).fill(password)
  await page.getByLabel('New password again').fill(password)
  await page.getByRole('button', { name: 'Save and continue' }).click()
  await page.getByRole('button', { name: 'Later' }).click()
  await page.waitForURL(/\/pnmt-admin\/$/)

  await page.goto('/pnmt-admin/account/security')
  const card = page.getByRole('region', { name: 'Passkeys and security keys' })
  await expect(card.getByText('No passkeys yet.')).toBeVisible()
  await expect(card.getByText('0 of 5')).toBeVisible()
  await card.getByRole('button', { name: 'Add a passkey or security key' }).click()
  const dialog = page.getByRole('dialog', { name: 'Add a passkey or security key' })
  await dialog.getByLabel(/^Name/).fill('YubiKey 5C')
  await shot(page, 'passkeys-01-add')
  await dialog.getByRole('button', { name: 'Add passkey or security key', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(card.getByText('YubiKey 5C', { exact: true })).toBeVisible()
  await expect(card.getByText('1 of 5')).toBeVisible()
  await expect(card.getByText('not used yet')).toBeVisible()
  expect(await key.credentials()).toHaveLength(1)
  await shot(page, 'passkeys-02-list')

  // Signed out: the password, then the key instead of a code.
  await page.context().clearCookies()
  await page.goto('/pnmt-admin/login')
  await page.getByLabel('Username').fill(username)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page).toHaveURL(/\/login\/2fa\?next=passkey/)
  await expect(page.getByRole('heading', { name: 'Passkey or security key' })).toBeVisible()
  await shot(page, 'passkeys-03-second-step')
  await page.getByRole('button', { name: 'Use a passkey or security key' }).click()
  await page.waitForURL(/\/pnmt-admin\/$/)

  await page.goto('/pnmt-admin/account/security')
  await expect(page.getByRole('region', { name: 'Passkeys and security keys' }).getByText(/last used/)).toBeVisible()
  expect(problems).toEqual([])
})

test('an admin sees the key and removes it, and the password alone signs in again', async ({ page }) => {
  expect(userId).not.toBe('')
  await signIn(page, 'admin')
  const user = await api<{ passkeyCount: number }>(page, 'GET', `/api/v1/users/${userId}`)
  expect(user.passkeyCount).toBe(1)
  await api(page, 'POST', `/api/v1/users/${userId}/reset-passkeys`)
  expect((await api<{ passkeyCount: number }>(page, 'GET', `/api/v1/users/${userId}`)).passkeyCount).toBe(0)

  await page.context().clearCookies()
  await page.goto('/pnmt-admin/login')
  await page.getByLabel('Username').fill(username)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('button', { name: 'Later' }).click()
  await page.waitForURL(/\/pnmt-admin\/$/)
})
