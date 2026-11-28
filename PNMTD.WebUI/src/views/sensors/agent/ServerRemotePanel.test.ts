import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import { mountWithUi } from '@/test/mount'
import ServerRemotePanel from './ServerRemotePanel.vue'

const server = (platform: S['AgentPlatform'], reboot: boolean, update: boolean): S['AgentServerDetail'] =>
  ({
    server: { platform },
    remote: {
      reboot: {
        capable: true,
        rights: { allowed: reboot, anytime: false, at: ['04:00'], days: [] },
        unavailable: reboot ? null : 'Not allowed on the server.',
        allow: 'the PNMT Sensor window’s Remote tab',
        nextAt: null,
        nextText: null,
        pending: null,
      },
      update: {
        capable: true,
        allowed: update,
        unavailable: null,
        allow: 'the PNMT Sensor window’s Remote tab',
        version: '1.31.0',
        current: null,
        last: null,
      },
    },
  }) as unknown as S['AgentServerDetail']

// The Reboots line: its tag and what it says.
const reboots = (panel: ReturnType<typeof mountWithUi>) =>
  panel
    .findAll('dd')[0]!
    .findAll('.line > *')
    .map((e) => e.text())

describe('ServerRemotePanel', () => {
  it('says the times a server allows reboots at', () => {
    const panel = mountWithUi(ServerRemotePanel, { props: { server: server('Linux', true, true) } })
    expect(reboots(panel)).toEqual(['allowed', 'at 04:00, every day'])
  })

  it("says off once where a server allows no reboots, not the tag's off again", () => {
    const panel = mountWithUi(ServerRemotePanel, { props: { server: server('Windows', false, false) } })
    expect(reboots(panel)).toEqual(['off'])
  })
})
