import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { checklistInsightsApi } from '@/api/checklistInsights'
import ItemHistory from './ItemHistory.vue'
import ItemHistoryList from './ItemHistoryList.vue'
import { mountInsights } from './mountInsights'
import { backups, temperature } from './testData'

vi.stubGlobal(
  'ResizeObserver',
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
)

afterEach(() => vi.restoreAllMocks())

/** docs/checklists-plan.md §8.2: a Value item as a small line with its range, a Check or Text item as a row of outcomes. */
describe('ItemHistory', () => {
  it('draws a Value item as a line with its range, the value out of range marked, each run a stop', async () => {
    const w = mountInsights(ItemHistory, { props: { checklistId: 'c1', itemKey: 'i1', history: temperature } })
    await flushPromises()
    expect(w.find('.head .text').text()).toBe('Server room temperature')
    expect(w.text()).toContain('Expected 18 to 26 °C')
    expect(w.find('rect.band').exists()).toBe(true)
    expect(w.findAll('circle.marker')).toHaveLength(3)
    expect(w.findAll('circle.marker.out')).toHaveLength(1)
    const points = w.findAll('[data-test="history-point"]')
    expect(points).toHaveLength(4)
    expect(points[1]!.attributes('aria-label')).toContain('27 °C, out of range')
    await points[1]!.trigger('focus')
    expect(w.find('.tooltip').text()).toContain('the air conditioning is off')
  })

  it('shows a Check item as a row of outcomes linking to their runs, and the same as a table', async () => {
    const w = mountInsights(ItemHistory, { props: { checklistId: 'c1', itemKey: 'i2', history: backups } })
    await flushPromises()
    expect(w.text()).toContain('No longer asked')
    const outcomes = w.findAll('[data-test="history-outcome"]')
    expect(outcomes.map((o) => [o.attributes('data-outcome'), o.text()])).toEqual([
      ['Done', '✓'],
      ['Problem', '!'],
      ['NotApplicable', '–'],
      ['Missed', '✕'],
    ])
    expect(outcomes[1]!.attributes('href')).toBe('/operations/checklists/runs/b2')
    await w.find('[data-test="history-table-toggle"]').trigger('click')
    const rows = w.findAll('[data-test="history-table"] tbody tr').map((r) => r.findAll('td').map((d) => d.text()))
    expect(rows[1]).toEqual(['Tue, 3 Mar 2026', 'Morning', 'A problem', 'the NAS job failed', 'Anna Muster'])
  })

  it('reads its own history when the list gives none', async () => {
    const read = vi.spyOn(checklistInsightsApi, 'item').mockResolvedValue(temperature)
    const w = mountInsights(ItemHistory, { props: { checklistId: 'c1', itemKey: 'i1' } })
    await flushPromises()
    expect(read).toHaveBeenCalledWith('c1', 'i1', {})
    expect(w.findAll('[data-test="history-point"]')).toHaveLength(4)
  })
})

describe('ItemHistoryList', () => {
  it('lists every item under its section from one request', async () => {
    const read = vi
      .spyOn(checklistInsightsApi, 'items')
      .mockResolvedValue({ checklistId: 'c1', from: '2026-01-01', to: '2026-03-31', items: [temperature, backups] })
    const item = vi.spyOn(checklistInsightsApi, 'item')
    const w = mountInsights(ItemHistoryList, { props: { checklistId: 'c1' } })
    await flushPromises()
    expect(read).toHaveBeenCalledTimes(1)
    expect(item).not.toHaveBeenCalled()
    expect(w.findAll('h4.section').map((h) => h.text())).toEqual(['Server room'])
    expect(w.findAll('[data-test="item-history"]').map((i) => i.attributes('data-item'))).toEqual(['i1', 'i2'])
  })
})
