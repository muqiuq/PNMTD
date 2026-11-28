import type { S } from '@/api/resources'

/** *Apply to existing servers…* (docs/fix-run1-plan.md §5.7): the panels, the servers, and whether the preview still matches. */

export type DefaultsPanel = S['DefaultsPanel']
export type DefaultsScope = S['DefaultsScope']

/** The panels a platform has: OS updates only on Linux. */
export const panelOptions = (platform: S['AgentPlatform']): { value: DefaultsPanel; label: string }[] => [
  { value: 'Conditions', label: 'Conditions' },
  { value: 'Logins', label: 'Logins' },
  ...(platform === 'Linux' ? [{ value: 'OsUpdates' as DefaultsPanel, label: 'OS updates' }] : []),
]

export const scopeOptions = (platform: S['AgentPlatform']): { value: DefaultsScope; label: string }[] => [
  { value: 'All', label: `Every ${platform} server` },
  { value: 'Location', label: 'A location' },
  { value: 'Selection', label: 'Chosen servers' },
]

export interface ApplyDraft {
  panels: DefaultsPanel[]
  scope: DefaultsScope
  locationId: string | null
  sensorIds: string[]
}

/** The request for the preview and for applying, or why it can't be made yet. */
export function applyRequest(platform: S['AgentPlatform'], d: ApplyDraft): S['AgentDefaultsApplyRequest'] | string {
  const panels = d.panels.filter((p) => p !== 'OsUpdates' || platform === 'Linux')
  if (!panels.length) return 'Choose what to apply.'
  if (d.scope === 'Location' && !d.locationId) return 'Choose a location.'
  if (d.scope === 'Selection' && !d.sensorIds.length) return 'Choose one or more servers.'
  return {
    panels: [...panels].sort(),
    scope: d.scope,
    locationId: d.scope === 'Location' ? d.locationId : null,
    sensorIds: d.scope === 'Selection' ? [...d.sensorIds].sort() : null,
    confirmed: false,
  }
}

/** The same request as the one previewed: only then may it be applied. */
export const sameRequest = (
  a: S['AgentDefaultsApplyRequest'] | string | null,
  b: S['AgentDefaultsApplyRequest'] | string | null,
) =>
  typeof a === 'object' && a !== null && typeof b === 'object' && b !== null && JSON.stringify(a) === JSON.stringify(b)

/** "3 of 12 servers change", or that none does. */
export const previewSummary = (p: S['AgentDefaultsPreview']) =>
  p.changes.length === 0
    ? `None of the ${p.servers} ${p.servers === 1 ? 'server' : 'servers'} changes: they have these settings already.`
    : `${p.changes.length} of ${p.servers} ${p.servers === 1 ? 'server' : 'servers'} change.`
