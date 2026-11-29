import { ApiError } from '@/api/client'
import type { LogicDraft } from './draft'

/**
 * A save's refusal at the editor's fields (docs/logic-plan.md §8.2): 400's field errors by their JSON paths ("definition.actions[1].title")
 * on the card and field they name, kept by the action's or condition's uid, so they stay with their card when the list moves; 403
 * action_right naming the right; 409 logic_cycle with its circle; 409 edit_conflict and duplicate_name.
 */
export interface DraftErrors {
  name?: string
  description?: string
  /** The trigger's fields by their path under trigger ("scope", "codes", "message"); "" the trigger itself. */
  trigger: Record<string, string>
  /** By the condition's uid, then its field ("" for the condition itself). */
  conditions: Record<string, Record<string, string>>
  actions: Record<string, Record<string, string>>
  endActions: Record<string, Record<string, string>>
  /** The definition's own fields: waitMinutes, cooldownMinutes, mode, duringRollouts. */
  limits: Record<string, string>
  /** What has no field: the problem's detail, a field the editor doesn't show. */
  general: string[]
  /** 409 logic_cycle: the logics in order, the first again last (§7.4). */
  cycle: string[] | null
  /** 403 action_right: the message, which names the action and the right (§9.1). */
  right: string | null
  /** 409 edit_conflict: who saved in the meantime, when known. */
  conflict: { by: string | null; at: string | null } | null
}

export const noErrors = (): DraftErrors => ({
  trigger: {},
  conditions: {},
  actions: {},
  endActions: {},
  limits: {},
  general: [],
  cycle: null,
  right: null,
  conflict: null,
})

/** "definition.Actions[1].Who.Id" → ["actions", 1, "who.id"]; the request's and the definition's prefixes go, case does not count. */
export function parsePath(key: string): { head: string; index: number | null; rest: string } {
  let path = key.replace(/^\$\.?/, '').replace(/^request\./i, '')
  path = path.replace(/^definition\.?/i, '')
  const lower = path
    .split('.')
    .map((p) => (p ? p[0]!.toLowerCase() + p.slice(1) : p))
    .join('.')
  const m = /^([A-Za-z]+)(?:\[(\d+)\])?\.?(.*)$/.exec(lower)
  if (!m) return { head: lower, index: null, rest: '' }
  return { head: m[1]!, index: m[2] === undefined ? null : Number(m[2]), rest: m[3]!.replace(/\[\d+\]/g, '') }
}

const top = new Set(['waitMinutes', 'cooldownMinutes', 'mode', 'duringRollouts', 'v'])

/** The circle of a 409 logic_cycle: its members' names, from the body's cycle or logics (names or { name }), else none. */
export function cycleOf(body: Record<string, unknown>): string[] | null {
  for (const key of ['cycle', 'logics', 'names']) {
    const list = body[key]
    if (Array.isArray(list) && list.length) {
      const names = list
        .map((x) =>
          typeof x === 'string'
            ? x
            : x && typeof x === 'object' && 'name' in x
              ? String((x as { name: unknown }).name)
              : '',
        )
        .filter((x) => x)
      if (names.length) return names
    }
  }
  return null
}

/** "Would loop: A → B → A". */
export const cycleText = (names: string[]) => `Would loop: ${names.join(' → ')}`

/** The refusal as the editor shows it; anything else (a 500, the network) is the caller's toast. */
export function mapSaveError(error: unknown, draft: LogicDraft): DraftErrors | null {
  if (!(error instanceof ApiError)) return null
  const out = noErrors()
  if (error.code === 'logic_cycle') {
    out.cycle = cycleOf(error.body)
    if (!out.cycle) out.general.push(error.message)
    return out
  }
  if (error.code === 'edit_conflict') {
    const by = error.body.by
    const at = error.body.at
    out.conflict = { by: typeof by === 'string' ? by : null, at: typeof at === 'string' ? at : null }
    return out
  }
  if (error.code === 'duplicate_name') {
    out.name = error.message
    return out
  }
  if (error.code === 'action_right') {
    out.right = error.message
    const index = error.body.index
    const end = error.body.end === true
    const list = end ? draft.endActions : draft.actions
    if (typeof index === 'number' && list[index]) {
      ;(end ? out.endActions : out.actions)[list[index]!.uid] = { '': error.message }
    }
    return out
  }
  if (error.status !== 400) return null
  const entries = Object.entries(error.errors)
  if (!entries.length) {
    out.general.push(error.message)
    return out
  }
  for (const [key, messages] of entries) {
    const message = messages[0]
    if (!message) continue
    const { head, index, rest } = parsePath(key)
    const card = (list: { uid: string }[], into: Record<string, Record<string, string>>) => {
      const item = index === null ? undefined : list[index]
      if (!item) {
        out.general.push(message)
        return
      }
      const fields = (into[item.uid] ??= {})
      fields[rest] = fields[rest] ? `${fields[rest]} ${message}` : message
    }
    if (head === 'name') out.name = message
    else if (head === 'description') out.description = message
    else if (head === 'trigger') out.trigger[rest] = message
    else if (head === 'conditions') card(draft.conditions, out.conditions)
    else if (head === 'actions') {
      if (index === null) out.general.push(message)
      else card(draft.actions, out.actions)
    } else if (head === 'endActions') {
      if (index === null) out.general.push(message)
      else card(draft.endActions, out.endActions)
    } else if (top.has(head)) out.limits[head] = message
    else out.general.push(message)
  }
  return out
}

/** A card's messages that its fields don't show: those of the card itself and of fields not in the list. */
export function restOf(fields: Record<string, string> | undefined, shown: readonly string[]): string[] {
  if (!fields) return []
  return Object.entries(fields)
    .filter(([k]) => !shown.includes(k))
    .map(([, v]) => v)
}
