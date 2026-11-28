import { describe, expect, it } from 'vitest'
import {
  codeOf,
  conditionRows,
  defaultSettings,
  fullSettings,
  levelOptions,
  loginGroups,
  looksLikeNetwork,
  parseList,
  sameSettings,
} from './serverSettings'

describe("a server's settings (docs/fix-run1-plan.md §5.3, §5.4)", () => {
  it('fills in what the API leaves out with a new server’s defaults, and copies the lists', () => {
    const full = fullSettings({ failedLogins: 'Failure', logins: { level: 'Warning', exceptAccounts: ['backup'] } })
    expect(full.failedLogins).toBe('Failure')
    expect(full.failedLoginThreshold).toBe(10)
    expect(full.keyAdded).toBe('Failure')
    expect(full.logins).toEqual({ ...defaultSettings.logins, level: 'Warning', exceptAccounts: ['backup'] })
    expect(fullSettings(null)).toEqual(defaultSettings)
    // A copy: editing it doesn't touch the defaults (or a query's read-only data).
    fullSettings(null).logins.kinds.push('Network')
    expect(defaultSettings.logins.kinds).toEqual(['Remote', 'Console'])
  })

  it('compares value by value, the kinds in any order', () => {
    const a = fullSettings(null)
    const b = fullSettings({ logins: { kinds: ['Console', 'Remote'] } })
    expect(sameSettings(a, b)).toBe(true)
    expect(sameSettings(a, { ...b, adminLogins: false })).toBe(false)
  })

  it('offers Off, Warning and Failure, or Off and Failure without a warning twin', () => {
    expect(levelOptions().map((o) => o.value)).toEqual(['Off', 'Warning', 'Failure'])
    expect(levelOptions(false).map((o) => o.value)).toEqual(['Off', 'Failure'])
  })
})

describe('the conditions’ table (§5.3)', () => {
  it('has the platform’s rows, codes and how each ends', () => {
    const windows = conditionRows('Windows')
    expect(windows.map((r) => r.key)).toEqual(['failedLogins', 'criticalEntries', 'adminLogins', 'agent'])
    expect(windows[0]!.codes).toEqual([454, 954])
    expect(windows[0]!.ends).toBe('when acknowledged')
    const linux = conditionRows('Linux')
    expect(linux.map((r) => r.key)).toEqual([
      'failedLogins',
      'criticalEntries',
      'keyAdded',
      'securityUpdates',
      'highRisk',
      'updateFailed',
      'adminLogins',
      'agent',
    ])
    expect(linux.find((r) => r.key === 'keyAdded')!.codes).toEqual([465, 965])
    expect(linux.find((r) => r.key === 'securityUpdates')!.ends).toBe('while they are pending')
    expect(linux.find((r) => r.key === 'highRisk')!).toMatchObject({ codes: [466], editable: false })
    expect(linux.find((r) => r.key === 'agent')!).toMatchObject({
      codes: [461],
      ends: 'while they last',
      editable: false,
    })
  })

  it('names the code a level writes', () => {
    expect(codeOf([454, 954], 'Warning')).toBe(954)
    expect(codeOf([454, 954], 'Failure')).toBe(454)
    expect(codeOf([466], 'Failure')).toBe(466)
    expect(codeOf([454, 954], 'Off')).toBeNull()
  })
})

describe('the login warnings (§5.4)', () => {
  it('offers the access watch’s groups, network only where Windows records it', () => {
    expect(loginGroups('Windows').map((g) => g.value)).toEqual([
      'Remote',
      'Console',
      'Network',
      'Elevation',
      'FileTransfer',
    ])
    expect(loginGroups('Linux').map((g) => g.value)).toEqual(['Remote', 'Console', 'Elevation', 'FileTransfer'])
  })

  it('reads a list typed one per line, without empties and repeats', () => {
    expect(parseList(' backup \n\nBACKUP, deploy; svc ')).toEqual(['backup', 'deploy', 'svc'])
    expect(parseList('')).toEqual([])
  })

  it('knows a network when it sees one', () => {
    for (const ok of ['10.8.0.0/16', '192.0.2.7', '0.0.0.0/0', '2001:db8::/32', '::1', 'fe80::1/128']) {
      expect(looksLikeNetwork(ok), ok).toBe(true)
    }
    for (const bad of ['vpn', '10.8.0.0/33', '256.1.1.1', '10.8.0/16', '2001:db8::/129', '10.0.0.0/8/9', '']) {
      expect(looksLikeNetwork(bad), bad).toBe(false)
    }
  })
})
