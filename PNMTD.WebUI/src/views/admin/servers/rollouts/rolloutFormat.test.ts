import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import {
  draftOf,
  forKind,
  inFilter,
  leftText,
  live,
  minutesText,
  optionLines,
  presetToTake,
  progressParts,
  progressText,
  rebootLabel,
  rolloutStateSeverity,
  stripText,
  targetStateLabel,
  targetStateSeverity,
  updatingText,
  waveLabel,
  whatText,
} from './rolloutFormat'

const options: S['RolloutOptions'] = {
  order: 'LeastImportantFirst',
  canary: 1,
  waveSize: 5,
  wavePercent: false,
  concurrency: 2,
  pauseMinutes: 10,
  window: null,
  backMinutes: 60,
  stableMinutes: 10,
  stateCheck: true,
  servicesCheck: true,
  diagnosticsCheck: false,
  reboot: 'NextAllowed',
  onlyWhenNeeded: true,
  checksAfterReboot: true,
  warningsFail: false,
  stopAfter: 1,
  stopAfterPercent: false,
  onFailure: 'Pause',
  offline: 'WaitUntilEnd',
  offlineHours: 4,
  retry: false,
  quiet: true,
  quietMinutes: 120,
  report: true,
  mode: 'Upgrade',
  listsFirst: true,
  includeRemovals: false,
}

const counts = (c: Partial<S['RolloutCounts']>): S['RolloutCounts'] => ({
  total: 0,
  done: 0,
  running: 0,
  waiting: 0,
  failed: 0,
  skipped: 0,
  ...c,
})

const item = (state: S['RolloutState'], c: Partial<S['RolloutCounts']>): S['RolloutItem'] =>
  ({
    id: 'r',
    kind: 'OsUpdate',
    name: 'Night',
    state,
    version: null,
    mode: 'Upgrade',
    counts: counts(c),
  }) as S['RolloutItem']

describe('the rollouts as the pages word them (docs/fix-run1-plan.md §8.4.3)', () => {
  it('counts the servers taken, and the strip names every rollout that has not ended', () => {
    expect(progressText(counts({ total: 42, done: 12, skipped: 2 }))).toBe('12 of 40')
    expect(stripText([item('Running', { total: 40, done: 12 })])).toBe('1 rollout running: 12 of 40')
    expect(stripText([item('Running', { total: 40, done: 12 }), item('Paused', { total: 3 })])).toBe(
      '2 rollouts (1 running): 12 of 40, 0 of 3',
    )
    expect(stripText([item('Done', { total: 3, done: 3 })])).toBeNull()
  })

  it('splits the progress bar in shares of every server', () => {
    const parts = progressParts(counts({ total: 4, done: 2, failed: 1, skipped: 1 }))
    expect(parts.map((p) => [p.key, p.percent])).toEqual([
      ['done', 50],
      ['failed', 25],
      ['skipped', 25],
    ])
  })

  it('filters the rows: failed, running, waiting, skipped; a refusal for changed removals is no failure', () => {
    expect(inFilter({ state: 'RolledBack', failure: true }, 'failed')).toBe(true)
    expect(inFilter({ state: 'Refused', failure: false }, 'failed')).toBe(false)
    expect(inFilter({ state: 'Refused', failure: false }, 'skipped')).toBe(true)
    expect(inFilter({ state: 'Stable', failure: false }, 'running')).toBe(true)
    expect(inFilter({ state: 'Rebooting', failure: false }, 'running')).toBe(true)
    expect(inFilter({ state: 'Waiting', failure: false }, 'running')).toBe(false)
    expect(inFilter({ state: 'Offline', failure: false }, 'skipped')).toBe(true)
    expect(targetStateSeverity('Refused', false)).toBe('secondary')
    expect(targetStateSeverity('Refused', true)).toBe('danger')
    expect(targetStateLabel('Running', 'OsUpdate')).toBe('running')
    expect(targetStateLabel('Lists', 'OsUpdate')).toBe('apt-get update')
  })

  it('says how long the stable period has left, and the waves by their names', () => {
    expect(leftText(372)).toBe('6:12 left')
    expect(leftText(0)).toBe('0:00 left')
    expect(leftText(null)).toBeNull()
    expect(waveLabel(options, 1)).toBe('Canary')
    expect(waveLabel({ canary: 0 }, 1)).toBe('Wave 1')
    expect(waveLabel(options, 0)).toBe('Skipped')
    expect(minutesText(130)).toBe('2 h 10 min')
    expect(minutesText(40)).toBe('40 min')
  })

  it('reads the options back, the OS updates’ own only for them', () => {
    const lines = optionLines(options, 'OsUpdate')
    expect(lines.find((l) => l.group === 'After the update')?.text).toBe(
      "reboot only when needed, at the server's next allowed time; the checks again after it",
    )
    expect(lines.find((l) => l.group === 'OS updates')?.text).toBe(
      'apt-get upgrade --with-new-pkgs, apt-get update first',
    )
    expect(lines.find((l) => l.group === 'Window')?.text).toBe('any time')
    const night = optionLines(
      { ...options, window: { from: '22:00', to: '04:00', days: ['sat', 'sun'] } },
      'AgentUpdate',
    )
    expect(night.find((l) => l.group === 'Window')?.text).toBe("22:00–04:00, sat, sun, in each server's local time")
    expect(night.some((l) => l.group === 'OS updates')).toBe(false)
    expect(night.find((l) => l.group === 'Checks')?.text).toBe('back within 60 min, stable for 10 min, state not worse')
    expect(rebootLabel({ reboot: 'Never', onlyWhenNeeded: false })).toBe('never')
  })

  it('copies a preset’s options for a draft, and bounds them to the kind', () => {
    const frozen = Object.freeze({
      ...options,
      window: Object.freeze({ from: '22:00', to: '04:00', days: Object.freeze(['sat']) }),
    })
    const draft = draftOf(frozen as S['RolloutOptions'])
    draft.window!.days.push('sun')
    expect(draft.window!.days).toEqual(['sat', 'sun'])
    const agent = forKind(options, 'AgentUpdate')
    expect([agent.onlyWhenNeeded, agent.servicesCheck, agent.listsFirst]).toEqual([false, false, false])
    expect(forKind(options, 'OsUpdate')).toBe(options)
  })

  it('keeps the chosen preset, and the options as edited, when one is saved; takes Default for a kind or once it is gone', () => {
    const defaults = { id: 'default', isDefault: true }
    const night = { id: 'night', isDefault: false }
    const fast = { id: 'fast', isDefault: false }
    // Saved as a new preset: the list grows, the chosen one (still Default, or already the new one) is there.
    expect(presetToTake([defaults, night, fast], 'default', false)).toBeNull()
    expect(presetToTake([defaults, night, fast], 'fast', false)).toBeNull()
    // Deleted: back to Default. Another kind, or the presets just loaded: its Default.
    expect(presetToTake([defaults, night], 'fast', false)).toBe(defaults)
    expect(presetToTake([night, defaults], 'night', true)).toBe(defaults)
    expect(presetToTake([defaults], null, false)).toBe(defaults)
    expect(presetToTake([night], null, true)).toBe(night)
    expect(presetToTake([], null, true)).toBeNull()
  })

  it('names what a rollout installs, its state and a server’s rollout', () => {
    expect(whatText({ kind: 'AgentUpdate', version: '1.35.0', mode: null })).toBe('1.35.0')
    expect(whatText({ kind: 'OsUpdate', version: null, mode: 'FullUpgrade' })).toBe('full upgrade')
    expect(rolloutStateSeverity('Paused', true)).toBe('warn')
    expect(rolloutStateSeverity('Stopped', true)).toBe('danger')
    expect(rolloutStateSeverity('Done')).toBe('success')
    expect(updatingText({ id: 'r', name: 'Night', kind: 'OsUpdate', state: 'Running' })).toBe(
      'Updating (rollout "Night")',
    )
    expect(live(undefined)).toBe(false)
    expect(
      live({
        rollout: { state: 'Stopped' },
        targets: [{ state: 'Stable', failure: false }],
      } as unknown as S['RolloutDetail']),
    ).toBe(true)
    expect(
      live({
        rollout: { state: 'Done' },
        targets: [{ state: 'Done', failure: false }],
      } as unknown as S['RolloutDetail']),
    ).toBe(false)
  })
})
