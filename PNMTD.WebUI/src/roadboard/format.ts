// Times on the roadboard are PNMT's (docs/roadboard-plan.md §10.4): its time zone, named when the phone's differs.

const formats = new Map<string, Intl.DateTimeFormat>()

function format(zone: string, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat {
  const key = zone + JSON.stringify(options)
  let f = formats.get(key)
  if (!f) {
    try {
      f = new Intl.DateTimeFormat('en-GB', { ...options, timeZone: zone })
    } catch {
      f = new Intl.DateTimeFormat('en-GB', options)
    }
    formats.set(key, f)
  }
  return f
}

/** "14:03" in PNMT's zone. */
export function time(at: string | number | Date | null | undefined, zone: string, seconds = false): string {
  if (at === null || at === undefined) return ''
  return format(zone, {
    hour: '2-digit',
    minute: '2-digit',
    ...(seconds ? { second: '2-digit' } : {}),
    hourCycle: 'h23',
  }).format(new Date(at))
}

/** "Thu 17.12., 14:03" in PNMT's zone. */
export function dayTime(at: string | number | Date | null | undefined, zone: string): string {
  if (at === null || at === undefined) return ''
  const d = new Date(at)
  const day = format(zone, { weekday: 'short', day: '2-digit', month: '2-digit' }).format(d)
  return `${day}, ${time(d, zone)}`
}

/** The zone's city when it isn't the phone's own: "Zurich"; null when they are the same. */
export function zoneNote(zone: string): string | null {
  const own = Intl.DateTimeFormat().resolvedOptions().timeZone
  if (!zone || zone === own) return null
  return zone.split('/').pop()?.replaceAll('_', ' ') ?? zone
}

/** "2 h ago", "just now", "3 days ago". */
export function ago(at: string | number | Date | null | undefined, now = Date.now()): string {
  if (at === null || at === undefined) return 'never'
  const s = Math.max(0, Math.round((now - new Date(at).getTime()) / 1000))
  if (s < 60) return 'just now'
  if (s < 3600) return `${Math.round(s / 60)} min ago`
  if (s < 86400) return `${Math.round(s / 3600)} h ago`
  const d = Math.round(s / 86400)
  return d === 1 ? 'yesterday' : `${d} days ago`
}

/** "Thursday 17.12.2026" from a date (yyyy-mm-dd). */
export function longDate(date: string): string {
  const [y, m, d] = date.split('-').map(Number)
  const weekday = new Date(Date.UTC(y!, m! - 1, d!)).toLocaleDateString('en-GB', { weekday: 'long', timeZone: 'UTC' })
  return `${weekday} ${d}.${m}.${y}`
}

/** "Thu 17.12." from a date (yyyy-mm-dd). */
export function shortDate(date: string): string {
  const [y, m, d] = date.split('-').map(Number)
  const weekday = new Date(Date.UTC(y!, m! - 1, d!)).toLocaleDateString('en-GB', { weekday: 'short', timeZone: 'UTC' })
  return `${weekday} ${d}.${m}.`
}
