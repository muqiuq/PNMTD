import type { S } from '@/api/resources'
import type { TagSeverity } from '@/views/admin/servers/agentFormat'

// Rollouts (docs/fix-run1-plan.md §8.4), as the list, the new-rollout form and a rollout's page word them.

export type RolloutKind = S['RolloutKind']
export type RolloutOptions = S['RolloutOptions']
export type TargetState = S['RolloutTargetState']

export const kindLabel = (kind: RolloutKind): string => (kind === 'AgentUpdate' ? 'Agent update' : 'OS update')

export const kindIcon = (kind: RolloutKind): string => (kind === 'AgentUpdate' ? 'pi pi-box' : 'pi pi-download')

export const rolloutStateSeverity = (state: S['RolloutState'], needsPerson = false): TagSeverity =>
  needsPerson
    ? state === 'Stopped'
      ? 'danger'
      : 'warn'
    : ({ Scheduled: 'secondary', Running: 'info', Paused: 'warn', Stopped: 'secondary', Done: 'success' } as const)[
        state
      ]

export const rolloutStateLabel = (state: S['RolloutState']): string => state.toLowerCase()

/** A server's state as the page shows it: "back on x.y.z" is stable's start, so it reads as stable. */
export const targetStateLabel = (state: TargetState, kind: RolloutKind): string =>
  ({
    Waiting: 'waiting',
    Lists: 'apt-get update',
    Requested: 'requested',
    Downloading: 'downloading',
    Installing: 'installing',
    Running: kind === 'OsUpdate' ? 'running' : 'updating',
    Stable: 'stable',
    Checking: 'diagnostics',
    Rebooting: 'rebooting',
    Done: 'done',
    Skipped: 'skipped',
    Offline: 'offline',
    Refused: 'refused',
    RolledBack: 'rolled back',
    Failed: 'failed',
  })[state]

export const targetStateSeverity = (state: TargetState, failure = true): TagSeverity =>
  state === 'Done'
    ? 'success'
    : state === 'Failed' || state === 'RolledBack' || (state === 'Refused' && failure)
      ? 'danger'
      : state === 'Skipped' || state === 'Offline' || state === 'Refused'
        ? 'secondary'
        : state === 'Waiting'
          ? 'contrast'
          : 'info'

/** The page's filters (§8.4.3): failed, running, waiting, skipped. */
export type TargetFilter = 'all' | 'failed' | 'running' | 'waiting' | 'skipped'

export function inFilter(t: Pick<S['RolloutTargetView'], 'state' | 'failure'>, filter: TargetFilter): boolean {
  switch (filter) {
    case 'failed':
      return t.state === 'Failed' || t.state === 'RolledBack' || (t.state === 'Refused' && t.failure)
    case 'running':
      return !['Waiting', 'Done', 'Skipped', 'Offline', 'Refused', 'RolledBack', 'Failed'].includes(t.state)
    case 'waiting':
      return t.state === 'Waiting'
    case 'skipped':
      return t.state === 'Skipped' || t.state === 'Offline' || (t.state === 'Refused' && !t.failure)
    default:
      return true
  }
}

/** "6:12 left" of the stable period. */
export function leftText(seconds: number | null | undefined): string | null {
  if (seconds == null) return null
  const s = Math.max(0, Math.round(seconds))
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')} left`
}

/** "12 of 40": the servers done, of those taken (skipped ones don't count). */
export function progressText(c: S['RolloutCounts']): string {
  const taken = c.total - c.skipped
  return `${c.done} of ${taken}`
}

/** The progress bar's parts, in percent of every server: done, running, waiting, failed, skipped. */
export function progressParts(c: S['RolloutCounts']): { key: string; label: string; count: number; percent: number }[] {
  const total = Math.max(1, c.total)
  return [
    { key: 'done', label: 'done', count: c.done },
    { key: 'running', label: 'running', count: c.running },
    { key: 'waiting', label: 'waiting', count: c.waiting },
    { key: 'failed', label: 'failed', count: c.failed },
    { key: 'skipped', label: 'skipped', count: c.skipped },
  ]
    .filter((p) => p.count > 0)
    .map((p) => ({ ...p, percent: (p.count * 100) / total }))
}

/** Admin → Servers' strip (§8.4.3): "1 rollout running: 12 of 40", "2 rollouts running: 12 of 40, 0 of 3". */
export function stripText(items: readonly S['RolloutItem'][]): string | null {
  const open = items.filter((r) => r.state === 'Running' || r.state === 'Paused' || r.state === 'Scheduled')
  if (!open.length) return null
  const running = open.filter((r) => r.state === 'Running').length
  const what =
    running === open.length
      ? `${running} rollout${running === 1 ? '' : 's'} running`
      : `${open.length} rollout${open.length === 1 ? '' : 's'} (${running} running)`
  return `${what}: ${open.map((r) => progressText(r.counts)).join(', ')}`
}

/** What a rollout installs: "1.35.0", "upgrade", "full upgrade". */
export const whatText = (r: Pick<S['RolloutItem'], 'kind' | 'version' | 'mode'>): string =>
  r.kind === 'AgentUpdate' ? (r.version ?? '–') : r.mode === 'FullUpgrade' ? 'full upgrade' : 'upgrade'

export const waveLabel = (o: Pick<RolloutOptions, 'canary'>, wave: number): string =>
  wave === 0 ? 'Skipped' : o.canary > 0 && wave === 1 ? 'Canary' : `Wave ${wave}`

/** "2 h 10 min", "40 min". */
export function minutesText(minutes: number): string {
  if (minutes < 60) return `${minutes} min`
  const h = Math.floor(minutes / 60)
  return `${h} h${minutes % 60 ? ` ${minutes % 60} min` : ''}`
}

export const rebootLabel = (o: Pick<RolloutOptions, 'reboot' | 'onlyWhenNeeded'>): string =>
  o.reboot === 'Never'
    ? 'never'
    : `${o.onlyWhenNeeded ? 'only when needed, ' : ''}${o.reboot === 'NextAllowed' ? "at the server's next allowed time" : 'as soon as the server allows'}`

const offlineLabel = (o: RolloutOptions): string =>
  o.offline === 'Skip'
    ? 'skipped'
    : o.offline === 'WaitHours'
      ? `waited for, at most ${o.offlineHours} h`
      : 'waited for until the rollout ends'

/** The options read only (a started rollout's page, folded): one line per group of §8.4.1. */
export function optionLines(o: RolloutOptions, kind: RolloutKind): { group: string; text: string }[] {
  const window = o.window
    ? `${o.window.from}–${o.window.to}${o.window.days.length && o.window.days.length < 7 ? `, ${o.window.days.join(', ')}` : ''}, in each server's local time`
    : 'any time'
  const checks = [
    `back within ${o.backMinutes} min`,
    `stable for ${o.stableMinutes} min`,
    o.stateCheck ? 'state not worse' : null,
    kind === 'OsUpdate' && o.servicesCheck ? 'services still run' : null,
    o.diagnosticsCheck ? 'diagnostics pass' : null,
  ].filter((c): c is string => !!c)
  const lines = [
    {
      group: 'Order and waves',
      text:
        `${o.order === 'ByLocation' ? 'by location' : o.order === 'AsListed' ? 'as listed' : 'least important first'}; ` +
        `canary ${o.canary}, waves of ${o.waveSize}${o.wavePercent ? ' %' : ''}, ${o.concurrency} at the same time, ${o.pauseMinutes} min between waves`,
    },
    { group: 'Window', text: window },
    { group: 'Checks', text: checks.join(', ') },
    {
      group: 'After the update',
      text: `reboot ${rebootLabel(o)}${o.reboot !== 'Never' && o.checksAfterReboot ? '; the checks again after it' : ''}`,
    },
    {
      group: 'Problems',
      text:
        `${o.onFailure === 'Pause' ? 'pause' : 'stop'} after ${o.stopAfter}${o.stopAfterPercent ? ' %' : ''} failed` +
        `${kind === 'OsUpdate' ? `; warnings count as ${o.warningsFail ? 'failed' : 'done'}` : ''}; offline servers ${offlineLabel(o)}` +
        `${o.retry ? '; failed servers once more on Resume' : ''}`,
    },
    {
      group: 'Quiet',
      text: o.quiet ? `no notifications for the server's sensor while updating, at most ${o.quietMinutes} min` : 'off',
    },
    { group: 'Reporting', text: o.report ? 'on the system sensor Rollouts' : 'off' },
  ]
  if (kind === 'OsUpdate') {
    lines.push({
      group: 'OS updates',
      text:
        `${o.mode === 'FullUpgrade' ? 'apt-get full-upgrade' : 'apt-get upgrade --with-new-pkgs'}${o.listsFirst ? ', apt-get update first' : ''}` +
        `${o.mode === 'FullUpgrade' ? `; servers whose upgrade removes packages ${o.includeRemovals ? 'included' : 'skipped'}` : ''}`,
    })
  }
  return lines
}

/** A draft of options from a preset's (query data is read only: a deep copy). */
export const draftOf = (o: RolloutOptions): RolloutOptions => JSON.parse(JSON.stringify(o)) as RolloutOptions

/**
 * The preset the new-rollout form takes when the kind or its presets change: the kind's *Default* (or its first) for another kind, or
 * when the chosen one is gone (deleted); null when the chosen one is still there (one was saved or added), so the options as edited stay.
 */
export function presetToTake<P extends { id: string; isDefault: boolean }>(
  presets: readonly P[],
  chosen: string | null,
  kindChanged: boolean,
): P | null {
  if (!kindChanged && presets.some((p) => p.id === chosen)) return null
  return presets.find((p) => p.isDefault) ?? presets[0] ?? null
}

/** The options as a rollout of this kind takes them: what only OS updates have is off for agent updates (as PNMT bounds them). */
export function forKind(o: RolloutOptions, kind: RolloutKind): RolloutOptions {
  return kind === 'AgentUpdate'
    ? {
        ...o,
        onlyWhenNeeded: false,
        servicesCheck: false,
        warningsFail: false,
        includeRemovals: false,
        listsFirst: false,
        mode: 'Upgrade',
      }
    : o
}

/** Whether a rollout's page still changes: refreshed every 2 s (§8.4.3). */
export const live = (d: S['RolloutDetail'] | undefined): boolean =>
  !!d &&
  (d.rollout.state === 'Running' ||
    d.rollout.state === 'Paused' ||
    d.rollout.state === 'Scheduled' ||
    d.targets.some((t) => inFilter(t, 'running')))

/** The rollout a server is in while it is updated (§8.4.3): "Updating (rollout "Night")". */
export const updatingText = (r: S['RolloutRef']): string => `Updating (rollout "${r.name}")`
