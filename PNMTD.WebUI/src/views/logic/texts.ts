import type { LogicActionKind } from '@/api/logic'

/**
 * A logic's texts in the editor (docs/logic-plan.md §4.6), as PNMTD.Logics.LogicTexts has them: the placeholders, the defaults the
 * fields show as their placeholders, the limits, and a sample filling for the previews. The server renders the real ones (the test).
 */

export const placeholders: { name: string; is: string }[] = [
  { name: 'host', is: "the host's name" },
  { name: 'sensor', is: "the sensor's name" },
  { name: 'code', is: 'the code, 471' },
  { name: 'state', is: 'OK, Warning or Failure' },
  { name: 'previousCode', is: 'the code of the event before' },
  { name: 'previousState', is: 'the state of the event before' },
  {
    name: 'message',
    is: "the event's message (left out on boards and in the lounge for sensors whose messages name people)",
  },
  { name: 'time', is: "the event's time, 10:42" },
  { name: 'date', is: "the event's date" },
  { name: 'since', is: 'when the run opened, "03:12, 41 min" (end actions)' },
  { name: 'duration', is: 'how long it lasted, "41 min" (end actions)' },
  { name: 'logic', is: "the logic's name" },
  { name: 'link', is: "the sensor's page (Pushover, e-mail, tickets and the lounge)" },
  { name: 'count', is: 'for how often and how many at once' },
]

const known = new Set(placeholders.map((p) => p.name))

/** The placeholders a text names that don't exist: the server refuses them when saving. */
export function unknownPlaceholders(text: string | null | undefined): string[] {
  if (!text) return []
  const found = [...text.matchAll(/\{(\w+)\}/g)].map((m) => m[1]!).filter((p) => !known.has(p))
  return [...new Set(found)]
}

/** A title's default: a box's, a notice's, a push's subject; end actions: "Resolved: …" (LogicTexts.DefaultTitle). */
export function defaultTitle(kind: LogicActionKind, end: boolean): string {
  return end ? 'Resolved: {sensor}' : kind === 'RedmineTicket' ? '{host}: {sensor} — {state}' : '{host}: {sensor}'
}

/** A text's default (LogicTexts.DefaultText). */
export function defaultText(kind: LogicActionKind, end: boolean): string {
  if (kind === 'LoungeLine') return '{state} again after {duration}.'
  if (kind === 'SensorEvent') return '{logic}: {host}: {sensor} is {state} (code {code}).'
  if (kind === 'Acknowledge') return 'Acknowledged by logic {logic}.'
  if (end) return '{sensor} is {state} again (since {since}).'
  if (kind === 'Pushover' || kind === 'Email' || kind === 'Address' || kind === 'RedmineTicket')
    return '{state} — code {code}. {message}\n{link}'
  return '{state} — code {code}. {message}'
}

/** The labels of the two text fields per kind. */
export function textLabels(kind: LogicActionKind): { title: string; text: string } {
  switch (kind) {
    case 'BoardMessage':
    case 'LoungeMessage':
      return { title: 'Title', text: 'Text' }
    case 'Pushover':
      return { title: 'Title', text: 'Message' }
    case 'Email':
    case 'Address':
    case 'RedmineTicket':
      return { title: 'Subject', text: 'Text' }
    case 'SensorEvent':
      return { title: 'Title', text: "The event's message" }
    case 'Acknowledge':
      return { title: 'Title', text: 'Note' }
    case 'LoungeLine':
      return { title: 'Title', text: 'The line' }
    default:
      return { title: 'Title', text: 'Text' }
  }
}

/**
 * Their limits where the plan sets them (§4.3, §4.7): a box's and a notice's title is one line of 100, their text up to 1000. The others
 * are the server's to check (null: no counter, no cut in the field).
 */
export function textLimits(kind: LogicActionKind): { title: number | null; text: number | null } {
  if (kind === 'BoardMessage' || kind === 'LoungeMessage') return { title: 100, text: 1000 }
  return { title: null, text: null }
}

export interface SampleValues {
  host: string
  sensor: string
  code: number
  logic: string
}

/** A text as the preview shows it: the template or its default, with sample values; the real filling is the server's (the test). */
export function sampleFill(
  template: string | null | undefined,
  fallback: string,
  v: SampleValues,
  wall: boolean,
): string {
  const text = template && template.trim() ? template : fallback
  const state = v.code >= 900 && v.code <= 999 ? 'Warning' : v.code >= 200 && v.code < 300 ? 'OK' : 'Failure'
  const values: Record<string, string> = {
    host: v.host,
    sensor: v.sensor,
    code: String(v.code),
    state,
    previousCode: '200',
    previousState: 'OK',
    message: 'The event’s message',
    time: '10:42',
    date: '2026-11-29',
    since: '10:42, 41 min',
    duration: '41 min',
    logic: v.logic,
    link: wall ? '' : 'https://pnmt.example/sensors/…',
    count: '3',
  }
  return text
    .replace(/\{(\w+)\}/g, (m, name: string) => values[name] ?? m)
    .split('\n')
    .map((l) => l.trimEnd())
    .filter((l, i, all) => l || (i > 0 && all[i - 1]))
    .join('\n')
    .trim()
}
