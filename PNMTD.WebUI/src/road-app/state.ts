import { computed, reactive } from 'vue'
import type { RoadView } from '@/roadboard/types'
import { api, RoadError } from './net'
import { assertBiometric, checkPinLocally, localLock, mergeLock, rememberPin, saveLocalLock } from './lock'
import { dropOld, prefs, read, remove, savePrefs, wipe, write } from './storage'
import { appVersion, applyIfCalm, applyUpdate, checkForUpdate } from './updates'
import { savedDesign } from '@/roadboard/designs'
import { maybeUnicorn } from './unicorn'

/**
 * The app's state (docs/roadboard-plan.md §10.4, §5.5, §5.7): what is shown, whether PNMT answers, the lock, and the poll. Nothing here
 * waits for the network before drawing; every request ends within its timeout.
 */
export type Page = 'status' | 'plan' | 'info' | 'devices' | 'lock' | 'stored' | 'message'
export type Phase = 'start' | 'connect' | 'unconnected' | 'app' | 'message'

const pages: Page[] = ['status', 'plan', 'info', 'devices', 'lock', 'stored', 'message']

export const road = reactive({
  phase: 'start' as Phase,
  page: 'status' as Page,
  code: null as string | null,
  view: null as RoadView | null,
  viewAt: null as number | null,
  online: true,
  offlineSince: null as number | null,
  locked: false,
  lockRequired: false,
  covered: false,
  message: null as { title: string; text: string } | null,
  /** Sheets, dialogs and saves in flight: an update waits for none of them to be open (§10.5). */
  busy: 0,
  typingPin: false,
  pending: null as { pin?: string; assertion?: Record<string, unknown> } | null,
  unlockError: null as string | null,
  justConnected: false,
  /** The design this browser shows (§11.1): null for Default. Kept outside the app's data, so a disconnect doesn't reset it. */
  design: savedDesign()?.id ?? null,
})

export const calm = computed(() => road.busy === 0 && !road.typingPin)

let timer: ReturnType<typeof setTimeout> | null = null
let failures = 0
let hiddenAt: number | null = null
let polling = false

const LINK = /pnmr_[A-Za-z0-9_-]{43}/

/** The link's code in the address (/pnmt-road/pnmr_…), or in a pasted text. */
export function codeIn(text: string): string | null {
  return LINK.exec(text)?.[0] ?? null
}

function pageFromPath(): Page {
  const last = location.pathname.replace(/^\/pnmt-road\/?/, '').split('/')[0] ?? ''
  return (pages as string[]).includes(last) ? (last as Page) : 'status'
}

export function go(page: Page, replace = false): void {
  road.page = page
  const path = page === 'status' ? '/pnmt-road/' : `/pnmt-road/${page}`
  if (location.pathname !== path) {
    if (replace) history.replaceState(null, '', path)
    else history.pushState(null, '', path)
  }
}

function lockOn(): boolean {
  const lock = localLock()
  return !!lock && lock.kind !== 'Off'
}

function online(): void {
  road.online = true
  road.offlineSince = null
  failures = 0
}

function offline(): void {
  if (road.online) road.offlineSince = road.viewAt ?? Date.now()
  road.online = false
}

/** PNMT says the device is gone (§5.5): log out and delete everything. */
export function disconnected(): void {
  wipe()
  road.view = null
  road.viewAt = null
  road.locked = false
  road.lockRequired = false
  road.pending = null
  road.phase = 'unconnected'
  go('status', true)
}

/** "Disconnect this device": at once; without a connection the removal is sent at the next one (§5.5). */
export async function disconnect(): Promise<void> {
  const id = road.view?.device.id ?? read<{ id: string }>('device')?.data.id
  disconnected()
  if (id) {
    write('pending', { deviceId: id })
    await sendPendingDisconnect()
  }
}

async function sendPendingDisconnect(): Promise<void> {
  const pending = read<{ deviceId: string }>('pending')
  if (!pending) return
  try {
    await api.del(`/devices/${pending.data.deviceId}`)
    remove('pending')
  } catch (e) {
    if (e instanceof RoadError && e.kind !== 'offline') remove('pending')
  }
}

function schedule(ms: number): void {
  if (timer) clearTimeout(timer)
  timer = setTimeout(() => void poll(), ms)
}

function backoff(): number {
  failures++
  return [5, 10, 20, 40, 60][Math.min(failures, 5) - 1]! * 1000
}

/** One poll (§10.4): the view, stored; or the bar; never a wait. */
export async function poll(): Promise<void> {
  if (polling || road.phase === 'connect' || road.phase === 'unconnected') return
  polling = true
  try {
    const view = await api.get<RoadView>('/view')
    online()
    road.view = view
    road.viewAt = Date.now()
    road.lockRequired = false
    road.message = null
    if (road.phase !== 'app') road.phase = 'app'
    write('view', view)
    write('device', { id: view.device.id })
    mergeLock(view.lock)
    savePrefs({ offlineDays: view.offlineDays })
    if (view.lock.kind === 'Off') road.locked = false
    if (view.appVersion !== appVersion && appVersion !== 'dev') void checkForUpdate()
    applyIfCalm(calm.value)
    schedule(view.refreshSeconds * 1000)
  } catch (e) {
    const error = e instanceof RoadError ? e : new RoadError('offline', 0, 'offline', String(e))
    switch (error.kind) {
      case 'unknown':
        disconnected()
        return
      case 'locked':
        online()
        if (road.pending && (await prove())) {
          polling = false
          return poll()
        }
        road.locked = true
        await refreshLock()
        schedule((road.view?.refreshSeconds ?? 60) * 1000)
        break
      case 'lock_required':
        online()
        road.lockRequired = true
        road.phase = 'app'
        go('lock', true)
        schedule(60_000)
        break
      case 'off':
      case 'no_right':
        online()
        road.message = {
          title: error.kind === 'off' ? 'The roadboard is switched off' : 'No access',
          text: error.message,
        }
        road.phase = road.view ? 'app' : 'message'
        schedule(60_000)
        break
      case 'too_old':
        applyUpdate()
        schedule(60_000)
        break
      default:
        offline()
        if (road.view) road.phase = 'app'
        schedule(backoff())
    }
  } finally {
    polling = false
  }
}

/** The lock's state while locked: the challenge for biometrics and the kind, from GET /lock. */
async function refreshLock(): Promise<void> {
  try {
    mergeLock(await api.get('/lock'))
  } catch {
    // Offline or refused: the local record stays.
  }
}

/** Sends the proof of an unlock made without a connection (§5.7). */
async function prove(): Promise<boolean> {
  const pending = road.pending
  if (!pending) return false
  try {
    await api.post('/unlock', pending.assertion ? { assertion: pending.assertion } : { pin: pending.pin })
    road.pending = null
    return true
  } catch (e) {
    if (e instanceof RoadError && e.kind === 'unknown') disconnected()
    else if (e instanceof RoadError && e.kind !== 'offline') road.pending = null
    return false
  }
}

function unlocked(): void {
  road.locked = false
  road.unlockError = null
  road.typingPin = false
  const lock = localLock()
  if (lock) saveLocalLock({ ...lock, failures: 0 })
  void poll()
}

/** The PIN (§5.7): checked by PNMT when it answers, else against the local hash; ten wrong delete everything. */
export async function unlockWithPin(pin: string): Promise<void> {
  road.unlockError = null
  try {
    await api.post('/unlock', { pin })
    road.pending = null
    if (!localLock()?.hash) await rememberPin(pin)
    unlocked()
  } catch (e) {
    const error = e as RoadError
    if (error.kind === 'unknown') {
      disconnected()
      return
    }
    if (error.kind === 'offline') {
      const ok = await checkPinLocally(pin)
      if (ok === true) {
        road.pending = { pin }
        unlocked()
        return
      }
      if (ok === null) {
        road.unlockError = 'Unlocking needs a connection on this device.'
        return
      }
      const lock = localLock()!
      const count = (lock.failures ?? 0) + 1
      if (count >= 10) {
        await disconnect()
        return
      }
      saveLocalLock({ ...lock, failures: count })
      road.unlockError = `Wrong PIN. ${10 - count} tries left.`
      return
    }
    if (error.code === 'pin_wrong') {
      const left = Number(error.body.left ?? 0)
      const lock = localLock()
      if (lock) saveLocalLock({ ...lock, failures: 10 - left })
      road.unlockError = `Wrong PIN. ${left} ${left === 1 ? 'try' : 'tries'} left.`
    } else if (error.code === 'pin_wait') {
      road.unlockError = `Wait ${error.body.seconds ?? 30} s before the next try.`
    } else {
      road.unlockError = error.message
    }
  }
}

/** Biometrics (§5.7): the phone checks the finger or the face; without a connection the proof is sent later. */
export async function unlockWithBiometrics(): Promise<void> {
  road.unlockError = null
  const lock = localLock()
  if (!lock) return
  let assertion: Record<string, unknown>
  try {
    assertion = await assertBiometric(lock)
  } catch {
    road.unlockError = 'Not confirmed. Use the PIN.'
    return
  }
  try {
    await api.post('/unlock', { assertion })
    road.pending = null
    unlocked()
  } catch (e) {
    const error = e as RoadError
    if (error.kind === 'unknown') disconnected()
    else if (error.kind === 'offline') {
      road.pending = { assertion }
      unlocked()
    } else road.unlockError = error.field('assertion') ?? error.message
  }
}

/** Start (§10.4): draw from local storage at once, then poll. The listeners come first, so a phone that connects here has them too. */
export function start(): void {
  addEventListener('popstate', () => (road.page = pageFromPath()))
  addEventListener('online', () => void poll())
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') {
      hiddenAt = Date.now()
      road.covered = lockOn()
      return
    }
    road.covered = false
    const lock = localLock()
    if (lock && lock.kind !== 'Off' && hiddenAt !== null && Date.now() - hiddenAt >= lock.lockAfterMinutes * 60_000) {
      road.locked = true
    }
    hiddenAt = null
    void poll()
    void checkForUpdate().then(() => applyIfCalm(calm.value))
  })
  road.page = pageFromPath()
  const code = codeIn(location.pathname)
  if (code) {
    road.code = code
    road.phase = 'connect'
    return
  }
  dropOld(prefs().offlineDays ?? 30)
  const stored = read<RoadView>('view')
  if (stored) {
    road.view = stored.data
    road.viewAt = stored.at
    road.phase = 'app'
  }
  road.locked = lockOn()
  void sendPendingDisconnect()
  void poll()
}

/** After connecting: the address loses the code, and the app starts. */
export function connected(): void {
  history.replaceState(null, '', '/pnmt-road/')
  road.code = null
  road.phase = 'start'
  road.justConnected = true
  road.page = 'status'
  void poll()
}

/**
 * A write: counted as busy, so no update takes over meanwhile; an offline one says so and changes nothing. A change that went through
 * may bring the unicorn (unicorn.ts).
 */
export async function saving<T>(work: () => Promise<T>): Promise<T> {
  road.busy++
  try {
    const result = await work()
    online()
    maybeUnicorn()
    return result
  } catch (e) {
    if (e instanceof RoadError) {
      if (e.kind === 'offline') offline()
      if (e.kind === 'unknown') disconnected()
      if (e.kind === 'locked') road.locked = true
    }
    throw e
  } finally {
    road.busy--
  }
}
