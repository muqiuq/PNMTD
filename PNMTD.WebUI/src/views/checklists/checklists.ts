import type {
  Checklist,
  ChecklistItemKind,
  ChecklistItemOutcome,
  ChecklistItemView,
  ChecklistPhoto,
  ChecklistRun,
  ChecklistRunItem,
  ChecklistRunItemRequest,
  ChecklistRunProgress,
  ChecklistRunState,
  ChecklistSectionRequest,
} from '@/api/checklists'

/**
 * The checklists' words and rules in the browser (docs/checklists-plan.md §4, §5): the states and outcomes as people read them, a
 * Value item's range, the editor's draft and its moves, and what an item's change sends. The server decides; these only say it
 * the same way, so the run page shows a value out of range as a problem before the answer comes back.
 */

export const stateLabels: Record<ChecklistRunState, string> = {
  Waiting: 'Waiting',
  Open: 'Open',
  InProgress: 'In progress',
  Done: 'Done',
  DoneWithProblems: 'Done with problems',
  Missed: 'Missed',
  Skipped: 'Skipped',
  Cancelled: 'Cancelled',
}

/** PrimeVue Tag severities: green done, amber problems or late, red missed, grey skipped and cancelled (§8.2). */
export function stateSeverity(
  state: ChecklistRunState,
  late = false,
): 'success' | 'warn' | 'danger' | 'secondary' | 'info' {
  switch (state) {
    case 'Done':
      return late ? 'warn' : 'success'
    case 'DoneWithProblems':
      return 'warn'
    case 'Missed':
      return 'danger'
    case 'Open':
    case 'InProgress':
      return 'info'
    default:
      return 'secondary'
  }
}

/** "Done with problems", "Done · late" (completed late, §5.2). */
export function stateText(state: ChecklistRunState, late = false): string {
  return late && (state === 'Done' || state === 'DoneWithProblems')
    ? `${stateLabels[state]} · late`
    : stateLabels[state]
}

export const allStates: ChecklistRunState[] = [
  'Open',
  'InProgress',
  'Done',
  'DoneWithProblems',
  'Missed',
  'Skipped',
  'Cancelled',
  'Waiting',
]

export const kindLabels: Record<ChecklistItemKind, string> = { Check: 'Check', Value: 'Value', Text: 'Text' }
export const photoLabels: Record<ChecklistPhoto, string> = {
  None: 'No photo',
  Optional: 'Photo optional',
  Required: 'Photo required',
}
export const outcomeLabels: Record<ChecklistItemOutcome, string> = {
  Done: 'Done',
  NotApplicable: 'Not applicable',
  Problem: 'Problem',
}

/** A number as entered: a point or a comma for the decimals; null for anything else. */
export function parseNumber(text: string | null | undefined): number | null {
  if (text === null || text === undefined) return null
  const t = text.trim().replace(',', '.')
  if (!/^[+-]?(\d+(\.\d*)?|\.\d+)$/.test(t)) return null
  return Number(t)
}

/** "18–26 °C", "at least 18 °C", "°C"; empty without a range or a unit. */
export function rangeText(item: { min?: number | null; max?: number | null; unit?: string | null }): string {
  const unit = item.unit ? ` ${item.unit}` : ''
  const { min, max } = item
  if (min !== null && min !== undefined && max !== null && max !== undefined) return `${min}–${max}${unit}`
  if (min !== null && min !== undefined) return `at least ${min}${unit}`
  if (max !== null && max !== undefined) return `at most ${max}${unit}`
  return item.unit ?? ''
}

/** A value outside the item's range, either end inclusive (§4.1): a problem. */
export function outOfRange(
  item: { kind: ChecklistItemKind; min?: number | null; max?: number | null },
  value: string | null,
): boolean {
  if (item.kind !== 'Value') return false
  const n = parseNumber(value)
  if (n === null) return false
  return (
    (item.min !== null && item.min !== undefined && n < item.min) ||
    (item.max !== null && item.max !== undefined && n > item.max)
  )
}

/** A page's Markdown with a task list item (`- [ ]`, `- [x]`), which Import from a page reads (§4.3). */
export function hasTaskList(markdown: string): boolean {
  return /^\s*[-*+] \[[ xX]\]\s/m.test(markdown)
}

/** "12 of 20" and the share, for the sticky bar. */
export function progressText(p: ChecklistRunProgress): string {
  return `${p.filled} of ${p.total}`
}

export function progressShare(p: ChecklistRunProgress): number {
  return p.total === 0 ? 0 : Math.round((p.filled / p.total) * 100)
}

/** What still blocks completing (§5.2), as the summary lists it; empty when it can be completed. */
export function blocking(p: ChecklistRunProgress): string[] {
  const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`
  return [
    p.requiredOpen ? `${plural(p.requiredOpen, 'required item', 'required items')} still open` : null,
    p.problemsWithoutNote ? `${plural(p.problemsWithoutNote, 'problem needs', 'problems need')} a note` : null,
    p.photosMissing ? `${plural(p.photosMissing, 'required photo', 'required photos')} missing` : null,
  ].filter((x): x is string => x !== null)
}

/** The run's items in order, with their sections' titles. */
export function runItems(run: ChecklistRun): (ChecklistRunItem & { section: string })[] {
  return run.sections.flatMap((s) => s.items.map((i) => ({ ...i, section: s.title })))
}

/** A section's progress: items filled in of all. */
export function sectionProgress(items: readonly ChecklistRunItem[]): { filled: number; total: number } {
  return { filled: items.filter((i) => i.entry?.outcome).length, total: items.length }
}

/**
 * What a change of an item sends (§5.2): the whole item. A Value or Text item sends no outcome of its own unless it is not
 * applicable or a problem by hand; the server makes it done, or a problem for a value out of range.
 */
export function itemRequest(
  item: ChecklistRunItem,
  change: { outcome?: ChecklistItemOutcome | null; value?: string | null; comment?: string | null },
): ChecklistRunItemRequest {
  const current = item.entry
  const outcome = 'outcome' in change ? (change.outcome ?? null) : (current?.outcome ?? null)
  const value = 'value' in change ? (change.value ?? null) : (current?.value ?? null)
  const comment = 'comment' in change ? (change.comment ?? null) : (current?.comment ?? null)
  const manual = outcome === 'NotApplicable' || (outcome === 'Problem' && !outOfRange(item, value))
  return {
    outcome: item.kind === 'Check' || manual ? outcome : null,
    value: item.kind === 'Check' || outcome === 'NotApplicable' ? null : value?.trim() || null,
    comment: comment?.trim() || null,
  }
}

// --- the editor's draft (§4.3) -------------------------------------------------------------------------------------------

/** An item as the editor holds it: its own copy, numbers as typed, a uid for the list's keys before it has a key. */
export interface DraftItem {
  uid: string
  key: string | null
  text: string
  help: string
  helpPage: { id: string; title: string; number: number | null } | null
  kind: ChecklistItemKind
  required: boolean
  notApplicableAllowed: boolean
  unit: string
  min: string
  max: string
  photo: ChecklistPhoto
}

export interface DraftSection {
  uid: string
  key: string | null
  title: string
  help: string
  items: DraftItem[]
}

let uids = 0
const uid = () => `u${++uids}`

export function newItem(text = ''): DraftItem {
  return {
    uid: uid(),
    key: null,
    text,
    help: '',
    helpPage: null,
    kind: 'Check',
    required: true,
    notApplicableAllowed: false,
    unit: '',
    min: '',
    max: '',
    photo: 'None',
  }
}

export function newSection(title = ''): DraftSection {
  return { uid: uid(), key: null, title, help: '', items: [newItem()] }
}

const draftItem = (i: ChecklistItemView): DraftItem => ({
  uid: uid(),
  key: i.key,
  text: i.text,
  help: i.help ?? '',
  helpPage: i.helpPage ? { id: i.helpPage.id, title: i.helpPage.title, number: i.helpPage.number ?? null } : null,
  kind: i.kind,
  required: i.required,
  notApplicableAllowed: i.notApplicableAllowed,
  unit: i.unit ?? '',
  min: i.min === null || i.min === undefined ? '' : String(i.min),
  max: i.max === null || i.max === undefined ? '' : String(i.max),
  photo: i.photo,
})

/** The checklist's sections as a draft: copies, never the query's (deeply readonly) objects. */
export function toDraft(checklist: Pick<Checklist, 'sections'>): DraftSection[] {
  return checklist.sections.map((s) => ({
    uid: uid(),
    key: s.key,
    title: s.title,
    help: s.help ?? '',
    items: s.items.map(draftItem),
  }))
}

/** The draft as the save sends it; empty items (no text) are left out. */
export function toRequest(sections: readonly DraftSection[]): ChecklistSectionRequest[] {
  return sections.map((s) => ({
    key: s.key,
    title: s.title.trim(),
    help: s.help.trim() || null,
    items: s.items
      .filter((i) => i.text.trim())
      .map((i) => ({
        key: i.key,
        text: i.text.trim(),
        help: i.help.trim() || null,
        helpPageId: i.helpPage?.id ?? null,
        kind: i.kind,
        required: i.required,
        notApplicableAllowed: i.notApplicableAllowed,
        unit: i.kind === 'Value' ? i.unit.trim() || null : null,
        min: i.kind === 'Value' ? parseNumber(i.min) : null,
        max: i.kind === 'Value' ? parseNumber(i.max) : null,
        photo: i.photo,
      })),
  }))
}

/** The draft's problems the browser can see before saving, by item uid or section uid. */
export function draftProblems(sections: readonly DraftSection[]): Record<string, string> {
  const problems: Record<string, string> = {}
  if (sections.length > 30) problems.sections = 'At most 30 sections.'
  if (sections.reduce((n, s) => n + s.items.filter((i) => i.text.trim()).length, 0) > 200)
    problems.sections = 'At most 200 items.'
  for (const s of sections) {
    if (!s.title.trim()) problems[s.uid] = 'A title.'
    else if (s.title.trim().length > 100) problems[s.uid] = 'At most 100 characters.'
    for (const i of s.items) {
      if (i.text.trim().length > 200) problems[i.uid] = 'At most 200 characters.'
      else if (i.kind === 'Value') {
        const min = parseNumber(i.min)
        const max = parseNumber(i.max)
        if (i.min.trim() && min === null) problems[i.uid] = 'The minimum is a number.'
        else if (i.max.trim() && max === null) problems[i.uid] = 'The maximum is a number.'
        else if (min !== null && max !== null && min > max) problems[i.uid] = 'The maximum is at least the minimum.'
      }
    }
  }
  return problems
}

/** Where an item is: its section's index and its own. */
export function findItem(sections: readonly DraftSection[], uid: string): { section: number; index: number } | null {
  for (let s = 0; s < sections.length; s++) {
    const index = sections[s]!.items.findIndex((i) => i.uid === uid)
    if (index >= 0) return { section: s, index }
  }
  return null
}

/** An item moved to a section at an index (counted before it is taken out), as a drop puts it. */
export function moveItem(sections: DraftSection[], uid: string, section: number, index: number): DraftSection[] {
  const at = findItem(sections, uid)
  if (!at || !sections[section]) return sections
  const item = sections[at.section]!.items[at.index]!
  const target = at.section === section && at.index < index ? index - 1 : index
  const next = sections.map((s) => ({ ...s, items: s.items.filter((i) => i.uid !== uid) }))
  next[section]!.items.splice(Math.max(0, Math.min(target, next[section]!.items.length)), 0, item)
  return next
}

/** An item one place up or down, over a section's edge into the next section. */
export function stepItem(sections: DraftSection[], uid: string, by: -1 | 1): DraftSection[] {
  const at = findItem(sections, uid)
  if (!at) return sections
  const count = sections[at.section]!.items.length
  if (by === -1 && at.index === 0)
    return at.section === 0 ? sections : moveItem(sections, uid, at.section - 1, sections[at.section - 1]!.items.length)
  if (by === 1 && at.index === count - 1)
    return at.section === sections.length - 1 ? sections : moveItem(sections, uid, at.section + 1, 0)
  return moveItem(sections, uid, at.section, at.index + (by === 1 ? 2 : -1))
}

/** A section one place up or down. */
export function stepSection(sections: DraftSection[], uid: string, by: -1 | 1): DraftSection[] {
  const index = sections.findIndex((s) => s.uid === uid)
  const to = index + by
  if (index < 0 || to < 0 || to >= sections.length) return sections
  const next = [...sections]
  const [moved] = next.splice(index, 1)
  next.splice(to, 0, moved!)
  return next
}

/** A section dropped at an index (counted before it is taken out). */
export function moveSection(sections: DraftSection[], uid: string, index: number): DraftSection[] {
  const from = sections.findIndex((s) => s.uid === uid)
  if (from < 0) return sections
  const target = from < index ? index - 1 : index
  const next = [...sections]
  const [moved] = next.splice(from, 1)
  next.splice(Math.max(0, Math.min(target, next.length)), 0, moved!)
  return next
}

// --- the run's header (§5.2) -------------------------------------------------------------------------------------------

const clockFormat = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' })
const longDayFormat = new Intl.DateTimeFormat(undefined, { weekday: 'long', day: 'numeric', month: 'long' })

/** "09:00": a time of day without seconds. */
export function clock(value: string | null | undefined): string {
  return value ? clockFormat.format(new Date(value)) : ''
}

/** "Tuesday 1 December": a run's day (a yyyy-mm-dd), as its header says it. */
export function longDay(day: string): string {
  return longDayFormat.format(new Date(`${day.slice(0, 10)}T12:00:00`))
}

/** "Morning check · Tuesday 1 December · due 09:00" without the checklist: the assignment, the day and the deadline. */
export function runSubtitle(run: Pick<ChecklistRun, 'assignment' | 'day' | 'dueAt'>): string {
  return [run.assignment?.name, longDay(run.day), run.dueAt ? `due ${clock(run.dueAt)}` : null]
    .filter(Boolean)
    .join(' · ')
}
