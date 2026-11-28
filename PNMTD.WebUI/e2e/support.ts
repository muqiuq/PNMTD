import { createHmac } from 'node:crypto'
import { existsSync, readFileSync, renameSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { deflateSync } from 'node:zlib'
import { expect, type Locator, type Page } from '@playwright/test'

const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'

/** RFC 6238 (SHA1, 6 digits, 30 s) for one time step, as the authenticator app computes it. */
export function codeAt(secret: string, step: number): string {
  const clean = secret.replace(/[\s=]/g, '').toUpperCase()
  let bits = ''
  for (const c of clean) {
    bits += alphabet.indexOf(c).toString(2).padStart(5, '0')
  }
  const key = Buffer.from(bits.match(/.{8}/g)!.map((b) => parseInt(b, 2)))
  const counter = Buffer.alloc(8)
  counter.writeBigUInt64BE(BigInt(step))
  const hash = createHmac('sha1', key).update(counter).digest()
  const start = hash[hash.length - 1]! & 0x0f
  const binary = hash.readUInt32BE(start) & 0x7fffffff
  return String(binary % 1_000_000).padStart(6, '0')
}

let lastStep = 0

/**
 * A code the server takes: within its one step of drift, and later than the last one used (each
 * code counts once). Waits for the next 30-second step when the window is used up.
 */
export async function freshCode(secret: string): Promise<string> {
  for (;;) {
    const now = Math.floor(Date.now() / 30_000)
    const step = Math.max(lastStep + 1, now)
    if (step <= now + 1) {
      lastStep = step
      return codeAt(secret, step)
    }
    await new Promise((resolve) => setTimeout(resolve, 1_000))
  }
}

/** Screenshots for review go to test-results/screens (not a test failure artefact). */
export async function shot(page: Page, name: string) {
  await page.screenshot({ path: `test-results/screens/${name}.png`, fullPage: false })
}

/**
 * Types a code into PrimeVue's InputOtp (one box per digit), as a person does after the page focused
 * the first box. Not after a click: InputOtp selects the clicked box again 1 ms later, which pulls
 * the focus back from the second box when the first digit follows the click at machine speed.
 */
export async function typeCode(page: Page, code: string) {
  await page.locator('.p-inputotp input').first().focus()
  await page.keyboard.type(code, { delay: 30 })
}

export function credentials() {
  const user = process.env.E2E_USER
  const password = process.env.E2E_PASSWORD
  if (!user || !password) {
    throw new Error('E2E_USER and E2E_PASSWORD (a user with a temporary password): tools/e2e.sh sets them.')
  }
  return { user, password }
}

/** Signs in as e2e-admin or e2e-viewer (no 2FA, own password) and skips the 2FA prompt. */
export async function signIn(page: Page, who: 'admin' | 'viewer' = 'admin') {
  const password = who === 'admin' ? process.env.E2E_ADMIN_PASSWORD : process.env.E2E_VIEWER_PASSWORD
  if (!password) {
    throw new Error('E2E_ADMIN_PASSWORD / E2E_VIEWER_PASSWORD: tools/e2e.sh sets them.')
  }
  await page.goto('/pnmt-admin/login')
  await page.getByLabel('Username').fill(`e2e-${who}`)
  await page.getByLabel('Password', { exact: true }).fill(password)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await page.getByRole('button', { name: 'Later' }).click()
  await page.waitForURL(/\/pnmt-admin\/$/)
}

/**
 * Script errors, CSP violations and Vue's warnings while a test runs (as pages.spec.ts collects them): call it first, and
 * expect the list to be empty at the end.
 */
export function collectProblems(page: Page): string[] {
  const problems: string[] = []
  page.on('pageerror', (e) => problems.push(`pageerror: ${e.message}`))
  page.on('console', (m) => {
    if (m.text().includes('Content Security Policy') || (m.type() === 'error' && m.text().includes('[Vue warn]'))) {
      problems.push(m.text().slice(0, 300))
    }
  })
  return problems
}

/**
 * Pastes a file into an element as Ctrl/⌘ V does after copying one: a ClipboardEvent carrying a DataTransfer with the file
 * (docs/locations-knowledge-plan.md §12).
 */
export async function pasteFile(target: Locator, name: string, type: string, bytes: Buffer) {
  await target.evaluate(
    (element, file) => {
      const data = Uint8Array.from(atob(file.data), (c) => c.charCodeAt(0))
      const transfer = new DataTransfer()
      transfer.items.add(new File([data], file.name, { type: file.type }))
      element.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }))
    },
    { name, type, data: bytes.toString('base64') },
  )
}

/** A PNG of one colour, written here: an image the server takes (PNG by its bytes, its size from the header). */
export function png(width: number, height: number, [r, g, b]: [number, number, number]): Buffer {
  const crcTable = Array.from({ length: 256 }, (_, n) => {
    let c = n
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1
    return c >>> 0
  })
  const crc = (bytes: Buffer) => {
    let c = 0xffffffff
    for (const byte of bytes) c = crcTable[(c ^ byte) & 0xff]! ^ (c >>> 8)
    return (c ^ 0xffffffff) >>> 0
  }
  const chunk = (type: string, data: Buffer) => {
    const typed = Buffer.concat([Buffer.from(type, 'ascii'), data])
    const length = Buffer.alloc(4)
    length.writeUInt32BE(data.length)
    const sum = Buffer.alloc(4)
    sum.writeUInt32BE(crc(typed))
    return Buffer.concat([length, typed, sum])
  }
  const header = Buffer.alloc(13)
  header.writeUInt32BE(width, 0)
  header.writeUInt32BE(height, 4)
  header[8] = 8 // bit depth
  header[9] = 2 // RGB
  const row = Buffer.concat([Buffer.from([0]), Buffer.from(Array.from({ length: width }, () => [r, g, b]).flat())])
  const pixels = deflateSync(Buffer.concat(Array.from({ length: height }, () => row)))
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', pixels),
    chunk('IEND', Buffer.alloc(0)),
  ])
}

/** A one-page PDF, enough for an attachment: PNMT stores any file that isn't an executable as it is. */
export function pdf(text: string): Buffer {
  const stream = `BT /F1 14 Tf 72 770 Td (${text.replace(/[()\\]/g, '')}) Tj ET`
  return Buffer.from(
    `%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n` +
      `3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >> endobj\n` +
      `4 0 obj << /Length ${stream.length} >> stream\n${stream}\nendstream endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n`,
    'ascii',
  )
}

/** A call to PNMT's API in the page's session, with the XSRF token unsafe calls echo; fails the test on an error. */
export async function api<T = unknown>(
  page: Page,
  method: 'GET' | 'POST' | 'PUT' | 'DELETE',
  path: string,
  data?: unknown,
): Promise<T> {
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    data,
    headers: { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) },
  })
  expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBeTruthy()
  return (response.status() === 204 ? null : await response.json()) as T
}

/** A server whose agent `pnmtd agent simulate` plays, on a host of its own (see {@link simulatedServer}). */
export interface SimulatedServer {
  /** The host's name, also the server's host name: "e2e-rb-lin". */
  host: string
  hostId: string
  sensorId: string
  /** As PNMT lists it: "e2e-rb-lin / Linux". */
  label: string
  /** The simulator's output so far. */
  log: () => string
  /** Deletes the server (which revokes its agent and ends the simulator), then its host. */
  remove: () => Promise<void>
}

interface ServerRow {
  sensorId: string
  connected: boolean
  name: string
  agentVersion: string | null
}

/**
 * A server online for the tests that need one (docs/fix-run1-plan.md §7.3, §8.4): a new host and a join token through the API, then
 * tools/e2e.sh starts `pnmtd agent simulate` with them in the app container (E2E_SIM_DIR). Answers once the server is online, or once
 * it went offline again for one with `--count` (it stops after so many heartbeats). Its flags as the simulator takes them:
 * `--allow-reboot`, `--no-reboot`, `--allow-remote-update`, `--count 1`.
 */
export async function simulatedServer(
  page: Page,
  host: string,
  platform: 'Linux' | 'Windows',
  flags: string[] = [],
): Promise<SimulatedServer> {
  const dir = process.env.E2E_SIM_DIR
  if (!dir) throw new Error('E2E_SIM_DIR (simulated agents): tools/e2e.sh sets it.')
  const created = await api<{ id: string }>(page, 'POST', '/api/v1/hosts', { name: host, enabled: true })
  const token = await api<{ token: string }>(page, 'POST', '/api/v1/agents/join-tokens', {
    hostId: created.id,
    name: null,
    validHours: 1,
    platform,
  })
  const args = ['--platform', platform.toLowerCase(), '--token', token.token, '--hostname', host, ...flags]
  writeFileSync(join(dir, `${host}.tmp`), args.join('\n') + '\n')
  renameSync(join(dir, `${host}.tmp`), join(dir, `${host}.args`))
  const logFile = join(dir, `${host}.log`)
  const log = () => (existsSync(logFile) ? readFileSync(logFile, 'utf8') : '')
  const once = flags.includes('--count')
  let row: ServerRow | undefined
  const online = expect
    .poll(
      async () => {
        const list = await api<{ items: ServerRow[] }>(page, 'GET', `/api/v1/agents/servers?hostId=${created.id}`)
        row = list.items[0]
        if (!row) return 'waiting'
        if (!once) return row.connected ? 'online' : 'joined'
        // --count: online for its heartbeats, then offline with what it reported.
        const detail = await api<{ heartbeat: unknown }>(page, 'GET', `/api/v1/agents/servers/${row.sensorId}`)
        return !row.connected && detail.heartbeat ? 'reported' : 'joined'
      },
      { message: `the simulated ${host} to come online`, timeout: 90_000, intervals: [1_000] },
    )
    .toBe(once ? 'reported' : 'online')
  await online.catch((e: Error) => {
    throw new Error(`${e.message}\nThe simulator's output:\n${log()}`)
  })
  const server = row!
  return {
    host,
    hostId: created.id,
    sensorId: server.sensorId,
    label: `${host} / ${server.name}`,
    log,
    remove: async () => {
      await api(page, 'DELETE', `/api/v1/sensors/${server.sensorId}`)
      await api(page, 'DELETE', `/api/v1/hosts/${created.id}`)
    },
  }
}

/**
 * After a spec of rollouts (docs/fix-run1-plan.md §8.4), also one that failed half way: its rollouts that haven't ended are stopped and its
 * presets deleted, by a part of their names only the spec uses.
 */
export async function endRollouts(page: Page, search: string) {
  const list = await api<{ items: { id: string; state: string }[] }>(
    page,
    'GET',
    `/api/v1/rollouts?search=${encodeURIComponent(search)}&pageSize=100`,
  )
  for (const r of list.items.filter((r) => ['Scheduled', 'Running', 'Paused'].includes(r.state))) {
    await api(page, 'POST', `/api/v1/rollouts/${r.id}/stop`)
  }
  const presets = await api<{ id: string; name: string }[]>(page, 'GET', '/api/v1/rollouts/presets')
  for (const p of presets.filter((p) => p.name.includes(search)))
    await api(page, 'DELETE', `/api/v1/rollouts/presets/${p.id}`)
}
