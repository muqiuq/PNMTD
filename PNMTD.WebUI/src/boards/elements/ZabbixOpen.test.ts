import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import { motionKey } from '../inject'
import { newElement } from '../layout'
import { boardTime } from '../time'
import type { BoardElementSettings, BoardElementData, BoardProblem } from '../types'
import ZabbixOpen from './ZabbixOpen.vue'

/** docs/zabbix-open-problems-plan.md §4.4, §5: the server's order, Disaster filled and blinking by the wall clock, the empty line. */
const time = boardTime('Europe/Zurich', { dateLanguage: 'English' })
const now = Date.parse('2026-03-03T12:00:00Z')

function problem(more: Partial<BoardProblem>): BoardProblem {
  return {
    eventId: String(Math.floor(Math.random() * 1e9)),
    severity: 'High',
    host: 'core-sw-01',
    name: 'Switch unreachable',
    started: '2026-03-03T10:00:00Z',
    resolved: null,
    resolvedFrom: null,
    acknowledged: false,
    ...more,
  }
}

function show(problems: BoardProblem[], settings: Partial<BoardElementSettings> = {}, motion = true) {
  const element = newElement('ZabbixOpen')
  element.settings = { ...element.settings, ...settings }
  const data: BoardElementData = { id: element.id, type: 'ZabbixOpen', state: 'Ok', more: 0, problems }
  return mount(ZabbixOpen, {
    props: { element, data, fit: false, time, now },
    global: { provide: { [motionKey as symbol]: ref(motion) } },
  })
}

describe('Open Zabbix problems', () => {
  beforeEach(() => {
    vi.useFakeTimers()
    vi.setSystemTime(Date.parse('2026-03-03T12:00:00.200Z'))
  })
  afterEach(() => vi.useRealTimers())

  it("draws the rows in the server's order, with the severity, host, name, ack and since", () => {
    const w = show([
      problem({ eventId: '1', severity: 'Disaster', host: 'db-01', name: 'PostgreSQL down' }),
      problem({ eventId: '2', severity: 'High', acknowledged: true }),
      problem({ eventId: '3', severity: 'Average', host: 'web-03' }),
    ])
    const rows = w.findAll('li.board-open-row')
    expect(rows.map((r) => r.attributes('data-sev'))).toEqual(['Disaster', 'High', 'Average'])
    expect(rows[0]!.text()).toContain('db-01')
    expect(rows[0]!.text()).toContain('PostgreSQL down')
    expect(rows[0]!.text()).toContain('since')
    expect(rows[0]!.find('.board-open-ack').exists()).toBe(false)
    expect(rows[1]!.find('.board-open-ack').text()).toBe('✓ ack')
  })

  it('blinks Disaster rows only, on in even seconds and off in odd ones', async () => {
    const w = show([problem({ eventId: '1', severity: 'Disaster' }), problem({ eventId: '2', severity: 'High' })])
    const disaster = () => w.find('li[data-sev="Disaster"]')
    expect(disaster().attributes('data-blink')).toBe('on')
    expect(w.find('li[data-sev="High"]').attributes('data-blink')).toBeUndefined()
    vi.advanceTimersByTime(1000)
    await nextTick()
    expect(disaster().attributes('data-blink')).toBe('off')
    vi.advanceTimersByTime(1000)
    await nextTick()
    expect(disaster().attributes('data-blink')).toBe('on')
  })

  it('keeps a row that arrives later in step with the wall clock', async () => {
    const w = show([problem({ eventId: '1', severity: 'Disaster' })])
    vi.advanceTimersByTime(1000)
    await nextTick()
    await w.setProps({
      data: {
        ...w.props('data'),
        problems: [problem({ eventId: '1', severity: 'Disaster' }), problem({ eventId: '9', severity: 'Disaster' })],
      },
    })
    expect(w.findAll('li[data-sev="Disaster"]').map((r) => r.attributes('data-blink'))).toEqual(['off', 'off'])
  })

  it("doesn't blink with the element's Blink off, or without motion; the row stays Disaster", () => {
    for (const w of [
      show([problem({ severity: 'Disaster' })], { blink: false }),
      show([problem({ severity: 'Disaster' })], {}, false),
    ]) {
      const row = w.find('li[data-sev="Disaster"]')
      expect(row.exists()).toBe(true)
      expect(row.attributes('data-blink')).toBeUndefined()
    }
  })

  it('says no open problems, naming the severities when not all six are shown', () => {
    expect(
      show([], { severities: ['Disaster', 'High', 'Average', 'Warning', 'Information', 'NotClassified'] }).text(),
    ).toBe('✓ No open problems')
    expect(show([], { severities: ['Disaster', 'High'] }).text()).toBe('✓ No open Disaster or High problems')
    expect(show([], { severities: ['Disaster', 'Average', 'NotClassified'] }).text()).toBe(
      '✓ No open Disaster, Average or Not classified problems',
    )
    expect(show([], { severities: null }).text()).toBe('✓ No open Disaster, High, Average or Warning problems')
  })
})
