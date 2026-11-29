import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { newElement } from '../layout'
import { typeNames } from '../names'
import { boardTime } from '../time'
import type { BoardChecklistRun, BoardElementData } from '../types'
import ChecklistsToday from './ChecklistsToday.vue'

/** docs/checklists-plan.md §8.4: today's runs with their state, who and when; never colour alone. */
const time = boardTime('Europe/Zurich', { dateLanguage: 'English' })

function run(more: Partial<BoardChecklistRun>): BoardChecklistRun {
  return {
    runId: crypto.randomUUID(),
    checklist: 'Daily check',
    assignment: 'Morning',
    state: 'Done',
    tone: 'Done',
    late: false,
    assignedTo: 'Anna Muster',
    completedBy: null,
    opensAt: '2026-03-03T07:00:00Z',
    dueAt: '2026-03-03T08:00:00Z',
    completedAt: null,
    problems: 0,
    ...more,
  }
}

function show(runs: BoardChecklistRun[], closed = false) {
  const element = newElement('ChecklistsToday')
  const data: BoardElementData = {
    id: element.id,
    type: 'ChecklistsToday',
    state: 'Ok',
    more: 0,
    checklistsToday: { day: '2026-03-03', closed, runs },
  }
  return mount(ChecklistsToday, { props: { data, fit: false, time } })
}

describe('Checklists today', () => {
  it('shows each run with its mark, glyph, state and who', () => {
    const w = show([
      run({
        state: 'DoneWithProblems',
        tone: 'Attention',
        problems: 2,
        completedBy: 'Ben Keller',
        completedAt: '2026-03-03T07:40:00Z',
      }),
      run({ assignment: 'Evening', state: 'Waiting', tone: 'Open', opensAt: '2026-03-03T15:00:00Z' }),
      run({ checklist: 'UPS', assignment: null, state: 'Missed', tone: 'Missed' }),
    ])
    const rows = w.findAll('.board-fit-row')
    expect(rows.map((r) => r.find('.mark').attributes('data-tone'))).toEqual(['Attention', 'Open', 'Missed'])
    expect(rows.map((r) => r.find('.mark').text())).toEqual(['!', '', '✕'])
    expect(rows[0]!.text()).toContain('Daily check · Morning')
    expect(rows[0]!.find('.state').text()).toBe('2 problems · 08:40')
    expect(rows[0]!.find('.who').text()).toBe('Ben Keller')
    expect(rows[1]!.find('.state').text()).toBe('opens 16:00')
    expect(rows[1]!.find('.who').text()).toBe('Anna Muster')
    expect(rows[2]!.find('.state').text()).toBe('missed')
  })

  it('says when there is nothing today, and why on a closed day', () => {
    expect(show([]).text()).toBe('No checklists today.')
    expect(show([], true).text()).toBe('Closed today: no checklists.')
    expect(typeNames.ChecklistsToday).toBe('Checklists today')
  })
})
