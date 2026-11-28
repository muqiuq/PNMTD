import type { ApiError } from '@/api/client'
import type { S } from '@/api/resources'
import { looksLikeNetwork, parseList } from '../agent/serverSettings'
import { scheduleError, type BackupSchedule } from './backupSchedule'

/**
 * A router's settings as the sensor form and the settings dialog edit them (docs/mikrotik-plan.md
 * §11.1), and what they send as SensorRequest.mikrotik.
 */
export interface MikrotikDraft {
  mode: S['MikrotikMode']
  address: string
  sshPort: number | null
  sourceAddress: string
  /** Null is off (docs/mikrotik-backup-plan.md §2). */
  backupIntervalHours: BackupSchedule
  /** Null: as it is, or for a new router the installation's default (docs/mikrotik-backup-plan.md §3.3). */
  encryptBackups: boolean | null
  managementAccess: boolean
  includeSecrets: boolean
  diagnostics: boolean
  /** The login warnings (docs/fix-run1-plan.md §6.2). */
  logins: RouterLoginsDraft
}

/** A router's login warnings as the form edits them (docs/fix-run1-plan.md §6.2): the lists as typed, one per line. */
export interface RouterLoginsDraft {
  level: S['AlarmLevel']
  successful: boolean
  failed: boolean
  ways: S['RouterLoginWay'][]
  exceptAccounts: string
  exceptNetworks: string
}

/** The ways into a router, as RouterOS's log names them. */
export const ROUTER_WAYS: { value: S['RouterLoginWay']; label: string }[] = [
  { value: 'Winbox', label: 'WinBox' },
  { value: 'WebFig', label: 'WebFig' },
  { value: 'Api', label: 'API' },
  { value: 'Ssh', label: 'SSH' },
  { value: 'Telnet', label: 'Telnet' },
  { value: 'Ftp', label: 'FTP' },
  { value: 'Console', label: 'Console' },
]

/** Off, successful and failed, every way, no exceptions: a new router's, as the server's record has them. */
export const newLoginsDraft = (): RouterLoginsDraft => ({
  level: 'Off',
  successful: true,
  failed: true,
  ways: ROUTER_WAYS.map((w) => w.value),
  exceptAccounts: '',
  exceptNetworks: '',
})

/** A copy of its own: the query's data is read only, and its lists must not be shared. */
export function loginsDraftFrom(l: S['RouterLoginAlarmSettings'] | null | undefined): RouterLoginsDraft {
  const d = newLoginsDraft()
  return {
    level: l?.level ?? d.level,
    successful: l?.successful ?? d.successful,
    failed: l?.failed ?? d.failed,
    ways: [...(l?.ways ?? d.ways)],
    exceptAccounts: (l?.exceptAccounts ?? []).join('\n'),
    exceptNetworks: (l?.exceptNetworks ?? []).join('\n'),
  }
}

export const loginsRequest = (d: RouterLoginsDraft): S['RouterLoginAlarmSettings'] => ({
  level: d.level,
  successful: d.successful,
  failed: d.failed,
  ways: ROUTER_WAYS.map((w) => w.value).filter((w) => d.ways.includes(w)),
  exceptAccounts: parseList(d.exceptAccounts),
  exceptNetworks: parseList(d.exceptNetworks),
})

/** The networks typed that aren't one, for the form's own check. */
export const badNetworks = (d: RouterLoginsDraft) => parseList(d.exceptNetworks).filter((n) => !looksLikeNetwork(n))

export const MODES: { value: S['MikrotikMode']; label: string; hint: string; needsGateway: boolean }[] = [
  {
    value: 'WireGuardSsh',
    label: 'WireGuard + SSH',
    hint: 'The router dials PNMTD; PNMTD logs in through the tunnel. Every feature.',
    needsGateway: true,
  },
  {
    value: 'WireGuardOnly',
    label: 'WireGuard only',
    hint: 'The tunnel alone: its state is the sensor’s state.',
    needsGateway: true,
  },
  {
    value: 'DirectSsh',
    label: 'Direct SSH',
    hint: 'PNMTD logs in at an address it can reach. No tunnel.',
    needsGateway: false,
  },
]

export const modeLabel = (mode: S['MikrotikMode'] | undefined) => MODES.find((m) => m.value === mode)?.label ?? '–'

/** The fields the server validates, for its errors (field names as in its problem details). */
export const MIKROTIK_FIELDS = [
  'mikrotik',
  'mikrotik.mode',
  'mikrotik.address',
  'mikrotik.sshPort',
  'mikrotik.sourceAddress',
  'mikrotik.backupIntervalHours',
  'mikrotik.managementAccess',
  'mikrotik.logins.exceptAccounts',
  'mikrotik.logins.exceptNetworks',
] as const

/** The server's errors for the router's fields; a network's own (mikrotik.logins.exceptNetworks.2) shows with the list. */
export function mikrotikErrors(e: ApiError): Record<string, string | undefined> {
  const errors: Record<string, string | undefined> = Object.fromEntries(MIKROTIK_FIELDS.map((f) => [f, e.field(f)]))
  const network = Object.entries(e.errors).find(([k]) => k.startsWith('mikrotik.logins.exceptNetworks.'))?.[1]?.[0]
  errors['mikrotik.logins.exceptNetworks'] ??= network
  return errors
}

/**
 * WireGuard + SSH by default where the gateway runs (§3.1), Direct SSH without it; the backup schedule the
 * installation gives new routers.
 */
export function newMikrotikDraft(wireGuard = false, backupIntervalHours: number | null = 24): MikrotikDraft {
  return {
    mode: wireGuard ? 'WireGuardSsh' : 'DirectSsh',
    address: '',
    sshPort: 22,
    sourceAddress: '',
    backupIntervalHours,
    encryptBackups: null,
    managementAccess: false,
    includeSecrets: false,
    diagnostics: false,
    logins: newLoginsDraft(),
  }
}

export function draftFromRouter(m: S['MikrotikRouterDetail']): MikrotikDraft {
  return {
    mode: m.mode,
    address: m.address ?? '',
    sshPort: m.sshPort,
    sourceAddress: m.sourceAddress ?? '',
    backupIntervalHours: m.backupIntervalHours,
    encryptBackups: m.encryptBackups,
    managementAccess: m.managementAccess,
    includeSecrets: m.includeSecrets,
    diagnostics: m.diagnostics,
    logins: loginsDraftFrom(m.logins),
  }
}

export function mikrotikRequestFromDraft(d: MikrotikDraft): S['MikrotikRouterRequest'] {
  const direct = d.mode === 'DirectSsh'
  return {
    mode: d.mode,
    address: direct ? d.address.trim() || null : null,
    sshPort: d.sshPort ?? 22,
    sourceAddress: direct ? d.sourceAddress.trim() || null : null,
    backupIntervalHours: d.backupIntervalHours ?? null,
    encryptBackups: d.encryptBackups,
    managementAccess: direct ? false : d.managementAccess,
    includeSecrets: d.includeSecrets,
    diagnostics: d.diagnostics,
    logins: loginsRequest(d.logins),
  }
}

/** The checks the form makes before it asks the server, which checks everything again. */
export function draftErrors(d: MikrotikDraft): Record<string, string | undefined> {
  const address = d.address.trim()
  return {
    'mikrotik.address':
      d.mode === 'DirectSsh' && !address
        ? 'The host name or address PNMTD connects to.'
        : /\s/.test(address)
          ? 'A host name or an address, without spaces.'
          : undefined,
    'mikrotik.sshPort': d.sshPort === null || d.sshPort < 1 || d.sshPort > 65535 ? 'Between 1 and 65535.' : undefined,
    'mikrotik.backupIntervalHours': scheduleError(d.backupIntervalHours),
    'mikrotik.logins.exceptNetworks': badNetworks(d.logins).length
      ? `Not a network such as 10.8.0.0/16 or 2001:db8::/32: ${badNetworks(d.logins).join(', ')}`
      : undefined,
  }
}

/** What a change of the settings means for the router: what the admin has to do on it. */
export function changeHints(m: S['MikrotikRouterDetail'], d: MikrotikDraft): string[] {
  const hints: string[] = []
  if (m.mode !== d.mode) {
    hints.push('A new mode needs the new join script on the router.')
  } else if (d.mode === 'DirectSsh' && (m.address ?? '') !== d.address.trim()) {
    hints.push('Another address: PNMTD pins the host key again at its next login.')
  }
  if ((m.sourceAddress ?? '') !== d.sourceAddress.trim()) {
    hints.push('A new source address takes effect when the new join script is pasted on the router.')
  }
  if (m.diagnostics !== d.diagnostics || m.includeSecrets !== d.includeSecrets) {
    hints.push('The group pnmt-read changes with the new join script: paste it on the router.')
  }
  return hints
}

// --- the join script's options and acknowledged differences (docs/mikrotik-join-options-plan.md) -------------------

type ScriptRouter = Pick<S['MikrotikRouterDetail'], 'mode' | 'managementAccess'>
type Difference = S['MikrotikScriptDifference']

/** Whether the router's join script has firewall rules, so that its option Firewall rules means anything (§2.1). */
export const scriptHasRules = (m: ScriptRouter) =>
  m.mode === 'WireGuardSsh' || (m.mode === 'WireGuardOnly' && m.managementAccess)

/** What PNMT's firewall rules let through, for the option's hint. */
export function rulesHint(m: ScriptRouter): string {
  const what =
    m.mode === 'WireGuardSsh'
      ? m.managementAccess
        ? "PNMTD's SSH and custom tunnels' management ports"
        : "PNMTD's SSH"
      : "custom tunnels' management ports"
  return `Accepts ${what} on the interface pnmt, first in the filter list.`
}

/** The differences no acknowledgement covers: the warning's (§3.4). */
export const openDifferences = (differences: Difference[]) => differences.filter((d) => !d.acknowledgement)

/** Those acknowledged as intended: greyed out in the Setup tab, with who, when and why. */
export const acknowledgedDifferences = (differences: Difference[]) => differences.filter((d) => !!d.acknowledgement)

/** Who may acknowledge a difference, or remove its acknowledgement: CanWrite, and for the Admin settings' an Admin (§3.1). */
export const mayAcknowledge = (d: Difference, isAdmin: boolean) => !d.admin || isAdmin
