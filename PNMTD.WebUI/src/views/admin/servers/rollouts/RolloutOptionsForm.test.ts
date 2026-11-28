import { describe, expect, it, vi } from 'vitest'
import { mountWithUi } from '@/test/mount'
import RolloutOptionsForm from './RolloutOptionsForm.vue'
import type { RolloutOptions } from './rolloutFormat'

// PrimeVue's selects ask for the media; jsdom has none.
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))

const options = (patch: Partial<RolloutOptions> = {}): RolloutOptions => ({
  order: 'LeastImportantFirst',
  canary: 1,
  waveSize: 5,
  wavePercent: false,
  concurrency: 2,
  pauseMinutes: 10,
  window: { from: '22:00', to: '04:00', days: [] },
  backMinutes: 60,
  stableMinutes: 10,
  stateCheck: true,
  servicesCheck: true,
  diagnosticsCheck: false,
  reboot: 'NextAllowed',
  onlyWhenNeeded: true,
  checksAfterReboot: true,
  warningsFail: false,
  stopAfter: 1,
  stopAfterPercent: false,
  onFailure: 'Pause',
  offline: 'WaitUntilEnd',
  offlineHours: 4,
  retry: false,
  quiet: true,
  quietMinutes: 120,
  report: true,
  mode: 'Upgrade',
  listsFirst: true,
  includeRemovals: false,
  ...patch,
})

describe('RolloutOptionsForm', () => {
  it('names each number and the days by its label (the input carries the id the label is for)', () => {
    const form = mountWithUi(RolloutOptionsForm, { props: { kind: 'OsUpdate', modelValue: options() } })
    const labelled = [
      'ro-canary',
      'ro-wave',
      'ro-concurrency',
      'ro-pause',
      'ro-back',
      'ro-stable',
      'ro-stop',
      'ro-quiet',
    ]
    for (const id of labelled) {
      expect(form.find(`label[for="${id}"]`).exists(), id).toBe(true)
      expect(form.find(`input#${id}`).exists(), id).toBe(true)
    }
    expect(form.find('label[for="ro-days"]').exists()).toBe(true)
    expect(form.find('input#ro-days').exists()).toBe(true)
  })
})
