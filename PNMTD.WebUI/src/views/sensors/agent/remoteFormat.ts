import type { S } from '@/api/resources'
import type { TagSeverity } from '@/views/admin/servers/agentFormat'

// Reboots and agent updates PNMT asks for (docs/fix-run1-plan.md §7.3, §8.3), as the server's pages word them.

const and = (items: string[]) =>
  items.length <= 1 ? items.join('') : `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}`

/** "at 04:00, every day", "at 04:00 and 22:30 on sat and sun", "at any time, with a minute's notice", "off": what the server allows. */
export function rebootRightsText(r: S['RebootRightsSummary'] | null | undefined): string {
  if (!r || !r.allowed) return 'off'
  if (r.anytime) return "at any time, with a minute's notice"
  if (!r.at.length) return 'allowed, but at no time'
  const at = `at ${and(r.at)}`
  return r.days.length === 0 || r.days.length === 7 ? `${at}, every day` : `${at} on ${and(r.days)}`
}

/** "in 5 h 12 min", "in 40 min", "now": how long until an instant. */
export function untilText(at: string | null | undefined, now: number): string | null {
  if (!at) return null
  const minutes = Math.round((new Date(at).getTime() - now) / 60_000)
  if (minutes <= 0) return 'now'
  if (minutes < 60) return `in ${minutes} min`
  const hours = Math.floor(minutes / 60)
  if (hours >= 48) return `in ${Math.floor(hours / 24)} days`
  return `in ${hours} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`
}

/** When a reboot asked for now would happen: "within a minute", "at its next allowed time: today 04:00 server time, in 5 h 12 min". */
export function rebootWhen(reboot: S['AgentRebootView'], now: number): string {
  if (reboot.rights?.anytime) return "within a minute, with a minute's notice to the people logged on"
  if (!reboot.nextText) return 'at its next allowed time'
  const until = untilText(reboot.nextAt, now)
  return `at its next allowed time: ${reboot.nextText} server time${until ? `, ${until}` : ''}`
}

/** "today 04:00 server time, asked for by Anna Muster (amuster): kernel update"; "rebooting now" once shutdown counts down. */
export function pendingText(p: S['PendingRebootView']): string {
  const why = p.reason ? `: ${p.reason}` : ''
  return p.startedAt
    ? `rebooting now, asked for by ${p.by}${why}`
    : `${p.atText} server time, asked for by ${p.by}${why}`
}

export const updateStateLabel = (state: S['AgentRemoteUpdateState']): string =>
  ({
    Requested: 'asked for',
    Refused: 'refused',
    Downloading: 'downloading',
    Verified: 'verified',
    Installing: 'installing',
    Updated: 'updated',
    RolledBack: 'rolled back',
    Failed: 'failed',
    Lost: 'no outcome',
  })[state]

export const updateStateSeverity = (state: S['AgentRemoteUpdateState']): TagSeverity =>
  state === 'Updated'
    ? 'success'
    : state === 'RolledBack' || state === 'Lost'
      ? 'warn'
      : state === 'Failed' || state === 'Refused'
        ? 'danger'
        : 'info'
