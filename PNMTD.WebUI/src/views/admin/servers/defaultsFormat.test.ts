import { describe, expect, it } from 'vitest'
import { applyRequest, panelOptions, previewSummary, sameRequest } from './defaultsFormat'

describe('applying the defaults (docs/fix-run1-plan.md §5.7)', () => {
  it('offers the OS updates panel on Linux only', () => {
    expect(panelOptions('Windows').map((p) => p.value)).toEqual(['Conditions', 'Logins'])
    expect(panelOptions('Linux').map((p) => p.value)).toEqual(['Conditions', 'Logins', 'OsUpdates'])
  })

  it('builds the request, or says what is missing', () => {
    const base = { panels: [], scope: 'All' as const, locationId: null, sensorIds: [] }
    expect(applyRequest('Windows', base)).toBe('Choose what to apply.')
    expect(applyRequest('Windows', { ...base, panels: ['OsUpdates'] })).toBe('Choose what to apply.')
    expect(applyRequest('Linux', { ...base, panels: ['Logins'], scope: 'Location' })).toBe('Choose a location.')
    expect(applyRequest('Linux', { ...base, panels: ['Logins'], scope: 'Selection' })).toBe(
      'Choose one or more servers.',
    )
    expect(
      applyRequest('Linux', {
        panels: ['Logins', 'Conditions'],
        scope: 'Selection',
        locationId: 'x',
        sensorIds: ['b', 'a'],
      }),
    ).toEqual({
      panels: ['Conditions', 'Logins'],
      scope: 'Selection',
      locationId: null,
      sensorIds: ['a', 'b'],
      confirmed: false,
    })
  })

  it('applies only what was previewed', () => {
    const a = applyRequest('Linux', { panels: ['Conditions'], scope: 'All', locationId: null, sensorIds: [] })
    const b = applyRequest('Linux', { panels: ['Conditions'], scope: 'All', locationId: null, sensorIds: ['ignored'] })
    const c = applyRequest('Linux', { panels: ['Logins'], scope: 'All', locationId: null, sensorIds: [] })
    expect(sameRequest(a, b)).toBe(true)
    expect(sameRequest(a, c)).toBe(false)
    expect(sameRequest(null, a)).toBe(false)
    expect(sameRequest('Choose what to apply.', 'Choose what to apply.')).toBe(false)
  })

  it('sums the preview up', () => {
    const change = { sensorId: 's', host: { id: 'h', name: 'h' }, name: 'n', changes: ['x'] }
    expect(previewSummary({ platform: 'Linux', servers: 12, changes: [change, change, change], applied: false })).toBe(
      '3 of 12 servers change.',
    )
    expect(previewSummary({ platform: 'Linux', servers: 1, changes: [], applied: false })).toBe(
      'None of the 1 server changes: they have these settings already.',
    )
  })
})
