/**
 * What the app keeps on the phone (docs/roadboard-plan.md §10.3): the last view, the last plan, the preferences, the lock's local part and a
 * disconnect waiting for a connection. Never the device's secret: that is an HttpOnly cookie. Everything under one prefix, deleted at once.
 */
const PREFIX = 'pnmt.road.'

export type Stored<T> = { at: number; data: T }

export function read<T>(key: string): Stored<T> | null {
  try {
    const raw = localStorage.getItem(PREFIX + key)
    return raw ? (JSON.parse(raw) as Stored<T>) : null
  } catch {
    return null
  }
}

export function write<T>(key: string, data: T, at = Date.now()): void {
  try {
    localStorage.setItem(PREFIX + key, JSON.stringify({ at, data }))
  } catch {
    // Full or forbidden (private mode): the app works without it.
  }
}

export function remove(key: string): void {
  try {
    localStorage.removeItem(PREFIX + key)
  } catch {
    // Nothing to do.
  }
}

/** Every key of the app: on removal, disconnect, ten wrong PINs (§5.5). */
export function wipe(): void {
  try {
    for (const key of Object.keys(localStorage)) {
      if (key.startsWith(PREFIX)) localStorage.removeItem(key)
    }
  } catch {
    // Nothing to do.
  }
}

/** Data older than offlineDays goes when the app opens (§10.3, decision 16). */
export function dropOld(offlineDays: number, now = Date.now()): void {
  const limit = Math.max(1, offlineDays) * 86_400_000
  for (const key of ['view', 'plan']) {
    const item = read<unknown>(key)
    if (item && now - item.at > limit) remove(key)
  }
}

export type Prefs = { tab?: 'mine' | 'team'; installHint?: boolean; offlineDays?: number }

export function prefs(): Prefs {
  return read<Prefs>('prefs')?.data ?? {}
}

export function savePrefs(change: Prefs): void {
  write('prefs', { ...prefs(), ...change })
}
