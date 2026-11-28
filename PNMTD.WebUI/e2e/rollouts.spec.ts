import { expect, test, type Locator, type Page } from '@playwright/test'
import { api, collectProblems, endRollouts, shot, signIn, simulatedServer, type SimulatedServer } from './support'

/**
 * Rollouts (docs/fix-run1-plan.md §8.4) on servers whose agents `pnmtd agent simulate` plays (tools/e2e.sh starts them): a and b,
 * Linux agents that allow updates from PNMT; f, a Linux one whose upgrades fail; w, a Windows one that allows nothing; with the seed's
 * web-01 and pve-01, offline. Admin → Servers → Rollouts and its filters, the servers list's selection, the new-rollout form for both
 * kinds with its preview (the waves, the skipped servers and why, the estimate) and the presets, a rollout's page (its waves, filters,
 * timeline, Pause, Resume, Stop, Retry failed), *Updating (rollout …)* on a server, the strip on Admin → Servers and the dashboard's
 * card, and the rights. The worker runs: it waits 90 s after PNMTD started, then takes a round every 10 s, and at once after a change.
 * Every rollout made here ends (done or stopped), the preset is deleted, and the servers go again.
 */
test.describe.configure({ mode: 'serial' })

let problems: string[] = []
test.beforeEach(({ page }) => {
  problems = collectProblems(page)
})
test.afterEach(() => expect(problems).toEqual([]))

const run = Date.now().toString(36)
let a: SimulatedServer
let b: SimulatedServer
let f: SimulatedServer
let w: SimulatedServer
let setup: Page
let version = ''

test.beforeAll(async ({ browser }) => {
  test.setTimeout(150_000)
  setup = await browser.newPage()
  await signIn(setup)
  ;[a, b, f, w] = await Promise.all([
    simulatedServer(setup, `e2e-ro-a-${run}`, 'Linux', ['--allow-remote-update']),
    simulatedServer(setup, `e2e-ro-b-${run}`, 'Linux', ['--allow-remote-update']),
    simulatedServer(setup, `e2e-ro-f-${run}`, 'Linux', ['--fail-os-updates']),
    simulatedServer(setup, `e2e-ro-w-${run}`, 'Windows'),
  ])
  version = (await api<{ server: { chosenVersion: string } }>(setup, 'GET', `/api/v1/agents/servers/${a.sensorId}`))
    .server.chosenVersion
})

test.afterAll(async () => {
  if (setup) await endRollouts(setup, run)
  for (const server of [a, b, f, w]) await server?.remove()
  await setup?.close()
})

const preview = (page: Page) => page.getByRole('region', { name: /^Preview/ })
/** A wave's block, by its heading: "Canary (1)", "Wave 2 (3)", "Skipped (2)". */
const wave = (scope: Locator, heading: string) =>
  scope.locator('.wave', { has: scope.page().getByRole('heading', { name: heading, exact: true }) })
const row = (page: Page, label: string) =>
  page.getByRole('row').filter({ has: page.getByRole('link', { name: label, exact: true }) })

/** A number field of the options, as a person types it. */
async function number(page: Page, label: string, value: number) {
  const field = page.getByRole('spinbutton', { name: label, exact: true })
  await field.click()
  await field.press('ControlOrMeta+a')
  await field.pressSequentially(String(value))
  await field.press('Tab')
}

async function start(page: Page, what: string) {
  await page.getByRole('button', { name: 'Start rollout' }).click()
  const confirm = page.getByRole('alertdialog', { name: 'Start this rollout?' })
  await expect(confirm).toContainText(what)
  await confirm.getByRole('button', { name: 'Start', exact: true }).click()
  await expect(page.getByText('Rollout started')).toBeVisible()
  await page.waitForURL(/\/admin\/servers\/rollouts\/[0-9a-f-]{36}$/)
}

async function stop(page: Page, name: string) {
  await page.getByRole('button', { name: 'Stop…' }).click()
  await page
    .getByRole('alertdialog', { name: `Stop ${name}?` })
    .getByRole('button', { name: 'Stop', exact: true })
    .click()
  await expect(page.getByText('stopped', { exact: true })).toBeVisible()
}

test("the servers list's selection opens a new rollout of those servers, for either kind", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/servers')
  await row(page, a.label).getByRole('checkbox').check()
  await row(page, 'web-01 / Linux').getByRole('checkbox').check()
  await expect(page.getByText('2 selected')).toBeVisible()
  await shot(page, 'servers-selection')
  await page.getByRole('button', { name: 'Update agents…' }).click()
  await expect(page).toHaveURL(/\/admin\/servers\/rollouts\/new\?kind=AgentUpdate&ids=/)

  // These servers: the one with an outdated agent in the canary, web-01 skipped as it runs the version already.
  await expect(page.getByRole('button', { name: 'These servers' })).toHaveAttribute('aria-pressed', 'true')
  await expect(preview(page)).toContainText('1 server in 1 wave')
  await expect(wave(preview(page), 'Canary (1)')).toContainText(a.label)
  await expect(wave(preview(page), 'Canary (1)')).toContainText(`0.0.0-sim → ${version}`)
  await expect(wave(preview(page), 'Skipped (1)')).toContainText('web-01 / Linux')
  await expect(wave(preview(page), 'Skipped (1)')).toContainText(`Runs ${version} already.`)

  // OS updates take the Linux ones: web-01 offline, after the canary.
  await page.goto('/pnmt-admin/admin/servers')
  await row(page, a.label).getByRole('checkbox').check()
  await row(page, 'web-01 / Linux').getByRole('checkbox').check()
  await row(page, w.label).getByRole('checkbox').check()
  await expect(page.getByText('3 selected')).toBeVisible()
  await page.getByRole('button', { name: 'OS updates…' }).click()
  await expect(page).toHaveURL(/\/admin\/servers\/rollouts\/new\?kind=OsUpdate&ids=/)
  await expect(page.getByRole('button', { name: 'OS update (Linux)' })).toHaveAttribute('aria-pressed', 'true')
  await expect(preview(page)).toContainText('2 servers in 2 waves')
  await expect(wave(preview(page), 'Canary (1)')).toContainText(a.label)
  await expect(wave(preview(page), 'Wave 2 (1)')).toContainText('web-01 / Linux')
  await expect(wave(preview(page), 'Wave 2 (1)')).toContainText('offline')
  await expect(preview(page)).toContainText('1 server offline now: taken when they are back, until the rollout ends.')
  await expect(preview(page)).not.toContainText(w.label)
  await shot(page, 'rollout-new-selection')
})

test('Servers: Run alone: the Rollouts tab and OS updates, not agent updates', async ({ page, browser }) => {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await signIn(page)
  // The viewer joins a group with Servers: Run for this test.
  const group = await api<{ id: string }>(page, 'POST', '/api/v1/groups', {
    name: `e2e rollouts ${run}`,
    description: 'Servers: Run, for the rollouts spec',
    rights: { Monitoring: 'View', Servers: 'Run' },
  })
  try {
    const users = await api<{ items: { id: string; username: string }[] }>(
      page,
      'GET',
      '/api/v1/users?search=e2e-viewer',
    )
    await api(page, 'PUT', `/api/v1/groups/${group.id}/members`, {
      userIds: [users.items.find((u) => u.username === 'e2e-viewer')!.id],
    })
    const runner = await browser.newPage()
    await runner.setViewportSize({ width: 1440, height: 1000 })
    await signIn(runner, 'viewer')
    await runner.goto('/pnmt-admin/admin/servers/rollouts')
    const tabs = runner.getByRole('navigation', { name: 'Servers', exact: true })
    await expect(tabs.getByRole('link')).toHaveText(['Rollouts'])
    await expect(runner.getByRole('button', { name: 'OS updates…' })).toBeVisible()
    await expect(runner.getByRole('button', { name: 'Update agents…' })).toHaveCount(0)
    await runner.getByRole('button', { name: 'OS updates…' }).click()
    await expect(runner.getByRole('button', { name: 'Agent update' })).toBeDisabled()
    await expect(runner.getByRole('button', { name: 'OS update (Linux)' })).toHaveAttribute('aria-pressed', 'true')
    await expect(preview(runner)).toContainText(a.label)
    const xsrf = (await runner.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
    const refused = await runner.request.post('/api/v1/rollouts/preview', {
      data: { kind: 'AgentUpdate', servers: { ids: [a.sensorId] } },
      headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
    })
    expect(refused.status()).toBe(403)
    expect((await refused.json()).code).toBe('missing_right')

    // On a server: Reboot…, but no Update to x.y.z (Servers: Manage).
    await runner.goto(`/pnmt-admin/sensors/${a.sensorId}`)
    await expect(runner.getByRole('button', { name: 'Reboot…' })).toBeEnabled()
    await expect(runner.getByRole('button', { name: /^Update to/ })).toHaveCount(0)
    await expect(runner.getByText('The server lets PNMT update its agent.')).toBeVisible()
    await runner.close()
  } finally {
    await api(page, 'DELETE', `/api/v1/groups/${group.id}`)
  }
})

test('an agent-update rollout from the form: the preview, a preset saved, changed and deleted; paused, resumed and done', async ({
  page,
}) => {
  test.setTimeout(300_000)
  await page.setViewportSize({ width: 1440, height: 1200 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/servers/rollouts')
  await page.getByRole('button', { name: 'Update agents…' }).click()
  await expect(page).toHaveURL(/\/admin\/servers\/rollouts\/new\?kind=AgentUpdate$/)

  // A filter, outdated agents only: a in the canary, b in the next wave; the ones that don't allow it skipped, with the line that would.
  await expect(page.getByRole('checkbox', { name: 'Outdated agents only' })).toBeChecked()
  await expect(preview(page)).toContainText('2 servers in 2 waves, about 34 min')
  await expect(wave(preview(page), 'Canary (1)')).toContainText(a.label)
  await expect(wave(preview(page), 'Wave 2 (1)')).toContainText(b.label)
  const skipped = wave(preview(page), 'Skipped (2)')
  await expect(skipped.getByRole('row', { name: new RegExp(f.label) })).toContainText(
    'Not allowed on the server: pnmt-agent config remote-update on as root, or agent_update: remote: true in /etc/pnmt-agent/config.yaml allows updates from PNMT.',
  )
  await expect(skipped.getByRole('row', { name: new RegExp(w.label) })).toContainText(
    "Not allowed on the server: the PNMT Sensor window's Remote tab, or pnmt-sensor.exe config remote-update on, as an administrator allows updates from PNMT.",
  )
  await expect(preview(page)).toContainText(`The agents get ${version}, pinned`)
  await shot(page, 'rollout-new-agents')

  // A preset: saved from the options as they were changed, changed again, chosen again, and deleted.
  const presets = page.getByRole('combobox', { name: 'Preset' })
  const stable = page.getByRole('spinbutton', { name: 'Then stable for', exact: true })
  const canary = page.getByRole('spinbutton', { name: 'Canary', exact: true })
  const preset = `e2e fast ${run}`
  await expect(presets).toHaveText('Default')
  await number(page, 'Then stable for', 0)
  await number(page, 'Between waves', 0)
  await expect(preview(page)).toContainText('2 servers in 2 waves, about 4 min')
  await page.getByRole('button', { name: 'Save as preset…' }).click()
  const saving = page.getByRole('dialog', { name: 'Save as preset' })
  await saving.getByRole('textbox', { name: 'Name' }).fill(preset)
  await saving.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByText(`Preset ${preset} saved`)).toBeVisible()
  await expect(presets).toHaveText(preset)
  await expect(stable).toHaveValue('0 min')
  await expect(preview(page)).toContainText('2 servers in 2 waves, about 4 min')
  await number(page, 'Canary', 0)
  await expect(preview(page)).toContainText('2 servers in 1 wave, about 2 min')
  await page.getByRole('button', { name: 'Save to preset' }).click()
  await page
    .getByRole('alertdialog', { name: `Change the preset ${preset}?` })
    .getByRole('button', { name: 'Change preset' })
    .click()
  await expect(page.getByText(`Preset ${preset} changed`)).toBeVisible()
  await page.reload()
  await expect(presets).toHaveText('Default')
  await expect(stable).toHaveValue('10 min')
  await expect(canary).toHaveValue('1 alone')
  await presets.click()
  await page.getByRole('option', { name: preset }).click()
  await expect(stable).toHaveValue('0 min')
  await expect(canary).toHaveValue('0 alone')
  await expect(preview(page)).toContainText('2 servers in 1 wave, about 2 min')
  await shot(page, 'rollout-new-preset')
  await page.getByRole('button', { name: `Delete the preset ${preset}` }).click()
  await page
    .getByRole('alertdialog', { name: `Delete the preset ${preset}?` })
    .getByRole('button', { name: 'Delete' })
    .click()
  await expect(page.getByText(`Preset ${preset} deleted`)).toBeVisible()
  await expect(presets).toHaveText('Default')
  await expect(stable).toHaveValue('10 min')
  await presets.click()
  await expect(page.getByRole('option', { name: preset })).toHaveCount(0)
  await page.keyboard.press('Escape')

  // Default, with no stable period and no pause between the waves, under a name of its own.
  await number(page, 'Then stable for', 0)
  await number(page, 'Between waves', 0)
  const name = `e2e agents ${run}`
  await page.getByRole('textbox', { name: 'Name' }).fill(name)
  await expect(preview(page)).toContainText('about 4 min')
  await start(page, 'Agent update of 2 servers in 2 wave(s).')

  // Its page: the waves with their servers, the skipped ones, filters, Pause and Resume, the options read only, the timeline.
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByRole('region', { name: new RegExp(`^Agents to ${version}`) })).toBeVisible()
  const servers = page.getByRole('region', { name: /^Servers/ })
  await expect(wave(servers, 'Canary (1)')).toContainText(a.label)
  await expect(wave(servers, 'Wave 2 (1)')).toContainText(b.label)
  await expect(wave(servers, 'Skipped (2)')).toContainText(f.label)
  await page.getByRole('button', { name: 'Pause' }).click()
  await expect(page.getByText('Paused: the running servers finish')).toBeVisible()
  await expect(page.getByText('paused', { exact: true })).toBeVisible()
  const timeline = page.getByRole('region', { name: 'Timeline' })
  await expect(timeline).toContainText('Paused by Ada Admin (e2e-admin): the running servers finish, none starts.')
  await expect(timeline).toContainText(
    `Created by Ada Admin (e2e-admin): agent ${version} on 2 servers in 2 waves; 2 skipped; started.`,
  )
  await servers.getByRole('button', { name: 'Skipped' }).click()
  await expect(servers.getByRole('link', { name: w.label })).toBeVisible()
  await expect(servers.getByRole('link', { name: b.label })).toHaveCount(0)
  await servers.getByRole('button', { name: 'All' }).click()
  await page.getByRole('button', { name: /^Options/ }).click()
  await expect(page.getByText('back within 5 min, stable for 0 min, state not worse')).toBeVisible()
  await shot(page, 'rollout-agents-paused')
  await page.getByRole('button', { name: 'Resume' }).click()
  await expect(page.getByText('Resumed', { exact: true })).toBeVisible()

  // To its end: each agent updated, back on the version, done; then the second wave.
  await expect(page.getByRole('img', { name: /^2 of 2 done/ })).toBeVisible({ timeout: 240_000 })
  await expect(page.getByText('done', { exact: true })).toHaveCount(3)
  await expect(timeline).toContainText(`${a.label}: back on ${version}.`)
  await expect(timeline).toContainText(`${b.label}: back on ${version}.`)
  await expect(timeline).toContainText('Wave 2 started.')
  await shot(page, 'rollout-agents-done')

  // The list, filtered by kind and state.
  await page.goto('/pnmt-admin/admin/servers/rollouts')
  await page.getByRole('combobox', { name: 'Kind' }).click()
  await page.getByRole('option', { name: 'Agent updates' }).click()
  await page.getByRole('combobox', { name: 'State' }).click()
  await page.getByRole('option', { name: 'Done' }).click()
  await expect(page.getByRole('link', { name, exact: true })).toBeVisible()
  await shot(page, 'rollouts-list')
  await page.getByRole('combobox', { name: 'State' }).click()
  await page.getByRole('option', { name: 'Running' }).click()
  await expect(page.getByRole('link', { name, exact: true })).toHaveCount(0)
  await page.getByRole('combobox', { name: 'Kind' }).click()
  await page.getByRole('option', { name: 'OS updates' }).click()
  await page.getByRole('combobox', { name: 'State' }).click()
  await page.getByRole('option', { name: 'Done' }).click()
  await expect(page.getByRole('link', { name, exact: true })).toHaveCount(0)
})

test("an OS-update rollout from the form: its preview; Updating on the server, the strips and the dashboard's card; Stop", async ({
  page,
  browser,
}) => {
  test.setTimeout(300_000)
  await page.setViewportSize({ width: 1440, height: 1200 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/servers/rollouts')
  await page.getByRole('button', { name: 'OS updates…' }).click()
  await expect(page.getByRole('button', { name: 'OS update (Linux)' })).toHaveAttribute('aria-pressed', 'true')

  // Every Linux server with updates pending, least important first; the seed's two offline.
  await expect(preview(page)).toContainText('5 servers in 2 waves')
  await expect(wave(preview(page), 'Canary (1)')).toContainText(a.label)
  const second = wave(preview(page), 'Wave 2 (4)')
  for (const label of [b.label, f.label, 'pve-01 / Linux', 'web-01 / Linux']) await expect(second).toContainText(label)
  await expect(second).toContainText('6 pending, 4 security')
  await expect(preview(page)).toContainText('2 servers offline now')
  await expect(preview(page)).toContainText(
    'apt-get upgrade --with-new-pkgs on every server, after apt-get update just before it.',
  )

  // A full upgrade skips the server whose upgrade would remove a package, unless that is wanted.
  await page.getByRole('button', { name: 'Full upgrade', exact: true }).click()
  await expect(wave(preview(page), 'Skipped (1)')).toContainText(
    'Its full upgrade would remove libpve-u2f-server-perl (servers whose upgrade removes packages are skipped).',
  )
  await page.getByRole('checkbox', { name: /Take servers whose upgrade would remove packages/ }).check()
  await expect(wave(preview(page), 'Wave 2 (4)')).toContainText('removes libpve-u2f-server-perl')
  await shot(page, 'rollout-new-os-full')
  await page.getByRole('button', { name: 'Upgrade', exact: true }).click()

  // Excluded: f and the seed's.
  await page.locator('.p-multiselect', { has: page.getByRole('combobox', { name: 'Excluded' }) }).click()
  for (const label of [f.label, 'pve-01 / Linux', 'web-01 / Linux'])
    await page.getByRole('option', { name: label }).click()
  await page.keyboard.press('Escape')
  await expect(preview(page)).toContainText('2 servers in 2 waves')
  await expect(wave(preview(page), 'Skipped (3)').getByText('Excluded from this rollout.')).toHaveCount(3)

  // a stays stable for 3 minutes: long enough to see it updating.
  await number(page, 'Then stable for', 3)
  await number(page, 'Between waves', 0)
  const name = `e2e os ${run}`
  await page.getByRole('textbox', { name: 'Name' }).fill(name)
  await start(page, 'OS update of 2 servers in 2 wave(s).')
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()
  await expect(page.getByRole('region', { name: /^apt-get upgrade/ })).toBeVisible()

  // a's run: apt-get update, then the upgrade, then stable, with what it did and its log.
  const servers = page.getByRole('region', { name: /^Servers/ })
  const canary = wave(servers, 'Canary (1)')
  await expect(canary.getByText(/^\d+:\d\d left$/)).toBeVisible({ timeout: 180_000 })
  await expect(canary).toContainText('6 upgraded, 0 installed, 0 removed')
  await expect(canary).toContainText('Still on old libraries: ssh.service')
  await canary.getByRole('button', { name: 'Log' }).click()
  await expect(canary.getByText(/Setting up openssl/).first()).toBeVisible()
  await canary.getByRole('button', { name: 'Hide log' }).click()
  const timeline = page.getByRole('region', { name: 'Timeline' })
  await expect(timeline).toContainText(`${a.label}: apt-get update first.`)
  await expect(timeline).toContainText(`${a.label}: apt-get upgrade succeeded.`)
  await expect(page.getByText(/\S \(without the window or offline servers\)$/)).toBeVisible()
  await shot(page, 'rollout-os-stable')
  const rollout = page.url()

  // Updating, on the server's strip; Admin → Servers' strip; the dashboard's card, linked for Servers: Run only.
  await page.goto(`/pnmt-admin/sensors/${a.sensorId}`)
  await expect(page.getByRole('link', { name: `Updating (rollout "${name}")` }).first()).toBeVisible()
  await page.goto('/pnmt-admin/admin/servers')
  await expect(page.getByRole('link', { name: /rollouts? running: .*0 of 2/ })).toBeVisible()
  await page.goto('/pnmt-admin/')
  const card = page.getByRole('region', { name: 'OS updates', exact: true })
  await expect(card.getByRole('link', { name: `Rollout "${name}"` })).toBeVisible()
  await card.scrollIntoViewIfNeeded()
  await shot(page, 'dashboard-os-updates-rollout')
  const viewer = await browser.newPage()
  await signIn(viewer, 'viewer')
  const theirs = viewer.getByRole('region', { name: 'OS updates', exact: true })
  await expect(theirs.getByText(`Rollout "${name}"`)).toBeVisible()
  await expect(theirs.getByRole('link', { name: `Rollout "${name}"` })).toHaveCount(0)
  await viewer.close()

  // Stop: a goes on to its end, b doesn't start.
  await page.goto(rollout)
  await stop(page, name)
  await expect(wave(servers, 'Wave 2 (1)')).toContainText('The rollout was stopped by Ada Admin (e2e-admin).')
  await expect(timeline).toContainText(
    'Stopped by Ada Admin (e2e-admin): the running servers finish, 1 server not started.',
  )
  await page.goto('/pnmt-admin/admin/servers')
  await expect(page.getByRole('link', { name: /rollouts? running/ })).toHaveCount(0)
})

test('a failed server pauses its rollout for a person; Retry failed takes it once more; Stop', async ({ page }) => {
  test.setTimeout(300_000)
  await page.setViewportSize({ width: 1440, height: 1200 })
  await signIn(page)
  await page.goto('/pnmt-admin/admin/servers')
  await row(page, f.label).getByRole('checkbox').check()
  await page.getByRole('button', { name: 'OS updates…' }).click()
  await expect(wave(preview(page), 'Canary (1)')).toContainText(f.label)
  await number(page, 'Then stable for', 0)
  await start(page, 'OS update of 1 server in 1 wave(s).')
  const name = `${f.label}: OS upgrade`
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible()

  // Its upgrade fails: the rollout pauses and waits for a person.
  const failure = 'The run failed: E: Sub-process /usr/bin/dpkg returned an error code (1)'
  await expect(
    page.getByText(`Paused, waiting for a person: After 1 failure: ${f.label} failed: ${failure}`),
  ).toBeVisible({
    timeout: 180_000,
  })
  const servers = page.getByRole('region', { name: /^Servers/ })
  await servers.getByRole('button', { name: 'Failed' }).click()
  await expect(servers.getByRole('link', { name: f.label })).toBeVisible()
  await expect(servers).toContainText(failure)
  await servers.getByRole('button', { name: 'All' }).click()
  await shot(page, 'rollout-failed')

  // Retry failed: once more, and it fails again.
  await page.getByRole('button', { name: 'Retry failed' }).click()
  await expect(page.getByText('The failed servers go once more')).toBeVisible()
  const timeline = page.getByRole('region', { name: 'Timeline' })
  await expect(timeline).toContainText(`Failed servers retried by Ada Admin (e2e-admin); once more: ${f.label}.`)
  await expect(timeline.getByText(/It waits for a person: Resume, Retry failed or Stop\.$/)).toHaveCount(2, {
    timeout: 180_000,
  })

  // Stop ends it, handled: nothing waits for a person any more.
  await stop(page, name)
  await expect(page.getByText(/waiting for a person/)).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Mark handled' })).toHaveCount(0)
})
