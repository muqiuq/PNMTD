import { ref } from 'vue'

/**
 * Updates (docs/roadboard-plan.md §10.5): the service worker is asked for a new version at start, in front, every 30 minutes and when PNMT's
 * version changes. A new one downloads in the background and takes over at a calm moment (no sheet open, no save running, not while the
 * PIN is typed), or at once with "Update now". A failed download keeps the old version: nothing ever waits for it.
 */
declare const __ROAD_VERSION__: string

export const appVersion = typeof __ROAD_VERSION__ === 'string' ? __ROAD_VERSION__ : 'dev'
export const updateReady = ref(false)
export const checking = ref(false)
export const lastCheck = ref<'up-to-date' | 'offline' | 'ready' | null>(null)

let registration: ServiceWorkerRegistration | null = null
let reloading = false
/** Set by applyUpdate: only a takeover the app asked for reloads the page. The first install's claim doesn't. */
let requested = false

function watch(reg: ServiceWorkerRegistration): void {
  const track = (worker: ServiceWorker | null) => {
    if (!worker) return
    worker.addEventListener('statechange', () => {
      if (worker.state === 'installed' && navigator.serviceWorker.controller) {
        updateReady.value = true
        lastCheck.value = 'ready'
      }
    })
  }
  if (reg.waiting && navigator.serviceWorker.controller) {
    updateReady.value = true
    lastCheck.value = 'ready'
  }
  track(reg.installing)
  reg.addEventListener('updatefound', () => track(reg.installing))
}

/** Registers the service worker (not in development, where it would cache Vite's modules). */
export async function registerWorker(): Promise<void> {
  if (appVersion === 'dev' || !('serviceWorker' in navigator)) return
  try {
    registration = await navigator.serviceWorker.register('/pnmt-road/sw.js', { scope: '/pnmt-road/' })
    watch(registration)
    navigator.serviceWorker.addEventListener('controllerchange', () => {
      if (reloading || !requested) return
      reloading = true
      location.reload()
    })
    setInterval(() => {
      if (document.visibilityState === 'visible') void checkForUpdate()
    }, 30 * 60_000)
  } catch {
    // No service worker (plain http, a private window): the app still works, without updates of its own.
  }
}

/** Looks for a new version, at most 8 s; never throws. */
export async function checkForUpdate(): Promise<void> {
  if (!registration || checking.value) return
  checking.value = true
  try {
    await Promise.race([
      registration.update(),
      new Promise((_, reject) => setTimeout(() => reject(new Error('timeout')), 8000)),
    ])
    const ready = !!registration.waiting || updateReady.value
    updateReady.value = ready
    lastCheck.value = ready ? 'ready' : registration.installing ? null : 'up-to-date'
  } catch {
    lastCheck.value = 'offline'
  } finally {
    checking.value = false
  }
}

/** Takes the new version now: the page reloads when it has taken over. */
export function applyUpdate(): void {
  const waiting = registration?.waiting
  if (waiting) {
    requested = true
    waiting.postMessage('skip-waiting')
  } else if (updateReady.value) {
    location.reload()
  }
}

/** At a calm moment the update takes over by itself (§10.5). */
export function applyIfCalm(calm: boolean): void {
  if (updateReady.value && calm) applyUpdate()
}
