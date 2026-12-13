import { describe, expect, it } from 'vitest'
import { columnWidth, planColumns, tableWidth } from './planColumns'

describe('the plan’s columns (docs/more-features-2-plan.md §4)', () => {
  it('lists the fixed columns, then a count per column and a column per person', () => {
    const keys = planColumns(['c1'], ['p1', 'p2']).map((c) => c.key)
    expect(keys).toEqual([
      'day',
      'date',
      'responsible',
      'fallback',
      'comment',
      'notes',
      'count:c1',
      'person:p1',
      'person:p2',
    ])
  })

  it('makes the table exactly as wide as its columns, dragged widths included', () => {
    const columns = planColumns([], ['p1'])
    expect(tableWidth(columns, () => undefined)).toBe(
      'calc(2.6rem + 7.6rem + 5.6rem + 5.6rem + 12rem + 12rem + 4.2rem)',
    )
    const dragged = (key: string) => ({ comment: '300px', 'person:p1': '60px' })[key]
    expect(tableWidth(columns, dragged)).toBe('calc(2.6rem + 7.6rem + 5.6rem + 5.6rem + 300px + 12rem + 60px)')
    expect(columnWidth(columns[4]!, dragged)).toBe('300px')
  })
})
