import { expect, test, type Page } from '@playwright/test'
import { api, collectProblems, endRollouts, shot, signIn, simulatedServer, type SimulatedServer } from './support'

/**
 * Reboots and agent updates from PNMT (docs/fix-run1-plan.md §7.3, §8.3), and what a server allows PNMT (§5.5, panel 4), on servers
 * whose agents `pnmtd agent simulate` plays (tools/e2e.sh starts them): a Linux one that allows reboots at 04:00 and updates from PNMT,
 * a Windows one that allows neither, and a Linux one that reported once and went offline; the seed's web-01 and pve-01 are agents from
 * before both. A reboot asked for waits in the agent's heartbeat (the simulator never reboots), shows with Cancel and is cancelled;
 * *Update to x.y.z* starts a rollout of one, which the simulated agent goes through. Every server made here is deleted again.
 */
test.describe.configure({ mode: 'serial' })

let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

const run = Date.now().toString(36)
let lin: SimulatedServer
let win: SimulatedServer
let off: SimulatedServer
let setup: Page

test.beforeAll(async ({ browser }) => {
  test.setTimeout(150_000)
  setup = await browser.newPage()
  await signIn(setup)
  ;[lin, win, off] = await Promise.all([
    simulatedServer(setup, `e2e-rb-lin-${run}`, 'Linux', ['--allow-remote-update']),
    simulatedServer(setup, `e2e-rb-win-${run}`, 'Windows'),
    simulatedServer(setup, `e2e-rb-off-${run}`, 'Linux', ['--allow-remote-update', '--count', '1']),
  ])
})

test.afterAll(async () => {
  if (setup) await endRollouts(setup, run)
  for (const server of [lin, win, off]) await server?.remove()
  await setup?.close()
})

const tab = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Server pages' }).getByRole('link', { name: new RegExp(`^${name}`) })

async function seeded(page: Page, host: string): Promise<string> {
  const list = await api<{ items: { sensorId: string; host: { name: string } }[] }>(
    page,
    'GET',
    '/api/v1/agents/servers?pageSize=100',
  )
  return list.items.find((s) => s.host.name === host)!.sensorId
}

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&')

const nextTime = /(today|tomorrow) 04:00 server time, in \d+ (h|min)/

test('a reboot asked for, pending with Cancel on the strip and the overview, and cancelled; a viewer sees it without', async ({
  page,
  browser,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto(`/pnmt-admin/sensors/${lin.sensorId}`)
  await expect(page.getByText('Reboots from PNMT: at 04:00, every day')).toBeVisible()

  // The dialog says when the server reboots, as it allows it, in its own time, and asks for a reason.
  await page.getByRole('button', { name: 'Reboot…' }).click()
  const dialog = page.getByRole('dialog', { name: `Reboot ${lin.label}` })
  await expect(dialog).toContainText(/This server reboots at its next allowed time: /)
  await expect(dialog).toContainText(nextTime)
  await expect(dialog).toContainText('The server decides when: pnmt-agent config reboot on')
  await dialog.getByLabel('Reason').fill('e2e: kernel update')
  await shot(page, 'server-reboot-dialog')
  await dialog.getByRole('button', { name: 'Reboot', exact: true }).click()
  await expect(page.getByText('Reboot asked for')).toBeVisible()
  await expect(dialog).toBeHidden()

  // Pending: on the status strip and in the overview's agent panel, each with Cancel.
  const pending = /(today|tomorrow) 04:00 server time, asked for by Ada Admin \(e2e-admin\): e2e: kernel update/
  await expect(page.getByText('Reboot from PNMT', { exact: true })).toBeVisible()
  await expect(page.getByText(pending)).toHaveCount(2)
  await expect(page.getByRole('button', { name: 'Cancel', exact: true })).toHaveCount(2)
  await expect(page.getByText('Reboots from PNMT: at 04:00, every day')).toBeHidden()
  await shot(page, 'server-reboot-pending')

  // The More menu's Reboot… opens the same dialog, which says one is pending already.
  await page.getByRole('button', { name: 'More actions for the sensor' }).click()
  await page.getByRole('menuitem', { name: 'Reboot…' }).click()
  await expect(dialog).toContainText('A reboot is pending already:')
  await expect(dialog).toContainText('Asking again replaces it.')
  await dialog.getByRole('button', { name: 'Cancel' }).click()
  await expect(dialog).toBeHidden()

  // A viewer sees the reboot that waits, and can neither cancel it nor ask for one, nor update the agent, nor see rollouts.
  const viewer = await browser.newPage()
  await viewer.setViewportSize({ width: 1440, height: 1000 })
  await signIn(viewer, 'viewer')
  await viewer.goto(`/pnmt-admin/sensors/${lin.sensorId}`)
  await expect(viewer.getByText(pending).first()).toBeVisible()
  await expect(viewer.getByText(/Update available: \d/)).toBeVisible()
  await expect(viewer.getByRole('button', { name: 'Cancel', exact: true })).toHaveCount(0)
  await expect(viewer.getByRole('button', { name: /^Reboot/ })).toHaveCount(0)
  await expect(viewer.getByRole('button', { name: /^Update to/ })).toHaveCount(0)
  await expect(viewer.getByRole('button', { name: 'More actions for the sensor' })).toHaveCount(0)
  await tab(viewer, 'Agent').click()
  await expect(viewer.getByText('The server lets PNMT update its agent.')).toBeVisible()
  await expect(viewer.getByRole('button', { name: /^Update to/ })).toHaveCount(0)
  await viewer.goto('/pnmt-admin/admin/servers/rollouts')
  await viewer.waitForURL(/\/pnmt-admin\/$/)
  const refused = await viewer.request.get('/api/v1/rollouts')
  expect(refused.status()).toBe(403)
  await viewer.close()

  // Cancel on the strip: asked first, then the reboot no longer waits.
  await page.getByRole('button', { name: 'Cancel', exact: true }).first().click()
  const confirm = page.getByRole('alertdialog', { name: 'Cancel the reboot?' })
  await expect(confirm).toContainText('asked for by Ada Admin (e2e-admin)')
  await confirm.getByRole('button', { name: 'Cancel the reboot' }).click()
  await expect(page.getByText('Reboot cancelled')).toBeVisible()
  await expect(page.getByText(pending)).toHaveCount(0)
  await expect(page.getByText('Reboot from PNMT', { exact: true })).toBeHidden()
  await expect(page.getByText('Reboots from PNMT: at 04:00, every day')).toBeVisible()

  // The agent log has both.
  await tab(page, 'Agent').click()
  await expect(page.getByText(/Reboot requested by Ada Admin \(e2e-admin\) \(e2e: kernel update\)/)).toBeVisible()
  await expect(page.getByText(/was cancelled by Ada Admin \(e2e-admin\)/)).toBeVisible()
})

test('Reboot… greyed out with the reason: not allowed, offline, an older agent; and on the OS updates tab', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)

  // Not allowed on the server, with what allows it: the overview and the More menu.
  await page.goto(`/pnmt-admin/sensors/${win.sensorId}`)
  await expect(page.getByRole('button', { name: 'Reboot…' })).toBeDisabled()
  await expect(
    page.getByText(
      "Not allowed on the server: the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config reboot on, as an administrator allows reboots.",
    ),
  ).toBeVisible()
  await page.getByRole('button', { name: 'More actions for the sensor' }).click()
  await expect(page.getByRole('menuitem', { name: 'Reboot…' })).toHaveAttribute('aria-disabled', 'true')
  await page.keyboard.press('Escape')
  await shot(page, 'server-reboot-not-allowed')

  // Offline.
  await page.goto(`/pnmt-admin/sensors/${off.sensorId}`)
  await expect(page.getByRole('button', { name: 'Reboot…' })).toBeDisabled()
  await expect(page.getByText("The server is offline: its agent isn't connected.").first()).toBeVisible()

  // An agent from before reboots from PNMT.
  await page.goto(`/pnmt-admin/sensors/${await seeded(page, 'web-01')}`)
  await expect(page.getByRole('button', { name: 'Reboot…' })).toBeDisabled()
  await expect(
    page.getByText(/The agent doesn't know reboots from PNMT yet \(no reboot\.v1\): update it to/),
  ).toBeVisible()

  // The OS updates tab's reboot line (a new kernel on pve-01): Reboot at the next allowed time, greyed out the same way.
  await page.goto(`/pnmt-admin/sensors/${await seeded(page, 'pve-01')}/os-updates`)
  const state = page.getByRole('region', { name: 'OS updates', exact: true })
  await expect(state.getByText('reboot pending')).toBeVisible()
  await expect(state.getByRole('button', { name: 'Reboot at the next allowed time' })).toBeDisabled()
  await expect(state.getByText(/The agent doesn't know reboots from PNMT yet/)).toBeVisible()
  await shot(page, 'os-updates-reboot-line')
})

test('the Settings tab: what each server allows PNMT', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const panel = page.getByRole('region', { name: 'What this server allows PNMT' })

  // Linux, both allowed: the times, the next one, and config.yaml's lines.
  await page.goto(`/pnmt-admin/sensors/${lin.sensorId}/settings`)
  await expect(panel.getByText('allowed', { exact: true })).toHaveCount(2)
  await expect(panel.getByText('at 04:00, every day')).toBeVisible()
  await expect(panel.getByText(/^Next allowed time: /)).toContainText(nextTime)
  await expect(panel.getByText('PNMT may update the agent, in a rollout (Admin → Servers → Rollouts).')).toBeVisible()
  await expect(panel.getByText('pnmt-agent config reboot on', { exact: true })).toBeVisible()
  await expect(panel.getByText('pnmt-agent config remote-update on', { exact: true })).toBeVisible()
  await expect(panel).toContainText(
    "These settings are in /etc/pnmt-agent/config.yaml, as root; PNMT can't change them.",
  )
  await panel.scrollIntoViewIfNeeded()
  await shot(page, 'server-settings-remote-linux')

  // Windows, neither: off, each with the window's tab that changes it.
  await page.goto(`/pnmt-admin/sensors/${win.sensorId}/settings`)
  await expect(panel.getByText('off', { exact: true })).toHaveCount(2)
  await expect(panel.getByText("Off by default: only the server's admin switches it on.")).toBeVisible()
  await expect(panel).toContainText(
    "Changed on the server: the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config reboot on, as an administrator.",
  )
  await expect(panel).toContainText("These settings are in the PNMT Sensor window's Remote tab, as an administrator")
  await expect(panel.getByText('pnmt-agent config reboot on', { exact: true })).toHaveCount(0)
  await panel.scrollIntoViewIfNeeded()
  await shot(page, 'server-settings-remote-windows')

  // An agent from before both.
  await page.goto(`/pnmt-admin/sensors/${await seeded(page, 'web-01')}/settings`)
  await expect(panel.getByText('agent too old')).toHaveCount(2)
  await expect(panel).toContainText("The agent doesn't know updates from PNMT yet (no update.remote.v1)")
})

test('Update to x.y.z starts a rollout of one, which the agent goes through; greyed out with the reason', async ({
  page,
}) => {
  // The worker waits 90 s after PNMTD started (the agents reconnect), then takes a round every 10 s.
  test.setTimeout(240_000)
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  const detail = await api<{ server: { chosenVersion: string } }>(page, 'GET', `/api/v1/agents/servers/${off.sensorId}`)
  const version = detail.server.chosenVersion

  // Not possible: offline (the button greyed out, with why), and not allowed (the line that allows it).
  await page.goto(`/pnmt-admin/sensors/${off.sensorId}/agent`)
  await expect(page.getByRole('button', { name: `Update to ${version}` })).toBeDisabled()
  await expect(page.getByText("The server is offline: its agent isn't connected.")).toBeVisible()
  await page.goto(`/pnmt-admin/sensors/${win.sensorId}/agent`)
  await expect(page.getByRole('button', { name: /^Update to/ })).toHaveCount(0)
  await expect(
    page.getByText(
      "PNMT can start updates once the server allows them: the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config remote-update on, as an administrator.",
    ),
  ).toBeVisible()
  // The Windows overview's panel for an outdated agent.
  await tab(page, 'Overview').click()
  await expect(page.getByText('this agent is 0.0.0-sim')).toBeVisible()

  // The overview offers it (AgentUpdateHint), as the Agent tab does.
  await page.goto(`/pnmt-admin/sensors/${lin.sensorId}`)
  await expect(page.getByRole('button', { name: `Update to ${version}` })).toBeEnabled()
  await tab(page, 'Agent').click()
  await page.getByRole('button', { name: `Update to ${version}` }).click()
  const confirm = page.getByRole('alertdialog', { name: `Update the agent to ${version}?` })
  await expect(confirm).toContainText('A rollout of this server with the preset Default follows it')
  await confirm.getByRole('button', { name: 'Update', exact: true }).click()
  await expect(page.getByText('Update started')).toBeVisible()
  // "Started: rollout …", or already the tag "Updating (rollout …)" once the worker took the server.
  const name = `${lin.label} to ${version}`
  await page
    .getByRole('link', { name: new RegExp(`rollout "${escape(name)}"`) })
    .first()
    .click()

  // The rollout of one: the server in its canary, from → to, followed until it is back on the version and stable.
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByText('Agent update', { exact: true })).toBeVisible()
  await expect(page.getByText('Canary (1)')).toBeVisible()
  await expect(page.getByRole('link', { name: lin.label })).toBeVisible()
  await expect(page.getByText(`0.0.0-sim → ${version}`, { exact: true })).toBeVisible()
  await expect(page.getByText(`${lin.label}: back on ${version}.`)).toBeVisible({ timeout: 180_000 })
  await expect(page.getByText(/^\d+:\d\d left$/)).toBeVisible()
  await shot(page, 'rollout-of-one')

  // The server's strip says it is updating, in this rollout; the agent runs the new version.
  await page.goto(`/pnmt-admin/sensors/${lin.sensorId}`)
  const updating = page.getByRole('link', { name: `Updating (rollout "${name}")` })
  await expect(updating.first()).toBeVisible()
  await expect(page.getByText(/update available/i)).toHaveCount(0)
  await tab(page, 'Agent').click()
  await expect(
    page.getByText(new RegExp(`The last update from PNMT: 0\\.0\\.0-sim → ${escape(version)}`)),
  ).toBeVisible()
  await shot(page, 'server-updating')

  // Stopped, as every rollout made here is: the server goes on to its end.
  await updating.first().click()
  await page.getByRole('button', { name: 'Stop…' }).click()
  await page
    .getByRole('alertdialog', { name: `Stop ${name}?` })
    .getByRole('button', { name: 'Stop' })
    .click()
  await expect(page.getByText('stopped', { exact: true })).toBeVisible()
})
