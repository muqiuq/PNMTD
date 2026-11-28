import type { S } from '@/api/resources'
import type { Status } from '@/components/StatusBadge.vue'

interface ZoneLike {
  enabled: boolean
  recordsMatch: boolean
  requiresProcessing: boolean
  forceUpdate: boolean
  lastChecked: string | null
}

type RecordType = S['DnsZoneResourceType']

/** A zone's state: off, waiting for its first check, records differ, or all match. */
export function zoneStatus(z: ZoneLike): { status: Status; label: string } {
  if (!z.enabled) return { status: 'Disabled', label: 'Disabled' }
  if (z.requiresProcessing || z.forceUpdate || !z.lastChecked) return { status: 'NoData', label: 'Check pending' }
  return z.recordsMatch ? { status: 'Ok', label: 'Records match' } : { status: 'Failing', label: 'Mismatch' }
}

export const logLabel: Record<string, string> = {
  NEW_ENTRY: 'Record added',
  REMOVED_ENTRY: 'Record removed',
  ENTRY_DISCREPANCY: 'Mismatch',
  ENTRY_ACCEPTED: 'Answer accepted',
}

/** The types the record form adds (docs/fix-run1-plan.md §10.5). */
export const RECORD_TYPES: RecordType[] = ['A', 'AAAA', 'CNAME', 'MX', 'TXT', 'SRV', 'NS', 'CAA', 'PTR']

/** A value as the zone file has it: MX with its priority first. */
export function recordValue(type: RecordType, value: string, priority: number | null | undefined): string {
  return type === 'MX' && priority != null ? `${priority} ${value}` : value
}

/** A row of the first view (§10.1): neither matching nor ignored. */
export const isMismatch = (r: { isMatch: boolean; ignore: boolean }) => !r.isMatch && !r.ignore

/** A record's TTL and the fields of its value, by type (§10.3): what the row's and the form's fields edit. */
export interface RecordDraft {
  ttl: number | null
  /** A, AAAA, CNAME, NS, PTR, TXT; CAA's value. */
  value: string
  /** MX's and SRV's priority. */
  priority: number | null
  weight: number | null
  port: number | null
  /** MX's host, SRV's target. */
  target: string
  flags: number | null
  tag: string
}

export function emptyDraft(ttl: number | null = null): RecordDraft {
  return { ttl, value: '', priority: null, weight: null, port: null, target: '', flags: 0, tag: 'issue' }
}

const int = (text: string | undefined) => (text !== undefined && /^\d+$/.test(text) ? Number(text) : null)

/** A record's fields from its value as the server shows it. */
export function draftOf(type: RecordType, value: string, priority: number | null, ttl: number | null): RecordDraft {
  const draft = emptyDraft(ttl)
  const parts = value.trim().split(/\s+/)
  switch (type) {
    case 'MX':
      draft.priority = priority
      draft.target = value
      break
    case 'SRV':
      draft.priority = int(parts[0])
      draft.weight = int(parts[1])
      draft.port = int(parts[2])
      draft.target = parts[3] ?? ''
      break
    case 'CAA': {
      const caa = /^(\d+)\s+(\S+)\s+(.*)$/s.exec(value.trim())
      draft.flags = int(caa?.[1]) ?? 0
      draft.tag = caa?.[2] ?? 'issue'
      draft.value = (caa?.[3] ?? '').replace(/^"(.*)"$/s, '$1').replace(/\\(.)/g, '$1')
      break
    }
    default:
      draft.value = value
  }
  return draft
}

/** The value the API takes (DnsRecordRequest.value): as the zone file has it, TXT as the text itself. */
export function draftValue(type: RecordType, d: RecordDraft): string {
  switch (type) {
    case 'MX':
      return `${d.priority ?? ''} ${d.target.trim()}`.trim()
    case 'SRV':
      return [d.priority, d.weight, d.port, d.target.trim()].map((p) => p ?? '').join(' ')
    case 'CAA':
      return `${d.flags ?? 0} ${d.tag.trim()} ${d.value.trim()}`
    case 'TXT':
      return d.value
    default:
      return d.value.trim()
  }
}

/** What the fields lack before the server is asked, by field: ttl and value. */
export function draftErrors(type: RecordType, d: RecordDraft): Record<string, string> {
  const errors: Record<string, string> = {}
  if (d.ttl === null || d.ttl < 0) errors.ttl = 'The TTL in seconds, 0 or more.'
  const port = (n: number | null) => n !== null && n >= 0 && n <= 65_535
  if (type === 'MX' && (!port(d.priority) || !d.target.trim())) errors.value = 'A priority (0 to 65535) and a host.'
  else if (type === 'SRV' && (!port(d.priority) || !port(d.weight) || !port(d.port) || !d.target.trim()))
    errors.value = 'Priority, weight and port (0 to 65535), and a target.'
  else if (
    type === 'CAA' &&
    (d.flags === null || d.flags > 255 || !/^[a-z0-9]+$/i.test(d.tag.trim()) || !d.value.trim())
  )
    errors.value = 'Flags (0 to 255), a tag such as issue, and a value.'
  else if (type === 'TXT' && /[\r\n]/.test(d.value)) errors.value = 'One line: TXT has no line breaks.'
  else if (!['MX', 'SRV', 'CAA', 'TXT'].includes(type) && !d.value.trim()) errors.value = 'The value is required.'
  return errors
}

/**
 * A record's name as the server reads it (DnsRecordInput.Owner): @ for the zone, a name ending in a dot as it is, else
 * relative to the zone unless it ends with the zone's name. Null where it is outside the zone.
 */
export function ownerName(input: string, zone: string): string | null {
  const text = input.trim().toLowerCase()
  const z = zone.replace(/\.$/, '').toLowerCase()
  if (!text) return null
  const name =
    text === '@'
      ? z
      : text.endsWith('.')
        ? text.slice(0, -1)
        : text === z || text.endsWith(`.${z}`)
          ? text
          : `${text}.${z}`
  return name === z || name.endsWith(`.${z}`) ? name : null
}

/** The last check's answer is too old to accept (§10.4): older than the zone's interval. */
export function answerStale(zone: Pick<S['DnsZoneDetail'], 'answersChecked' | 'interval'>, now: number): boolean {
  return !zone.answersChecked || now - Date.parse(zone.answersChecked) > zone.interval * 1000
}

const sameName = (a: string, b: string) => a.replace(/\.$/, '').toLowerCase() === b.replace(/\.$/, '').toLowerCase()

/** The resolvers' answer for one name and type. */
export function answerOf(zone: Pick<S['DnsZoneDetail'], 'answers'>, name: string, type: RecordType) {
  return zone.answers.find((a) => a.recordType === type && sameName(a.name, name))
}

/** A row "Not in the zone file" (§10.5): an answer no record is paired with, and the TTL its set has. */
export interface ExtraAnswer {
  name: string
  recordType: RecordType
  value: string
  priority: number | null
  ttl: number
}

export function extraAnswers(zone: Pick<S['DnsZoneDetail'], 'answers' | 'records' | 'defaultTtl'>): ExtraAnswer[] {
  return zone.answers.flatMap((set) =>
    set.answers
      .filter((a) => a.extra)
      .map((a) => ({
        name: set.name,
        recordType: set.recordType,
        value: a.value,
        priority: a.priority,
        ttl:
          zone.records.find((r) => r.recordType === set.recordType && sameName(r.name, set.name))?.ttl ??
          zone.defaultTtl,
      })),
  )
}

/** "a", "a and b", "a, b and c". */
export function listOf(values: string[]): string {
  return values.length <= 1 ? (values[0] ?? '') : `${values.slice(0, -1).join(', ')} and ${values[values.length - 1]}`
}

const allRecordsKey = 'pnmt.dns.allRecords'

/** Whether *All records* is open (§10.1): the browser remembers. */
export function loadAllRecordsOpen(storage: Pick<Storage, 'getItem'> = localStorage): boolean {
  try {
    return storage.getItem(allRecordsKey) === 'open'
  } catch {
    return false
  }
}

export function saveAllRecordsOpen(open: boolean, storage: Pick<Storage, 'setItem'> = localStorage) {
  try {
    storage.setItem(allRecordsKey, open ? 'open' : 'closed')
  } catch {
    // Storage full or off: it lasts this visit.
  }
}

/** A new zone's text (§10.6): with the SOA record the server needs, its serial today's. */
export function defaultZoneFile(today: Date = new Date()): string {
  const serial = `${today.getFullYear()}${String(today.getMonth() + 1).padStart(2, '0')}${String(today.getDate()).padStart(2, '0')}00`
  return [
    '$ORIGIN example.org.',
    '$TTL 3600',
    '@        IN SOA   ns1.example.org. hostmaster.example.org. (',
    `                  ${serial} ; serial`,
    '                  3600       ; refresh',
    '                  900        ; retry',
    '                  1209600    ; expire',
    '                  300 )      ; minimum',
    '@        IN NS    ns1.example.org.',
    '@        IN A     203.0.113.10',
    'www      IN A     203.0.113.11',
    '',
  ].join('\n')
}
