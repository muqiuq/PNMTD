import type {
  BoardMessageKind,
  Importance,
  LogicAction,
  LogicCondition,
  LogicDefinition,
  LogicMode,
  LogicRefName,
  LogicReferenceKind,
  LogicScope,
  LogicTrigger,
  LogicWho,
} from '@/api/logic'
import { minutesText } from './labels'

/**
 * The sentence that says what a logic does (docs/logic-plan.md §8.1), built from its definition and the names of what it refers to:
 * "When **UPS cellar** sends **471**: an alert on **Office wall**, and Pushover to **the day's responsible** (with fallbacks). When it's
 * over: withdraw, resolved." The list shows it per row; the editor on top, following every change. Pure: the names come in, a deleted
 * one says so, an unknown one says "?".
 */

/** A piece of the sentence: the names and what matters in bold. */
export interface Segment {
  text: string
  strong?: boolean
}

type Parts = Segment[]

export interface SentenceNames {
  /** The definition's references by kind and id (LogicDetail.names, plus what the editor picked since). */
  names: readonly LogicRefName[]
  /** Redmine's projects by id, when known: "a Redmine ticket in **IT**". */
  projects?: Readonly<Record<number, string>>
}

const plain = (text: string): Segment => ({ text })
const bold = (text: string): Segment => ({ text, strong: true })

/** Lists of parts: "A", "A or B", "A, B or C"; more than max: "A, B or 3 more". */
function join(items: Parts[], word: 'or' | 'and', max = 3, more?: (n: number) => string): Parts {
  if (!items.length) return []
  const shown = items.length > max ? items.slice(0, max - 1) : items
  const rest = items.length - shown.length
  const all = rest > 0 ? [...shown, [plain(more ? more(rest) : `${rest} more`)]] : shown
  const out: Parts = []
  all.forEach((p, i) => {
    if (i > 0) out.push(plain(i === all.length - 1 ? ` ${word} ` : ', '))
    out.push(...p)
  })
  return out
}

/** Parts joined by ", " and the last by ", and " (two by " and ", unless always: the actions, as the plan says them). */
function listAnd(items: Parts[], always = false): Parts {
  const out: Parts = []
  items.forEach((p, i) => {
    if (i > 0) out.push(plain(i === items.length - 1 ? (items.length > 2 || always ? ', and ' : ' and ') : ', '))
    out.push(...p)
  })
  return out
}

/** Parts joined by ", " (the end actions: "withdraw, resolved"). */
function listComma(items: Parts[]): Parts {
  const out: Parts = []
  items.forEach((p, i) => {
    if (i > 0) out.push(plain(', '))
    out.push(...p)
  })
  return out
}

function nameOf(n: SentenceNames, kind: LogicReferenceKind, id: string | null | undefined): string {
  if (!id) return '?'
  const found = n.names.find((x) => x.kind === kind && x.id === id)
  if (!found) return '?'
  return found.exists ? found.name : `${found.name} (deleted)`
}

// --- When --------------------------------------------------------------------------------------------------------------

const importanceText = (i: Importance) => (i === 'High' ? 'High' : `${i} or higher`)

function scopeParts(scope: LogicScope | undefined, n: SentenceNames): Parts {
  const s = scope ?? {}
  const sensors = (s.sensorIds ?? []).map((id) => [bold(nameOf(n, 'Sensor', id))])
  const hosts = (s.hostIds ?? []).map((id) => [bold(nameOf(n, 'Host', id))])
  const pieces: Parts[] = []
  if (s.everything) {
    pieces.push(
      s.importanceAtLeast && s.importanceAtLeast !== 'Low'
        ? [plain('a sensor of importance '), bold(importanceText(s.importanceAtLeast))]
        : [bold('any sensor')],
    )
  } else {
    if (sensors.length) pieces.push(join(sensors, 'or', 3, (k) => `${k} more sensors`))
    if (hosts.length) pieces.push([plain('a sensor of '), ...join(hosts, 'or', 3, (k) => `${k} more hosts`)])
  }
  if (!pieces.length) return [bold('no sensor yet')]
  const out = join(pieces, 'or', 3)
  const excluded = (s.excludeSensorIds ?? []).map((id) => [bold(nameOf(n, 'Sensor', id))])
  if (excluded.length) out.push(plain(' (except '), ...join(excluded, 'and', 2, (k) => `${k} more`), plain(')'))
  return out
}

function verbParts(t: LogicTrigger): Parts {
  const codes = (t.codes ?? '').trim()
  if (codes) return [plain(' sends '), bold(codes.replace(/\s*,\s*/g, ', ').replace(/\s*-\s*/g, '-'))]
  switch (t.codeKind ?? 'NotOk') {
    case 'Any':
      return [plain(' sends '), bold('any code')]
    case 'Ok':
      return [plain(' turns '), bold('OK')]
    case 'Warning':
      return [plain(' turns '), bold('Warning')]
    case 'Failure':
      return [plain(' '), bold('fails')]
    case 'NotOk':
      return [plain(' turns '), bold('not OK')]
  }
}

function triggerParts(t: LogicTrigger | undefined, n: SentenceNames): Parts {
  const trigger = t ?? {}
  const out: Parts = [...scopeParts(trigger.scope, n), ...verbParts(trigger)]
  if (trigger.change === 'EveryEvent') out.push(plain(' (every event)'))
  const m = trigger.message
  if (m && m.text.trim()) {
    out.push(
      m.mode === 'Matches' ? plain(' with a message matching ') : plain(' with “'),
      m.mode === 'Matches' ? bold(`/${m.text}/`) : bold(m.text),
      ...(m.mode === 'Matches' ? [] : [plain('” in the message')]),
    )
  }
  if (trigger.notified === 'NobodyReached') out.push(plain(' and '), bold('no notification rule reached anybody'))
  if (trigger.notified === 'SomebodyReached') out.push(plain(' and '), bold('a notification rule reached somebody'))
  return out
}

// --- Only if -----------------------------------------------------------------------------------------------------------

const dayShort: Record<string, string> = {
  Monday: 'Mon',
  Tuesday: 'Tue',
  Wednesday: 'Wed',
  Thursday: 'Thu',
  Friday: 'Fri',
  Saturday: 'Sat',
  Sunday: 'Sun',
}
const weekOrder = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

function conditionParts(c: LogicCondition, n: SentenceNames): Parts {
  switch (c.kind ?? 'Time') {
    case 'Time': {
      switch (c.when ?? 'WorkingHours') {
        case 'WorkingHours':
          return [bold('in working hours')]
        case 'OutsideWorkingHours':
          return [bold('outside working hours')]
        case 'WorkingDay':
          return [bold('on a working day')]
        case 'ClosedDay':
          return [bold('on a closed day')]
        case 'Window': {
          const days = [...(c.weekdays ?? [])].sort((a, b) => weekOrder.indexOf(a) - weekOrder.indexOf(b))
          const when: Parts =
            days.length && days.length < 7 ? [plain('on '), bold(days.map((d) => dayShort[d] ?? d).join(', '))] : []
          if (c.from && c.to) {
            if (when.length) when.push(plain(' '))
            when.push(plain('from '), bold(c.from), plain(' to '), bold(c.to))
          }
          return when.length ? when : [bold('any time')]
        }
      }
      return []
    }
    case 'Sensor': {
      const state = c.state ?? 'Ok'
      const is = c.is ?? true
      const phrase = is
        ? { Ok: 'is OK', Warning: 'warns', Failure: 'fails', NotOk: "isn't OK" }[state]
        : { Ok: "isn't OK", Warning: "doesn't warn", Failure: "doesn't fail", NotOk: 'is OK' }[state]
      return [bold(nameOf(n, 'Sensor', c.sensorId)), plain(` ${phrase}`)]
    }
    case 'HowOften': {
      const count = c.count ?? 0
      return [
        plain('it matched '),
        bold(`${count} time${count === 1 ? '' : 's'}`),
        plain(' within '),
        bold(minutesText(c.withinMinutes ?? 0)),
        plain((c.perSensor ?? true) ? ' on the same sensor' : ' on any of its sensors'),
      ]
    }
    case 'HowMany':
      return [
        plain('at least '),
        bold(String(c.atLeast ?? 0)),
        plain(' of its sensors are '),
        bold((c.state ?? 'NotOk') === 'Failure' ? 'failing' : 'not OK'),
      ]
  }
}

// --- Then --------------------------------------------------------------------------------------------------------------

const boxNames: Record<BoardMessageKind, string> = {
  Alert: 'an alert',
  Warning: 'a warning',
  Maintenance: 'a maintenance note',
  Information: 'an information',
  Success: 'an all-clear',
}

function whoParts(who: LogicWho | null | undefined, n: SentenceNames, withOptions = true): Parts {
  const w = who ?? {}
  const kind = w.kind ?? 'DayResponsible'
  const out: Parts = []
  switch (kind) {
    case 'DayResponsible':
      out.push(bold("the day's responsible"))
      break
    case 'Responsibility':
      out.push(plain('the responsible of '), bold(nameOf(n, 'Responsibility', w.id)))
      break
    case 'Person':
      out.push(bold(nameOf(n, 'User', w.id)))
      break
    case 'Group':
      out.push(plain('the group '), bold(nameOf(n, 'Group', w.id)))
      break
    case 'Same':
      return [bold('the same people')]
  }
  if (!withOptions) return out
  const fallbacks = w.fallbacks ?? true
  const standIn = w.standInUserId
    ? nameOf(n, 'User', w.standInUserId)
    : w.standInGroupId
      ? nameOf(n, 'Group', w.standInGroupId)
      : null
  const notes: Parts[] = []
  if (kind === 'DayResponsible' || kind === 'Responsibility')
    notes.push([plain(fallbacks ? 'with fallbacks' : 'no fallbacks')])
  if (fallbacks && standIn) notes.push([plain('then '), bold(standIn)])
  if (w.hours === 'WorkingHours') notes.push([plain('working hours only')])
  if (notes.length) out.push(plain(' ('), ...listComma(notes), plain(')'))
  return out
}

function boardsParts(a: LogicAction, n: SentenceNames): Parts {
  if (a.allBoards) return [bold('every board')]
  const boards = (a.boardIds ?? []).map((id) => [bold(nameOf(n, 'Board', id))])
  return boards.length ? join(boards, 'and', 3, (k) => `${k} more boards`) : [bold('no board yet')]
}

const short = (text: string, max = 40) => (text.length > max ? `${text.slice(0, max - 1)}…` : text)

function actionParts(a: LogicAction, n: SentenceNames, mode: LogicMode): Parts {
  const escalation: Parts =
    mode === 'WhileItLasts' && a.escalateEveryMinutes
      ? [plain(', escalating every '), bold(minutesText(a.escalateEveryMinutes))]
      : []
  switch (a.kind ?? 'BoardMessage') {
    case 'BoardMessage':
      return [plain(`${boxNames[a.boardKind ?? 'Alert']} on `), ...boardsParts(a, n)]
    case 'LoungeMessage':
      return [
        plain(`${boxNames[a.boardKind ?? 'Warning']} in `),
        bold('the lounge'),
        ...(a.forVoices ? [plain(' (the voices may take it up)')] : []),
      ]
    case 'Pushover': {
      const priority = a.priority && a.priority !== 'ByImportance' ? ` (${a.priority.toLowerCase()})` : ''
      return [plain(`Pushover${priority} to `), ...whoParts(a.who, n), ...escalation]
    }
    case 'Email':
      return [plain('an e-mail to '), ...whoParts(a.who, n), ...escalation]
    case 'Address':
      return [plain('a message to '), bold(a.address?.trim() ? short(a.address.trim()) : 'no address yet')]
    case 'SensorEvent':
      return [
        plain('an event '),
        bold(a.code === null || a.code === undefined ? '?' : String(a.code)),
        plain(' on '),
        bold(nameOf(n, 'Sensor', a.sensorId)),
        ...(a.passThrough ? [plain(' (passed through to logic)')] : []),
      ]
    case 'Acknowledge':
      return [plain('acknowledge it')]
    case 'ChecklistRun':
      return [plain('a run of '), bold(nameOf(n, 'Checklist', a.checklistId)), plain(' for '), ...whoParts(a.who, n)]
    case 'RedmineTicket': {
      const project = a.projectId !== null && a.projectId !== undefined ? n.projects?.[a.projectId] : undefined
      return [plain('a Redmine ticket'), ...(project ? [plain(' in '), bold(project)] : [])]
    }
    case 'LoungeLine':
      return [plain('a line in the lounge')]
  }
}

/** An end action (§4.4): resolved to the same people, or to others; an event; the lounge line. */
function endParts(a: LogicAction, n: SentenceNames, mode: LogicMode): Parts {
  const same = (a.who?.kind ?? 'Same') === 'Same'
  switch (a.kind ?? 'Pushover') {
    case 'Pushover':
      return same ? [plain('resolved')] : [plain('resolved to '), ...whoParts(a.who, n, false)]
    case 'Email':
      return same ? [plain('resolved by e-mail')] : [plain('resolved by e-mail to '), ...whoParts(a.who, n, false)]
    case 'Address':
      return [plain('resolved to '), bold(a.address?.trim() ? short(a.address.trim()) : 'no address yet')]
    default:
      return actionParts(a, n, mode)
  }
}

// --- the whole ---------------------------------------------------------------------------------------------------------

/** The sentence of a logic, in parts. */
export function sentence(definition: LogicDefinition, mode: LogicMode, n: SentenceNames): Segment[] {
  const d = definition ?? {}
  const lasts = mode === 'WhileItLasts'
  const out: Parts = [plain(lasts ? 'When ' : 'Each time '), ...triggerParts(d.trigger, n)]
  if (lasts && d.waitMinutes) out.push(plain(' and it lasts '), bold(minutesText(d.waitMinutes)))
  const conditions = (d.conditions ?? []).map((c) => conditionParts(c, n)).filter((p) => p.length)
  if (conditions.length) out.push(plain(', only if '), ...listAnd(conditions))
  out.push(plain(': '))
  const actions = (d.actions ?? []).map((a) => actionParts(a, n, mode))
  out.push(...(actions.length ? listAnd(actions, true) : [bold('nothing yet')]), plain('.'))
  if (lasts) {
    const end: Parts[] = []
    if ((d.actions ?? []).some((a) => a.kind === 'BoardMessage' && a.withdrawWhenOver)) end.push([plain('withdraw')])
    for (const a of d.endActions ?? []) end.push(endParts(a, n, mode))
    if (end.length) out.push(plain(" When it's over: "), ...listComma(end), plain('.'))
  } else if (d.cooldownMinutes) {
    out.push(plain(' At most once every '), bold(minutesText(d.cooldownMinutes)), plain(' per sensor.'))
  }
  if (d.duringRollouts) out.push(plain(' Also during rollouts.'))
  return merge(out)
}

/** Neighbouring plain parts as one, so the sentence renders without seams. */
function merge(parts: Parts): Segment[] {
  const out: Segment[] = []
  for (const p of parts) {
    if (!p.text) continue
    const last = out[out.length - 1]
    if (last && !!last.strong === !!p.strong) last.text += p.text
    else out.push({ ...p })
  }
  return out
}

/** The sentence as text, the bold parts in **…**: for tests, titles and the CSV-minded. */
export const sentenceMarkdown = (segments: Segment[]) =>
  segments.map((s) => (s.strong ? `**${s.text}**` : s.text)).join('')

/** The sentence as plain text. */
export const sentenceText = (segments: Segment[]) => segments.map((s) => s.text).join('')
