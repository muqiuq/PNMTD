import type {
  BoardMessageKind,
  DayOfWeek,
  Importance,
  LogicAction,
  LogicActionKind,
  LogicChange,
  LogicCodeKind,
  LogicCondition,
  LogicConditionKind,
  LogicDefinition,
  LogicIfNobody,
  LogicMessageMode,
  LogicMode,
  LogicNotified,
  LogicPushoverPriority,
  LogicRequest,
  LogicSensorState,
  LogicTimeWhen,
  LogicWho,
  LogicWhoKind,
  NotificationHours,
} from '@/api/logic'

/**
 * The editor's draft of a logic (docs/logic-plan.md §4, §8.2): every field of every part present, numbers as typed, a uid per condition
 * and action for the lists' keys and the server's errors. Built from a deep copy of the query's data (Vue Query's data is deeply readonly,
 * so a draft that shared an object or an array with it would lose its edits silently); turned back into the API's definition with only
 * the fields of each kind, and only those of the mode (§4.4): a wait and end actions while it lasts, a cooldown each time.
 */

export interface DraftScope {
  sensorIds: string[]
  hostIds: string[]
  everything: boolean
  importanceAtLeast: Importance | null
  excludeSensorIds: string[]
}

export type MessageFilter = 'Any' | LogicMessageMode

export interface DraftTrigger {
  scope: DraftScope
  /** "471, 473-479"; empty: the kind decides. */
  codes: string
  codeKind: LogicCodeKind
  change: LogicChange
  messageMode: MessageFilter
  messageText: string
  notified: LogicNotified
}

export interface DraftCondition {
  uid: string
  kind: LogicConditionKind
  when: LogicTimeWhen
  weekdays: DayOfWeek[]
  from: string
  to: string
  sensorId: string | null
  state: LogicSensorState
  is: boolean
  count: number | null
  withinMinutes: number | null
  perSensor: boolean
  atLeast: number | null
}

export interface DraftWho {
  kind: LogicWhoKind
  id: string | null
  fallbacks: boolean
  hours: NotificationHours
  standInUserId: string | null
  standInGroupId: string | null
  ifNobody: LogicIfNobody
}

export interface DraftAction {
  uid: string
  kind: LogicActionKind
  title: string
  text: string
  boardIds: string[]
  allBoards: boolean
  boardKind: BoardMessageKind
  seconds: number | null
  withdrawWhenOver: boolean
  who: DraftWho
  priority: LogicPushoverPriority
  escalateEveryMinutes: number | null
  address: string
  sensorId: string | null
  code: number | null
  passThrough: boolean
  checklistId: string | null
  dueMinutes: number | null
  projectId: number | null
  trackerId: number | null
  forVoices: boolean
}

export interface LogicDraft {
  name: string
  description: string
  enabled: boolean
  mode: LogicMode
  trigger: DraftTrigger
  conditions: DraftCondition[]
  waitMinutes: number | null
  cooldownMinutes: number
  duringRollouts: boolean
  actions: DraftAction[]
  endActions: DraftAction[]
}

let uids = 0
const uid = () => `l${++uids}`

/** A plain copy of anything the API sent: the query's data is reactive and readonly, which structuredClone refuses. */
export const copy = <T>(value: T): T => (value === undefined ? value : (JSON.parse(JSON.stringify(value)) as T))

// --- what each kind has --------------------------------------------------------------------------------------------------

/** The actions of Then (§4.3), in the menu's order. */
export const actionKinds: LogicActionKind[] = [
  'BoardMessage',
  'LoungeMessage',
  'Pushover',
  'Email',
  'Address',
  'SensorEvent',
  'Acknowledge',
  'ChecklistRun',
  'RedmineTicket',
]

/** The end actions (§4.4): Pushover, e-mail, an address, an event on a sensor, a line under the lounge notice. */
export const endActionKinds: LogicActionKind[] = ['Pushover', 'Email', 'Address', 'SensorEvent', 'LoungeLine']

/** Whether the kind has a title (a box's, a notice's, a push's or mail's subject, a ticket's subject). */
export const hasTitle = (kind: LogicActionKind) =>
  ['BoardMessage', 'LoungeMessage', 'Pushover', 'Email', 'Address', 'RedmineTicket'].includes(kind)

/** Whether the kind has a text: the message, an event's message, an acknowledgement's note, the lounge line. */
export const hasText = (kind: LogicActionKind) => kind !== 'ChecklistRun'

/** Whether the kind reaches people through the who picker (§5). */
export const hasWho = (kind: LogicActionKind) => kind === 'Pushover' || kind === 'Email' || kind === 'ChecklistRun'

/** Escalation (§4.5): one Pushover or e-mail action, while it lasts. */
export const canEscalate = (kind: LogicActionKind) => kind === 'Pushover' || kind === 'Email'

// --- new parts -----------------------------------------------------------------------------------------------------------

export function newWho(kind: LogicWhoKind = 'DayResponsible'): DraftWho {
  return {
    kind,
    id: null,
    fallbacks: true,
    hours: 'Always',
    standInUserId: null,
    standInGroupId: null,
    ifNobody: 'Warn',
  }
}

/** A new action of a kind, with the defaults of §4.3; an end action's people are the same ones (§5.1). */
export function newAction(kind: LogicActionKind, end = false): DraftAction {
  return {
    uid: uid(),
    kind,
    title: '',
    text: '',
    boardIds: [],
    allBoards: false,
    boardKind: kind === 'LoungeMessage' ? 'Warning' : 'Alert',
    seconds: kind === 'BoardMessage' ? 3600 : null,
    withdrawWhenOver: kind === 'BoardMessage',
    who: newWho(end ? 'Same' : 'DayResponsible'),
    priority: 'ByImportance',
    escalateEveryMinutes: null,
    address: '',
    sensorId: null,
    code: kind === 'SensorEvent' ? (end ? 200 : 400) : null,
    passThrough: false,
    checklistId: null,
    dueMinutes: kind === 'ChecklistRun' ? 60 : null,
    projectId: null,
    trackerId: null,
    forVoices: false,
  }
}

export function newCondition(kind: LogicConditionKind): DraftCondition {
  return {
    uid: uid(),
    kind,
    when: 'WorkingHours',
    weekdays: [],
    from: '08:00',
    to: '17:00',
    sensorId: null,
    state: kind === 'HowMany' ? 'NotOk' : 'Ok',
    is: true,
    count: kind === 'HowOften' ? 3 : null,
    withinMinutes: kind === 'HowOften' ? 1440 : null,
    perSensor: true,
    atLeast: kind === 'HowMany' ? 2 : null,
  }
}

/** An empty logic: while it lasts (D6), not OK, when it starts, no action yet. */
export function newDraft(): LogicDraft {
  return {
    name: '',
    description: '',
    enabled: true,
    mode: 'WhileItLasts',
    trigger: {
      scope: { sensorIds: [], hostIds: [], everything: false, importanceAtLeast: null, excludeSensorIds: [] },
      codes: '',
      codeKind: 'NotOk',
      change: 'Starts',
      messageMode: 'Any',
      messageText: '',
      notified: 'Any',
    },
    conditions: [],
    waitMinutes: null,
    cooldownMinutes: 0,
    duringRollouts: false,
    actions: [],
    endActions: [],
  }
}

// --- from the API --------------------------------------------------------------------------------------------------------

function whoDraft(who: LogicWho | null | undefined, end: boolean): DraftWho {
  const fresh = newWho(end ? 'Same' : 'DayResponsible')
  if (!who) return fresh
  return {
    kind: who.kind ?? fresh.kind,
    id: who.id ?? null,
    fallbacks: who.fallbacks ?? true,
    hours: who.hours ?? 'Always',
    standInUserId: who.standInUserId ?? null,
    standInGroupId: who.standInGroupId ?? null,
    ifNobody: who.ifNobody ?? 'Warn',
  }
}

function actionDraft(a: LogicAction, end: boolean): DraftAction {
  const kind = a.kind ?? 'BoardMessage'
  const fresh = newAction(kind, end)
  return {
    ...fresh,
    title: a.title ?? '',
    text: a.text ?? '',
    boardIds: [...(a.boardIds ?? [])],
    allBoards: a.allBoards ?? false,
    boardKind: a.boardKind ?? fresh.boardKind,
    seconds: a.seconds ?? (kind === 'BoardMessage' ? fresh.seconds : null),
    withdrawWhenOver: a.withdrawWhenOver ?? false,
    who: whoDraft(a.who, end),
    priority: a.priority ?? 'ByImportance',
    escalateEveryMinutes: a.escalateEveryMinutes ?? null,
    address: a.address ?? '',
    sensorId: a.sensorId ?? null,
    code: a.code ?? null,
    passThrough: a.passThrough ?? false,
    checklistId: a.checklistId ?? null,
    dueMinutes: a.dueMinutes ?? null,
    projectId: a.projectId ?? null,
    trackerId: a.trackerId ?? null,
    forVoices: a.forVoices ?? false,
  }
}

function conditionDraft(c: LogicCondition): DraftCondition {
  const kind = c.kind ?? 'Time'
  const fresh = newCondition(kind)
  return {
    uid: fresh.uid,
    kind,
    when: c.when ?? fresh.when,
    weekdays: [...(c.weekdays ?? [])],
    from: c.from ?? (c.when === 'Window' ? '' : fresh.from),
    to: c.to ?? (c.when === 'Window' ? '' : fresh.to),
    sensorId: c.sensorId ?? null,
    state: c.state ?? fresh.state,
    is: c.is ?? true,
    count: c.count ?? null,
    withinMinutes: c.withinMinutes ?? null,
    perSensor: c.perSensor ?? true,
    atLeast: c.atLeast ?? null,
  }
}

/** The draft of a logic, a template or a copy: a deep copy first, so nothing is shared with the query's data. */
export function toDraft(source: {
  name?: string | null
  description?: string | null
  enabled?: boolean
  mode: LogicMode
  definition: LogicDefinition
}): LogicDraft {
  const d = copy(source.definition) ?? {}
  const t = d.trigger ?? {}
  const s = t.scope ?? {}
  return {
    name: source.name ?? '',
    description: source.description ?? '',
    enabled: source.enabled ?? true,
    mode: source.mode,
    trigger: {
      scope: {
        sensorIds: [...(s.sensorIds ?? [])],
        hostIds: [...(s.hostIds ?? [])],
        everything: s.everything ?? false,
        importanceAtLeast: s.importanceAtLeast ?? null,
        excludeSensorIds: [...(s.excludeSensorIds ?? [])],
      },
      codes: t.codes ?? '',
      codeKind: t.codeKind ?? 'NotOk',
      change: t.change ?? 'Starts',
      messageMode: t.message?.mode ?? 'Any',
      messageText: t.message?.text ?? '',
      notified: t.notified ?? 'Any',
    },
    conditions: (d.conditions ?? []).map(conditionDraft),
    waitMinutes: d.waitMinutes ?? null,
    cooldownMinutes: d.cooldownMinutes ?? 0,
    duringRollouts: d.duringRollouts ?? false,
    actions: (d.actions ?? []).map((a) => actionDraft(a, false)),
    endActions: (d.endActions ?? []).map((a) => actionDraft(a, true)),
  }
}

/** The empty id a template leaves as a blank to fill (§8.1). */
export const blank = '00000000-0000-0000-0000-000000000000'

/** A template's definition without its blanks: an empty id in a list goes, a single one is unset, so the pickers start empty. */
export function withoutBlanks(definition: LogicDefinition): LogicDefinition {
  const strip = (value: unknown): unknown => {
    if (Array.isArray(value)) return value.filter((v) => v !== blank).map(strip)
    if (value && typeof value === 'object')
      return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, v === blank ? null : strip(v)]))
    return value
  }
  return strip(copy(definition)) as LogicDefinition
}

// --- to the API ----------------------------------------------------------------------------------------------------------

const text = (value: string) => (value.trim() ? value : null)
const number = (value: number | null | undefined) => (value === null || value === undefined ? null : value)

function whoOf(w: DraftWho): LogicWho {
  if (w.kind === 'Same') return { kind: 'Same' }
  return {
    kind: w.kind,
    id: w.kind === 'DayResponsible' ? null : w.id,
    fallbacks: w.fallbacks,
    hours: w.hours,
    standInUserId: w.fallbacks ? w.standInUserId : null,
    standInGroupId: w.fallbacks ? w.standInGroupId : null,
    ifNobody: w.ifNobody,
  }
}

/** An action as the API takes it: its kind's fields only (§4.3); escalation while it lasts only (§4.5). */
export function actionOf(a: DraftAction, mode: LogicMode, end = false): LogicAction {
  const out: LogicAction = { kind: a.kind }
  if (hasTitle(a.kind)) out.title = text(a.title)
  if (hasText(a.kind)) out.text = text(a.text)
  switch (a.kind) {
    case 'BoardMessage':
      out.boardIds = a.allBoards ? [] : [...a.boardIds]
      out.allBoards = a.allBoards
      out.boardKind = a.boardKind
      out.seconds = number(a.seconds)
      out.withdrawWhenOver = mode === 'WhileItLasts' && a.withdrawWhenOver
      break
    case 'LoungeMessage':
      out.boardKind = a.boardKind
      out.forVoices = a.forVoices
      break
    case 'Pushover':
      out.who = whoOf(a.who)
      out.priority = a.priority
      out.escalateEveryMinutes = mode === 'WhileItLasts' && !end ? number(a.escalateEveryMinutes) : null
      break
    case 'Email':
      out.who = whoOf(a.who)
      out.escalateEveryMinutes = mode === 'WhileItLasts' && !end ? number(a.escalateEveryMinutes) : null
      break
    case 'Address':
      out.address = a.address.trim() || null
      break
    case 'SensorEvent':
      out.sensorId = a.sensorId
      out.code = number(a.code)
      out.passThrough = a.passThrough
      break
    case 'ChecklistRun':
      out.checklistId = a.checklistId
      out.who = whoOf(a.who)
      out.dueMinutes = number(a.dueMinutes)
      break
    case 'RedmineTicket':
      out.projectId = number(a.projectId)
      out.trackerId = number(a.trackerId)
      break
  }
  return out
}

/** A condition as the API takes it: its kind's fields only (§4.2). */
export function conditionOf(c: DraftCondition): LogicCondition {
  switch (c.kind) {
    case 'Time':
      return c.when === 'Window'
        ? { kind: 'Time', when: 'Window', weekdays: [...c.weekdays], from: c.from || null, to: c.to || null }
        : { kind: 'Time', when: c.when }
    case 'Sensor':
      return { kind: 'Sensor', sensorId: c.sensorId, state: c.state, is: c.is }
    case 'HowOften':
      return {
        kind: 'HowOften',
        count: number(c.count),
        withinMinutes: number(c.withinMinutes),
        perSensor: c.perSensor,
      }
    case 'HowMany':
      return { kind: 'HowMany', atLeast: number(c.atLeast), state: c.state }
  }
}

/** The definition (§12): the mode decides the wait and end actions (while it lasts) or the cooldown (each time). */
export function toDefinition(d: LogicDraft): LogicDefinition {
  const lasts = d.mode === 'WhileItLasts'
  const t = d.trigger
  return {
    v: 1,
    trigger: {
      scope: {
        sensorIds: [...t.scope.sensorIds],
        hostIds: [...t.scope.hostIds],
        everything: t.scope.everything,
        importanceAtLeast: t.scope.everything ? t.scope.importanceAtLeast : null,
        excludeSensorIds: [...t.scope.excludeSensorIds],
      },
      codes: t.codes.trim() || null,
      codeKind: t.codeKind,
      change: t.change,
      message: t.messageMode !== 'Any' && t.messageText.trim() ? { mode: t.messageMode, text: t.messageText } : null,
      notified: t.notified,
    },
    conditions: d.conditions.map(conditionOf),
    waitMinutes: lasts ? number(d.waitMinutes) : null,
    cooldownMinutes: lasts ? 0 : d.cooldownMinutes || 0,
    duringRollouts: d.duringRollouts,
    actions: d.actions.map((a) => actionOf(a, d.mode)),
    endActions: lasts ? d.endActions.map((a) => actionOf(a, d.mode, true)) : [],
  }
}

/** The save's body; updatedAt is the one the editor loaded, for 409 edit_conflict (null when new). */
export function toRequest(d: LogicDraft, updatedAt: string | null = null): LogicRequest {
  return {
    name: d.name.trim(),
    description: d.description.trim() || null,
    enabled: d.enabled,
    mode: d.mode,
    definition: toDefinition(d),
    updatedAt,
  }
}

/** What the draft would save, for "unsaved changes" (uids aside). */
export const snapshot = (d: LogicDraft) => JSON.stringify(toRequest(d))

// --- the editor's own checks ---------------------------------------------------------------------------------------------

/** What the browser can tell before saving; the server checks the rest (references, placeholders, rights, cycles). */
export function draftProblems(d: LogicDraft): string[] {
  const problems: string[] = []
  if (!d.name.trim()) problems.push('A name is needed.')
  const s = d.trigger.scope
  if (!s.sensorIds.length && !s.hostIds.length && !s.everything)
    problems.push('When: choose sensors, hosts or everything.')
  if (!d.actions.length) problems.push('Then: add an action.')
  if (d.trigger.codes.trim() && !codesValid(d.trigger.codes))
    problems.push('When: codes are numbers or ranges, "471, 473-479".')
  return problems
}

/** "471", "471, 473-479": numbers and ranges, by commas. */
export function codesValid(codes: string): boolean {
  return codes
    .split(',')
    .map((p) => p.trim())
    .filter((p) => p)
    .every((p) => /^\d{3}(\s*-\s*\d{3})?$/.test(p))
}

// --- moving ---------------------------------------------------------------------------------------------------------------

/** A list with the element of uid one step up or down. */
export function step<T extends { uid: string }>(list: T[], id: string, by: -1 | 1): T[] {
  const at = list.findIndex((x) => x.uid === id)
  const to = at + by
  if (at < 0 || to < 0 || to >= list.length) return list
  const next = [...list]
  const [moved] = next.splice(at, 1)
  next.splice(to, 0, moved!)
  return next
}

/** A list with the element of uid dropped at an index (counted before it is taken out). */
export function moveTo<T extends { uid: string }>(list: T[], id: string, index: number): T[] {
  const from = list.findIndex((x) => x.uid === id)
  if (from < 0) return list
  const target = from < index ? index - 1 : index
  const next = [...list]
  const [moved] = next.splice(from, 1)
  next.splice(Math.max(0, Math.min(target, next.length)), 0, moved!)
  return next
}
