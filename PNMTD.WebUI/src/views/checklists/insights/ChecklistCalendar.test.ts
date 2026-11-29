import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { checklistInsightsApi } from '@/api/checklistInsights'
import ChecklistCalendar from './ChecklistCalendar.vue'
import { mountInsights } from './mountInsights'
import { calendar } from './testData'

afterEach(() => vi.restoreAllMocks())

/** docs/checklists-plan.md §8.2: a month per row, a line per assignment, a square per occurrence linking to its run. */
describe('ChecklistCalendar', () => {
  it('draws each occurrence in its tone with its glyph, the runs when needed as dots, each a link to its run', async () => {
    const read = vi.spyOn(checklistInsightsApi, 'calendar').mockResolvedValue(calendar)
    const w = mountInsights(ChecklistCalendar, { props: { checklistId: 'c1' } })
    await flushPromises()
    expect(read).toHaveBeenCalledWith('c1', {})
    expect(w.findAll('caption').map((c) => c.text())).toEqual(['February 2026', 'March 2026'])
    const march = w.find('[data-month="2026-03"]')
    expect(march.findAll('tbody th').map((t) => t.text())).toEqual(['Morning', 'Evening', 'When needed'])
    const morning = march.find('[data-row="Morning"]')
    const marks = morning.findAll('[data-test="calendar-run"]')
    expect(marks.map((m) => [m.attributes('data-tone'), m.text()])).toEqual([
      ['Missed', '✕'],
      ['Attention', '!'],
    ])
    expect(marks[1]!.attributes('aria-label')).toMatch(/^Morning, Tue, 3 Mar 2026: done with problems, 2 problems/)
    expect(marks[1]!.attributes('href')).toBe('/operations/checklists/runs/run-2026-03-03-Attention')
    const dot = march.find('[data-row="When needed"] [data-test="calendar-run"]')
    expect(dot.classes()).toContain('dot')
    expect(dot.attributes('href')).toBe('/operations/checklists/runs/r-needed')
    expect(march.find('[data-row="Evening"] [data-tone="Open"]').exists()).toBe(true)
    expect(w.find('[data-test="calendar-summary"]').text()).toBe(
      '5 runs: 2 done, 1 late or with problems, 1 missed, 1 open or waiting',
    )
    expect(w.findAll('.legend .key').map((k) => k.text())).toEqual([
      '✓ Done',
      '! Late or with problems',
      '✕ Missed',
      '– Skipped',
      'Open or waiting',
      'When needed',
    ])
  })

  it('goes three months earlier; nothing later than today', async () => {
    const read = vi.spyOn(checklistInsightsApi, 'calendar').mockResolvedValue(calendar)
    const w = mountInsights(ChecklistCalendar, { props: { checklistId: 'c1' } })
    await flushPromises()
    expect(w.find('[data-test="calendar-later"]').attributes('disabled')).toBeDefined()
    await w.find('[data-test="calendar-earlier"]').trigger('click')
    await flushPromises()
    expect(read).toHaveBeenLastCalledWith('c1', { from: '2025-10-01', to: '2025-12-31' })
  })

  it('says so when there is nothing', async () => {
    vi.spyOn(checklistInsightsApi, 'calendar').mockResolvedValue({ ...calendar, rows: [] })
    const w = mountInsights(ChecklistCalendar, { props: { checklistId: 'c1' } })
    await flushPromises()
    expect(w.text()).toContain('Nothing to show yet')
  })
})
