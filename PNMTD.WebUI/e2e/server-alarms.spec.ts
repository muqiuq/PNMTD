import { expect, test, type Page } from '@playwright/test'
import { collectProblems, shot, signIn } from './support'

/**
 * Servers' alarms (docs/fix-run1-plan.md §5.2, §5.6) on the seed's open ones: web-01's burst at root and www's sudo (964) and
 * deploy's logins (968), backup-srv's burst at administrator (954). The Overview's box and the Events tab's Configuration box,
 * the status strip's tag, acknowledging one with a note and all, each asked first, and the condition's event naming the person;
 * a viewer sees them without a button. Each test has its own server: the seeded alarms are gone once acknowledged.
 */
let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

/** A server's page through Hosts, which a viewer has too (Admin → Servers needs Servers: Manage). */
async function openServer(page: Page, host: string, sensor: 'Linux' | 'Windows') {
  await page.goto('/pnmt-admin/hosts')
  await page.getByRole('link', { name: host, exact: true }).click()
  await page.getByRole('link', { name: sensor, exact: true }).first().click()
  await expect(page.getByRole('navigation', { name: 'Server pages' })).toBeVisible()
}

// A tab's name may carry its badge ("Agent !" while offline).
const tab = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Server pages' }).getByRole('link', { name: new RegExp(`^${name}`) })

/** The status strip's tag, a link to the Overview: "3 alarms to acknowledge". */
const stripTag = (page: Page) => page.getByRole('link', { name: /alarms? to acknowledge$/ })

/** The newest event on the Events tab. */
const newestEvent = (page: Page) =>
  page.getByRole('region', { name: 'Events', exact: true }).locator('tbody tr').first()

test("a Linux server's alarms: one acknowledged with a note on the Overview, the rest at once on the Events tab", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await openServer(page, 'web-01', 'Linux')

  // The Overview's box: three open, with their codes, kinds and how often; the strip counts them.
  await expect(stripTag(page)).toHaveText('3 alarms to acknowledge')
  const box = page.getByRole('region', { name: 'Alarms' })
  const open = box.getByRole('list', { name: 'Open alarms' }).getByRole('listitem')
  await expect(open).toHaveCount(3)
  await expect(box).toContainText('3 alarms to acknowledge')
  const deploy = open.filter({ hasText: 'deploy logged in from 10.0.5.12 via SSH (admin)' })
  await expect(deploy).toContainText('968')
  await expect(deploy).toContainText('Login')
  await expect(deploy).toContainText('3×')
  await expect(open.filter({ hasText: 'Failed logins from 203.0.113.9' })).toContainText('964')
  await expect(open.filter({ hasText: 'www: not in sudoers' })).toContainText('Failed logins')
  await shot(page, 'server-alarms-overview')

  // Asked first: Cancel leaves it open.
  const acknowledgeDeploy = box.getByRole('button', {
    name: 'Acknowledge: deploy logged in from 10.0.5.12 via SSH (admin)',
  })
  await acknowledgeDeploy.click()
  const dialog = page.getByRole('dialog', { name: 'Acknowledge this alarm?' })
  await expect(dialog).toContainText('PNMT writes Acknowledged by you')
  await expect(dialog).toContainText('deploy logged in from 10.0.5.12 via SSH (admin)')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(dialog).toBeHidden()
  await expect(open).toHaveCount(3)

  // With a note: it ends, the strip follows.
  await acknowledgeDeploy.click()
  await dialog.getByLabel('A note for the event').fill('deploy runs from the CI runner')
  await shot(page, 'server-alarms-acknowledge')
  await dialog.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(open).toHaveCount(2)
  await expect(deploy).toHaveCount(0)
  await expect(stripTag(page)).toHaveText('2 alarms to acknowledge')

  // The Events tab: the condition written at once, naming who; the Configuration box holds the two still open.
  await tab(page, 'Events').click()
  await expect(newestEvent(page)).toContainText(
    'Acknowledged by Ada Admin (e2e-admin): deploy logged in from 10.0.5.12 via SSH (admin); note: deploy runs from the CI runner; now: ',
  )
  await expect(newestEvent(page)).toContainText('964')
  const config = page.getByRole('group', { name: 'To acknowledge' })
  await expect(config.getByRole('list', { name: 'Open alarms' }).getByRole('listitem')).toHaveCount(2)
  await config.getByRole('button', { name: 'Ended (1)' }).click()
  await expect(config.getByRole('list', { name: 'Ended alarms' })).toContainText(
    'acknowledged by Ada Admin (e2e-admin)',
  )
  await expect(config.getByRole('list', { name: 'Ended alarms' })).toContainText('deploy runs from the CI runner')

  // Acknowledge all…: both, asked first; OK again, the tag gone.
  await config.getByRole('button', { name: 'Acknowledge all…' }).click()
  const all = page.getByRole('dialog', { name: 'Acknowledge all 2 open alarms?' })
  await expect(all).toContainText('all 2 open alarms of web-01 / Linux')
  await all.getByRole('button', { name: 'Cancel' }).click()
  await expect(config.getByRole('list', { name: 'Open alarms' }).getByRole('listitem')).toHaveCount(2)
  await config.getByRole('button', { name: 'Acknowledge all…' }).click()
  await all.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(all).toBeHidden()
  await expect(config.getByText('No open alarms.')).toBeVisible()
  await expect(stripTag(page)).toHaveCount(0)
  await expect(newestEvent(page)).toContainText('Acknowledged by Ada Admin (e2e-admin): 2 alarms, the newest: ')
  await expect(newestEvent(page)).toContainText('260')
  await shot(page, 'server-alarms-events')

  // The Overview has nothing left to acknowledge; the Settings tab no longer points there.
  await tab(page, 'Overview').click()
  await expect(page.getByRole('navigation', { name: 'Server pages' })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Alarms' })).toHaveCount(0)
  await tab(page, 'Settings').click()
  await expect(page.getByText('Bursts of failed logins')).toBeVisible()
  await expect(page.getByText(/to acknowledge: acknowledge them on the Overview/)).toHaveCount(0)
})

test("a Windows server's alarm: a viewer sees it without a button, an admin acknowledges it on the Events tab", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page, 'viewer')
  await openServer(page, 'backup-srv', 'Windows')
  await expect(stripTag(page)).toHaveText('1 alarm to acknowledge')
  const box = page.getByRole('region', { name: 'Alarms' })
  await expect(box.getByRole('listitem')).toContainText(
    'Failed logins from 203.0.113.9: at least 10 in 10 min (users: administrator)',
  )
  await expect(box.getByRole('listitem')).toContainText('954')
  await expect(box.getByRole('button', { name: /^Acknowledge/ })).toHaveCount(0)
  await expect(box.getByText('Acknowledging needs Monitoring: Acknowledge.')).toBeVisible()
  // The Settings tab says where they are; the Events tab's box has no button either.
  await tab(page, 'Settings').click()
  await expect(page.getByText('1 alarm to acknowledge: acknowledge them on the Overview')).toBeVisible()
  await tab(page, 'Events').click()
  const config = page.getByRole('group', { name: 'To acknowledge' })
  await expect(config).toContainText('Failed logins from 203.0.113.9')
  await expect(config.getByRole('button', { name: /^Acknowledge/ })).toHaveCount(0)
  await shot(page, 'server-alarms-viewer')
  // Nor does the server let a viewer acknowledge.
  const sensorId = page.url().match(/sensors\/([0-9a-f-]{36})/)![1]
  const denied = await page.request.post(`/api/v1/sensors/${sensorId}/alarms/acknowledge`, {
    data: { note: null, confirmed: true },
  })
  expect(denied.status()).toBe(403)

  // An admin acknowledges the one alarm on the Events tab: there is no "all" for one.
  await page.context().clearCookies()
  await signIn(page)
  await page.goto(`/pnmt-admin/sensors/${sensorId}/events`)
  await expect(config.getByRole('button', { name: 'Acknowledge all…' })).toHaveCount(0)
  await config.getByRole('button', { name: /^Acknowledge: Failed logins from 203\.0\.113\.9/ }).click()
  const dialog = page.getByRole('dialog', { name: 'Acknowledge this alarm?' })
  await expect(dialog).toContainText('this alarm of backup-srv / Windows')
  await dialog.getByRole('button', { name: 'Acknowledge', exact: true }).click()
  await expect(dialog).toBeHidden()
  await expect(config.getByText('No open alarms.')).toBeVisible()
  await expect(stripTag(page)).toHaveCount(0)
  await expect(newestEvent(page)).toContainText(
    'Acknowledged by Ada Admin (e2e-admin): Failed logins from 203.0.113.9: at least 10 in 10 min (users: administrator)',
  )
  await expect(newestEvent(page)).toContainText('250')
  await expect(newestEvent(page)).not.toContainText('note:')
})
