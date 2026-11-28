import type { S } from '@/api/resources'

/**
 * A router's poll interval and connection (docs/fix-run1-plan.md §6.1): *Poll every* a preset or a custom number of minutes or
 * hours, from 1 minute to 24 hours, as the server's RouterPoller; what a poll does with SSH; and how long the last one took.
 */

export const MIN_POLL = 60
export const MAX_POLL = 86_400
export const DEFAULT_POLL = 300

export const POLL_PRESETS: { label: string; seconds: number }[] = [
  { label: 'Every minute', seconds: 60 },
  { label: 'Every 5 minutes', seconds: 300 },
  { label: 'Every 15 minutes', seconds: 900 },
  { label: 'Hourly', seconds: 3_600 },
]

/** "Every 5 minutes", "Every 2 hours", "Every 90 seconds". */
export function pollLabel(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined || seconds <= 0) return '–'
  const preset = POLL_PRESETS.find((p) => p.seconds === seconds)
  if (preset) return preset.label
  if (seconds % 3_600 === 0) return seconds === 86_400 ? 'Daily' : `Every ${seconds / 3_600} hours`
  if (seconds % 60 === 0) return `Every ${seconds / 60} minutes`
  return `Every ${seconds} seconds`
}

export function pollError(seconds: number | null | undefined): string | undefined {
  return seconds === null ||
    seconds === undefined ||
    !Number.isInteger(seconds) ||
    seconds < MIN_POLL ||
    seconds > MAX_POLL
    ? 'From 1 minute to 24 hours.'
    : undefined
}

/** What each poll does (§6.1): one SSH session, opened and closed, directly or through the tunnel; WireGuard only has none. */
export function connectionText(mode: S['MikrotikMode'] | undefined): string {
  switch (mode) {
    case 'WireGuardOnly':
      return 'WireGuard only: no SSH, each poll looks at the tunnel’s handshake'
    case 'WireGuardSsh':
      return 'Connects over SSH through the WireGuard tunnel for each poll'
    default:
      return 'Connects over SSH for each poll'
  }
}

/** "0.4 s", "12 s", "1 min 5 s": how long the last poll's SSH session took; null without one. */
export function durationText(ms: number | null | undefined): string | null {
  if (ms === null || ms === undefined || ms < 0) return null
  if (ms < 10_000) return `${(Math.max(ms, 100) / 1000).toFixed(1)} s`
  const s = Math.round(ms / 1000)
  return s < 60 ? `${s} s` : `${Math.floor(s / 60)} min${s % 60 ? ` ${s % 60} s` : ''}`
}
