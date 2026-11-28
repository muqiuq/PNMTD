import type { S } from '@/api/resources'
import { platformCodes } from '@/views/admin/servers/agentFormat'

/**
 * A server's conditions and login warnings (docs/fix-run1-plan.md §5.3, §5.4), for its Settings tab and Admin → Servers →
 * Defaults (§5.7): the settings with every value filled in, the rows of the conditions' table, the kinds of login, and the lists
 * typed one per line.
 */

export type AlarmLevel = S['AlarmLevel']
export type LoginGroup = S['LoginGroup']

export interface LoginSettings {
  level: AlarmLevel
  successful: boolean
  failed: boolean
  kinds: LoginGroup[]
  adminsOnly: boolean
  exceptAccounts: string[]
  exceptNetworks: string[]
}

export interface AlarmSettings {
  failedLogins: AlarmLevel
  failedLoginThreshold: number
  criticalEntries: AlarmLevel
  keyAdded: AlarmLevel
  securityUpdates: AlarmLevel
  securityUpdateDays: number
  adminLogins: boolean
  logins: LoginSettings
}

/** A new server's, as the server's record has them (§5.3's last column). */
export const defaultSettings: AlarmSettings = {
  failedLogins: 'Warning',
  failedLoginThreshold: 10,
  criticalEntries: 'Off',
  keyAdded: 'Failure',
  securityUpdates: 'Off',
  securityUpdateDays: 7,
  adminLogins: true,
  logins: {
    level: 'Off',
    successful: true,
    failed: true,
    kinds: ['Remote', 'Console'],
    adminsOnly: false,
    exceptAccounts: [],
    exceptNetworks: [],
  },
}

/** Every value filled in, and a copy of its own: the query's data is read only and its lists must not be shared. */
export function fullSettings(s: S['ServerAlarmSettings'] | null | undefined): AlarmSettings {
  const d = defaultSettings
  const l = s?.logins
  return {
    failedLogins: s?.failedLogins ?? d.failedLogins,
    failedLoginThreshold: s?.failedLoginThreshold ?? d.failedLoginThreshold,
    criticalEntries: s?.criticalEntries ?? d.criticalEntries,
    keyAdded: s?.keyAdded ?? d.keyAdded,
    securityUpdates: s?.securityUpdates ?? d.securityUpdates,
    securityUpdateDays: s?.securityUpdateDays ?? d.securityUpdateDays,
    adminLogins: s?.adminLogins ?? d.adminLogins,
    logins: {
      level: l?.level ?? d.logins.level,
      successful: l?.successful ?? d.logins.successful,
      failed: l?.failed ?? d.logins.failed,
      kinds: [...(l?.kinds ?? d.logins.kinds)],
      adminsOnly: l?.adminsOnly ?? d.logins.adminsOnly,
      exceptAccounts: [...(l?.exceptAccounts ?? [])],
      exceptNetworks: [...(l?.exceptNetworks ?? [])],
    },
  }
}

/** The same settings, value by value (the kinds in any order). */
export function sameSettings(a: AlarmSettings, b: AlarmSettings): boolean {
  const norm = (s: AlarmSettings) =>
    JSON.stringify({ ...s, logins: { ...s.logins, kinds: [...s.logins.kinds].sort() } })
  return norm(a) === norm(b)
}

export const levelLabels: Record<AlarmLevel, string> = { Off: 'Off', Warning: 'Warning', Failure: 'Failure' }

/** The choices of a condition: Off, Warning, Failure; Off and Failure where it has no warning twin (466, 467). */
export const levelOptions = (warning = true) =>
  (warning ? (['Off', 'Warning', 'Failure'] as AlarmLevel[]) : (['Off', 'Failure'] as AlarmLevel[])).map((value) => ({
    value,
    label: levelLabels[value],
  }))

/** A row of the conditions' table (§5.3, §5.5): how it is raised, how it ends, its codes. */
export interface ConditionRow {
  key:
    | 'failedLogins'
    | 'criticalEntries'
    | 'keyAdded'
    | 'securityUpdates'
    | 'highRisk'
    | 'updateFailed'
    | 'adminLogins'
    | 'agent'
  label: string
  /** The failure code, and its warning twin where it has one. */
  codes: number[]
  ends: string
  /** Set here; the OS update rows on the OS updates panel (Servers: Manage), the agent's own never. */
  editable: boolean
  hint?: string
}

/** The table of §5.3 for a platform: Windows has no unregistered keys, security updates or OS updates. */
export function conditionRows(platform: S['AgentPlatform'] | null | undefined): ConditionRow[] {
  const linux = platform === 'Linux'
  const c = platformCodes(platform)
  const twin = (code: number) => [code, code + 500]
  const rows: ConditionRow[] = [
    {
      key: 'failedLogins',
      label: 'Bursts of failed logins',
      codes: twin(c.loginFailures),
      ends: 'when acknowledged',
      editable: true,
      hint: linux
        ? 'from the threshold in 10 minutes, lockouts, not in sudoers'
        : 'from the threshold in 10 minutes, lockouts',
    },
    {
      key: 'criticalEntries',
      label: 'Critical entries',
      codes: twin(c.critical),
      ends: 'when acknowledged',
      editable: true,
      hint: linux ? 'journal: emerg, alert, crit' : 'System and Application logs',
    },
  ]
  if (linux) {
    rows.push(
      {
        key: 'keyAdded',
        label: "SSH key added that isn't registered",
        codes: twin(c.keyAdded!),
        ends: 'when acknowledged',
        editable: true,
      },
      {
        key: 'securityUpdates',
        label: 'Security updates pending',
        codes: twin(c.securityUpdates!),
        ends: 'while they are pending',
        editable: true,
      },
      {
        key: 'highRisk',
        label: 'High-risk update',
        codes: [c.highRisk!],
        ends: 'when installed, or acknowledged on the OS updates tab',
        editable: false,
        hint: 'set with the OS updates',
      },
      {
        key: 'updateFailed',
        label: 'Failed upgrade',
        codes: [c.updateFailed!],
        ends: 'when marked handled on the OS updates tab',
        editable: false,
        hint: 'set with the OS updates',
      },
    )
  }
  rows.push(
    {
      key: 'adminLogins',
      label: 'Admin logins',
      codes: [c.adminLogin],
      ends: 'an event, never a state',
      editable: true,
      hint: linux ? 'SSH, console' : 'console, RDP, SSH, WinRM',
    },
    {
      key: 'agent',
      label: "The agent's own problems",
      codes: [linux ? 461 : 451],
      ends: 'while they last',
      editable: false,
      hint: 'the clock, problems in 3 heartbeats in a row' + (linux ? ', a refused config.yaml' : ''),
    },
  )
  return rows
}

/** The kinds of login (§5.4: the access watch's groups), with what each holds on the platform. */
export function loginGroups(
  platform: S['AgentPlatform'] | null | undefined,
): { value: LoginGroup; label: string; hint: string }[] {
  const linux = platform === 'Linux'
  return [
    { value: 'Remote', label: 'Remote', hint: linux ? 'SSH' : 'RDP, SSH, WinRM' },
    { value: 'Console', label: 'Console', hint: linux ? 'tty, local' : 'console, unlock, cached' },
    ...(linux
      ? []
      : [
          {
            value: 'Network' as LoginGroup,
            label: 'Network',
            hint: 'shares, RPC, batch; Windows records it for admins only',
          },
        ]),
    { value: 'Elevation', label: 'Elevation', hint: linux ? 'sudo, su' : 'none recorded on Windows' },
    { value: 'FileTransfer', label: 'File transfer', hint: linux ? 'SFTP' : 'none recorded on Windows' },
  ]
}

/** A list typed one per line or comma-separated: trimmed, without empty entries and repeats (case-insensitive). */
export function parseList(text: string): string[] {
  const seen = new Set<string>()
  const out: string[] = []
  for (const part of text.split(/[\n,;]+/)) {
    const value = part.trim()
    if (value && !seen.has(value.toLowerCase())) {
      seen.add(value.toLowerCase())
      out.push(value)
    }
  }
  return out
}

/** An address or a network as the server accepts it: 10.8.0.0/16, 2001:db8::/32, 192.0.2.7. The server checks host bits. */
export function looksLikeNetwork(text: string): boolean {
  const [address, prefix, ...rest] = text.trim().split('/')
  if (!address || rest.length > 0) return false
  const v4 = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(address)
  if (v4) {
    if (v4.slice(1).some((o) => Number(o) > 255)) return false
    return prefix === undefined || (/^\d{1,2}$/.test(prefix) && Number(prefix) <= 32)
  }
  if (/^[0-9a-f:]+$/i.test(address) && address.includes(':')) {
    return prefix === undefined || (/^\d{1,3}$/.test(prefix) && Number(prefix) <= 128)
  }
  return false
}

/** "Warning: 954", the codes a level writes. */
export const codeOf = (codes: number[], level: AlarmLevel) =>
  level === 'Off' ? null : level === 'Warning' && codes.length > 1 ? codes[1]! : codes[0]!
