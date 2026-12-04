import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import type { ZabbixSeverity } from '@/shared/zabbix'
import SeverityChips from './SeverityChips.vue'

/** docs/zabbix-open-problems-plan.md §6: six chips, worst first; the model worst first; the last chosen one can't be switched off. */
function show(chosen: ZabbixSeverity[]) {
  const w = mount(SeverityChips, {
    props: {
      modelValue: chosen,
      label: 'Severities',
      'onUpdate:modelValue': (v: ZabbixSeverity[]) => w.setProps({ modelValue: v }),
    },
  })
  return w
}

const box = (w: ReturnType<typeof show>, s: ZabbixSeverity) => w.find(`[data-test="severity-${s}"] input`)

describe('SeverityChips', () => {
  it('shows the six worst first, the chosen ones marked', () => {
    const w = show(['High', 'Disaster'])
    expect(w.findAll('[data-test^="severity-"]').map((c) => c.attributes('data-test'))).toEqual([
      'severity-Disaster',
      'severity-High',
      'severity-Average',
      'severity-Warning',
      'severity-Information',
      'severity-NotClassified',
    ])
    expect(w.findAll('[data-chosen="true"]').map((c) => c.attributes('data-test'))).toEqual([
      'severity-Disaster',
      'severity-High',
    ])
  })

  it('keeps the model worst first when chips are toggled', async () => {
    const w = show(['Warning'])
    await box(w, 'Disaster').setValue(true)
    await box(w, 'Average').setValue(true)
    expect(w.props('modelValue')).toEqual(['Disaster', 'Average', 'Warning'])
    await box(w, 'Average').setValue(false)
    expect(w.props('modelValue')).toEqual(['Disaster', 'Warning'])
  })

  it("disables the last chosen chip, so that the set can't become empty", async () => {
    const w = show(['Disaster', 'High'])
    expect(box(w, 'Disaster').attributes('disabled')).toBeUndefined()
    await box(w, 'High').setValue(false)
    expect(w.props('modelValue')).toEqual(['Disaster'])
    expect(box(w, 'Disaster').attributes('disabled')).toBeDefined()
    expect(w.find('[data-test="severity-Disaster"]').attributes('title')).toBe('At least one severity')
  })
})
