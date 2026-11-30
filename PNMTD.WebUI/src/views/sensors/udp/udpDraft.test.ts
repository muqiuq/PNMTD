import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import { changeHints, draftFromNode, draftHints, newUdpDraft, udpRequest } from './udpDraft'

const node = {
  deviceId: 40_001,
  deviceIdBytes: '9C 41',
  keyFamily: 'HmacSha256',
  allowedSuites: ['HmacSha256_32', 'HmacSha256_64'],
  responseSuite: null,
  sessionMode: 'None',
  ackMode: 'OnRequest',
  replayProtection: true,
  eventMode: 'Alive',
  bootAndDataEvents: false,
  reported: null,
} as unknown as S['UdpNodeDetail']

describe('editing a node', () => {
  it('starts from its settings and sends them back unchanged, without key or token', () => {
    const draft = draftFromNode(node)
    expect(draft.manual).toBe(false)
    expect(udpRequest(draft)).toEqual({
      deviceId: 40_001,
      keyFamily: 'HmacSha256',
      allowedSuites: ['HmacSha256_32', 'HmacSha256_64'],
      responseSuite: null,
      sessionMode: 'None',
      ackMode: 'OnRequest',
      replayProtection: true,
      eventMode: 'Alive',
      bootAndDataEvents: false,
      key: null,
      token: null,
    })
    expect(changeHints(node, draft)).toEqual([])
  })

  it('says what a change means for the device', () => {
    const draft = {
      ...draftFromNode(node),
      deviceId: 7,
      keyFamily: 'Aes' as const,
      allowedSuites: ['AesCmac32' as const],
      sessionMode: 'JoinRequired' as const,
    }
    const hints = changeHints(node, draft)
    expect(hints).toHaveLength(4)
    expect(hints[0]).toContain('from 40001 to 7')
    expect(hints[1]).toContain('new key')
    expect(hints[2]).toBe('Packets in HMAC-SHA256/32, HMAC-SHA256/64 are rejected from now on.')
    expect(hints[3]).toContain('must JOIN')
  })

  it('does not announce a generated key when one is entered, but that it applies at once', () => {
    const draft = {
      ...draftFromNode(node),
      keyFamily: 'Aes' as const,
      manual: true,
      key: '000102030405060708090A0B0C0D0E0F',
    }
    const hints = changeHints(node, { ...draft, allowedSuites: [...node.allowedSuites] })
    expect(hints.some((h) => h.includes('gets a new key'))).toBe(false)
    expect(hints).toContain('The new key or token applies at once: sessions and the counter window are reset.')
    // An empty id keeps it: no hint.
    expect(changeHints(node, { ...draftFromNode(node), deviceId: null })).toEqual([])
  })
})

describe('EVENT packets (docs/udp-direct-events-plan.md)', () => {
  it('are only alive for a new node', () => {
    expect(newUdpDraft().eventMode).toBe('Alive')
    expect(udpRequest(newUdpDraft()).bootAndDataEvents).toBe(false)
  })

  it('say what switching means', () => {
    expect(changeHints(node, { ...draftFromNode(node), eventMode: 'Direct' })).toEqual([
      "From the device's next EVENT on channel 0 on, its code and message are the node's state.",
    ])
    const direct = {
      ...node,
      eventMode: 'Direct',
      reported: { code: 503, message: 'Pump: overcurrent', at: '2026-11-29T09:13:00Z' },
    } as unknown as S['UdpNodeDetail']
    const back = changeHints(direct, { ...draftFromNode(direct), eventMode: 'Alive' })
    expect(back).toHaveLength(1)
    expect(back[0]).toContain('(503) is forgotten')
    expect(changeHints(direct, draftFromNode(direct))).toEqual([])
  })

  it('warn when anyone could set the state', () => {
    const warns = (d: ReturnType<typeof newUdpDraft>) => draftHints(d).some((h) => h.startsWith('EVENT packets set'))
    const direct = { ...newUdpDraft(), eventMode: 'Direct' as const }
    expect(warns(direct)).toBe(false)
    expect(warns({ ...direct, allowedSuites: ['Token32', 'HmacSha256_32'] })).toBe(true)
    expect(warns({ ...direct, replayProtection: false })).toBe(true)
    expect(warns({ ...newUdpDraft(), allowedSuites: ['Token32'] })).toBe(false)
  })
})
