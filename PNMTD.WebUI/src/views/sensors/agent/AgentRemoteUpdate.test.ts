import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { createPinia } from 'pinia'
import ConfirmationService from 'primevue/confirmationservice'
import PrimeVue from 'primevue/config'
import ToastService from 'primevue/toastservice'
import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import { mountWithUi } from '@/test/mount'
import AgentRemoteUpdate from './AgentRemoteUpdate.vue'

// An outdated agent that lets PNMT update it, in a rollout of the given kind (docs/fix-run1-plan.md §8.3, §8.4).
const server = (kind: S['RolloutKind']): S['AgentServerDetail'] =>
  ({
    server: { platform: 'Linux', agentVersion: '1.30.1' },
    remote: {
      update: {
        capable: true,
        allowed: true,
        unavailable: null,
        allow: 'pnmt-agent config remote-update on',
        version: '1.31.0',
        current: null,
        last: null,
      },
    },
    rollout: { id: '00000000-0000-0000-0000-000000000001', name: 'Night', kind, state: 'Running' },
  }) as unknown as S['AgentServerDetail']

const mountHint = (kind: S['RolloutKind']) =>
  mountWithUi(AgentRemoteUpdate, {
    props: { server: server(kind), canManage: true },
    global: {
      plugins: [
        [PrimeVue, { unstyled: true }],
        ToastService,
        ConfirmationService,
        [VueQueryPlugin, { queryClient: new QueryClient({ defaultOptions: { queries: { retry: false } } }) }],
        createPinia(),
      ],
      stubs: { RouterLink: { template: '<a><slot /></a>' } },
    },
  })

describe('AgentRemoteUpdate', () => {
  it("shows the server's agent-update rollout as its update in progress", () => {
    const hint = mountHint('AgentUpdate')
    expect(hint.find('a').exists()).toBe(true)
    expect(hint.text()).toContain('Night')
  })

  it('takes an OS-update rollout of the server for no update of its agent', () => {
    const hint = mountHint('OsUpdate')
    expect(hint.text()).not.toContain('Night')
  })
})
