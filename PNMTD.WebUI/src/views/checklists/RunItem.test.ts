import { describe, expect, it, vi } from 'vitest'
import type { ChecklistRunItem } from '@/api/checklists'
import { mountWithUi } from '@/test/mount'
import RunItem from './RunItem.vue'

// jsdom has no matchMedia, which PrimeVue uses when it mounts.
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))

const item = (over: Partial<ChecklistRunItem> = {}): ChecklistRunItem => ({
  key: 'i1',
  text: 'Dashboard all green',
  help: null,
  helpPage: null,
  kind: 'Check',
  required: true,
  notApplicableAllowed: true,
  unit: null,
  min: null,
  max: null,
  photo: 'None',
  entry: null,
  lastValue: null,
  ...over,
})

const mountItem = (i: ChecklistRunItem, canFill = true) =>
  mountWithUi(RunItem, { props: { item: i, canFill, saving: false, canReadPages: true }, attachTo: document.body })

describe('RunItem (docs/checklists-plan.md §5.2)', () => {
  it('ticks a check with its large box, and unticks it', async () => {
    const w = mountItem(item())
    await w.find('[data-test="run-item-box"]').trigger('click')
    expect(w.emitted('change')?.[0]).toEqual([{ outcome: 'Done', value: null, comment: null }])
    await w.setProps({
      item: item({
        entry: {
          outcome: 'Done',
          value: null,
          comment: null,
          outOfRange: false,
          byUserId: null,
          byName: 'Anna',
          at: '2026-12-01T07:12:00Z',
          photo: null,
        },
      }),
    })
    expect(w.find('[role="checkbox"]').attributes('aria-checked')).toBe('true')
    expect(w.text()).toContain('Anna')
    await w.find('[data-test="run-item-box"]').trigger('click')
    expect(w.emitted('change')?.[1]).toEqual([{ outcome: null, value: null, comment: null }])
  })

  it('asks the reason for not applicable before saving it', async () => {
    const w = mountItem(item())
    await w.find('[data-test="run-item-more"]').trigger('click')
    await w.find('[data-test="run-item-na"]').trigger('click')
    expect(w.emitted('change')).toBeUndefined()
    expect(w.find('[data-test="run-item-reason-save"]').attributes('disabled')).toBeDefined()
    await w.find('[data-test="run-item-reason"]').setValue('No alarms overnight')
    await w.find('form').trigger('submit')
    expect(w.emitted('change')?.[0]).toEqual([
      { outcome: 'NotApplicable', value: null, comment: 'No alarms overnight' },
    ])
  })

  it('offers not applicable only where the item allows it', async () => {
    const w = mountItem(item({ notApplicableAllowed: false }))
    await w.find('[data-test="run-item-more"]').trigger('click')
    expect(w.find('[data-test="run-item-na"]').exists()).toBe(false)
    expect(w.find('[data-test="run-item-problem"]').exists()).toBe(true)
  })

  it('saves a value on leaving the field, shows it out of range as a problem and asks for its note', async () => {
    const w = mountItem(
      item({
        kind: 'Value',
        text: 'Temperature',
        unit: '°C',
        min: 18,
        max: 26,
        lastValue: { value: '21', at: '', runId: 'r' },
      }),
    )
    expect(w.find('[data-test="run-item-last"]').text()).toBe('Last: 21 °C')
    const input = w.find('[data-test="run-item-value"]')
    await input.setValue('29')
    await input.trigger('blur')
    expect(w.emitted('change')?.[0]).toEqual([{ outcome: null, value: '29', comment: null }])
    expect(w.text()).toContain('Out of range: a problem')
    expect(w.find('[data-test="run-item-comment"]').exists()).toBe(true)
  })

  it('shows a run it can’t fill read only', () => {
    const w = mountItem(item(), false)
    expect(w.find('[data-test="run-item-box"]').attributes('disabled')).toBeDefined()
    expect(w.find('[data-test="run-item-more"]').exists()).toBe(false)
  })
})
