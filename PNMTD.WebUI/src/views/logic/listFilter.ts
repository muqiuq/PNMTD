import type { LogicActionKind, LogicListItem } from '@/api/logic'

/**
 * The list's filters (docs/logic-plan.md §8.1): on or off, a sensor or host it names, an action kind among its actions and end actions,
 * has problems, and a search over the name and description. In the browser: the list is every logic (at most Logic:MaxLogics).
 */
export interface LogicListFilter {
  enabled: 'all' | 'on' | 'off'
  /** "Sensor:<id>" or "Host:<id>": a reference the logic names (its trigger, a condition, an action). */
  target: string | null
  action: LogicActionKind | null
  problems: boolean
  search: string
}

export const emptyFilter = (): LogicListFilter => ({
  enabled: 'all',
  target: null,
  action: null,
  problems: false,
  search: '',
})

/** A logic's problems: the server's lines, and a reference that is gone. */
export const hasProblems = (l: LogicListItem) => l.problems.length > 0 || l.names.some((n) => !n.exists)

export function matches(l: LogicListItem, f: LogicListFilter): boolean {
  if (f.enabled === 'on' && !l.enabled) return false
  if (f.enabled === 'off' && l.enabled) return false
  if (f.problems && !hasProblems(l)) return false
  if (f.action) {
    const kinds = [...(l.definition.actions ?? []), ...(l.definition.endActions ?? [])].map((a) => a.kind)
    if (!kinds.includes(f.action)) return false
  }
  if (f.target) {
    const [kind, id] = f.target.split(':')
    if (!l.names.some((n) => n.kind === kind && n.id === id)) return false
  }
  const q = f.search.trim().toLowerCase()
  if (q && !`${l.name} ${l.description ?? ''}`.toLowerCase().includes(q)) return false
  return true
}

export const filterLogics = (list: readonly LogicListItem[], f: LogicListFilter) => list.filter((l) => matches(l, f))

/** How many filters are on, for the phone's Filters button. */
export const activeFilters = (f: LogicListFilter) =>
  [f.enabled !== 'all', f.target, f.action, f.problems].filter(Boolean).length

/** The sensors and hosts the logics name, for the filter's options: "Host / Sensor" for a sensor, by name. */
export function targetOptions(list: readonly LogicListItem[]): { value: string; label: string }[] {
  const seen = new Map<string, string>()
  for (const l of list)
    for (const n of l.names) {
      if (n.kind !== 'Sensor' && n.kind !== 'Host') continue
      const label = n.kind === 'Sensor' ? (n.detail ? `${n.detail} / ${n.name}` : n.name) : `${n.name} (host)`
      seen.set(`${n.kind}:${n.id}`, label)
    }
  return [...seen].map(([value, label]) => ({ value, label })).sort((a, b) => a.label.localeCompare(b.label))
}

/** The list with one logic moved to where another was (drag and drop), as the ids PUT /logic/order takes. */
export function reordered(ids: readonly string[], from: number, to: number): string[] {
  const next = [...ids]
  if (from < 0 || from >= next.length || to < 0 || to >= next.length) return next
  const [moved] = next.splice(from, 1)
  next.splice(to, 0, moved!)
  return next
}
