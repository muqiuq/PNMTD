import { describe, expect, it } from 'vitest'
import type { Checklist, ChecklistRunItem } from '@/api/checklists'
import {
  blocking,
  draftProblems,
  hasTaskList,
  itemRequest,
  moveItem,
  moveSection,
  newItem,
  newSection,
  outOfRange,
  parseNumber,
  rangeText,
  stateSeverity,
  stateText,
  stepItem,
  stepSection,
  toDraft,
  toRequest,
} from './checklists'

const runItem = (over: Partial<ChecklistRunItem> = {}): ChecklistRunItem => ({
  key: 'i1',
  text: 'Temperature',
  help: null,
  helpPage: null,
  kind: 'Value',
  required: true,
  notApplicableAllowed: true,
  unit: '°C',
  min: 18,
  max: 26,
  photo: 'None',
  entry: null,
  lastValue: null,
  ...over,
})

describe('checklists (docs/checklists-plan.md §5.2)', () => {
  it('reads numbers with a point or a comma, and only numbers', () => {
    expect(parseNumber('21,5')).toBe(21.5)
    expect(parseNumber(' -3 ')).toBe(-3)
    expect(parseNumber('.5')).toBe(0.5)
    expect(parseNumber('warm')).toBeNull()
    expect(parseNumber('1e3')).toBeNull()
    expect(parseNumber('')).toBeNull()
  })

  it('says a range and finds a value outside it, both ends inclusive', () => {
    expect(rangeText({ min: 18, max: 26, unit: '°C' })).toBe('18–26 °C')
    expect(rangeText({ min: 18, max: null, unit: null })).toBe('at least 18')
    expect(rangeText({ min: null, max: 26, unit: '%' })).toBe('at most 26 %')
    expect(rangeText({ min: null, max: null, unit: null })).toBe('')
    const item = runItem()
    expect(outOfRange(item, '26')).toBe(false)
    expect(outOfRange(item, '18')).toBe(false)
    expect(outOfRange(item, '26.1')).toBe(true)
    expect(outOfRange(item, '17,9')).toBe(true)
    expect(outOfRange(item, 'n/a')).toBe(false)
    expect(outOfRange({ ...item, kind: 'Text' }, '99')).toBe(false)
  })

  it('sends a value without an outcome of its own, unless not applicable or a problem by hand', () => {
    const item = runItem()
    expect(itemRequest(item, { value: '29' })).toEqual({ outcome: null, value: '29', comment: null })
    expect(itemRequest(item, { outcome: 'NotApplicable', comment: ' Sensor away ' })).toEqual({
      outcome: 'NotApplicable',
      value: null,
      comment: 'Sensor away',
    })
    expect(itemRequest(item, { outcome: 'Problem', value: null, comment: 'Thermometer broken' })).toEqual({
      outcome: 'Problem',
      value: null,
      comment: 'Thermometer broken',
    })
    // The comment alone keeps what the item had.
    const filled = runItem({
      entry: {
        outcome: 'Done',
        value: '21',
        comment: null,
        outOfRange: false,
        byUserId: null,
        byName: 'Anna',
        at: '',
        photo: null,
      },
    })
    expect(itemRequest(filled, { comment: 'Fine' })).toEqual({ outcome: null, value: '21', comment: 'Fine' })
    const check = runItem({ kind: 'Check', unit: null, min: null, max: null })
    expect(itemRequest(check, { outcome: 'Done', value: 'ignored' })).toEqual({
      outcome: 'Done',
      value: null,
      comment: null,
    })
  })

  it('lists what blocks completing', () => {
    expect(
      blocking({ filled: 3, total: 5, requiredOpen: 0, problems: 1, problemsWithoutNote: 0, photosMissing: 0 }),
    ).toEqual([])
    expect(
      blocking({ filled: 1, total: 5, requiredOpen: 2, problems: 1, problemsWithoutNote: 1, photosMissing: 1 }),
    ).toEqual(['2 required items still open', '1 problem needs a note', '1 required photo missing'])
  })

  it('names states, with completed late', () => {
    expect(stateText('DoneWithProblems')).toBe('Done with problems')
    expect(stateText('Done', true)).toBe('Done · late')
    expect(stateText('Missed', true)).toBe('Missed')
    expect(stateSeverity('Done')).toBe('success')
    expect(stateSeverity('Done', true)).toBe('warn')
    expect(stateSeverity('Missed')).toBe('danger')
    expect(stateSeverity('Skipped')).toBe('secondary')
  })

  it('finds a task list in a page', () => {
    expect(hasTaskList('Intro\n\n- [ ] One\n- [x] Two')).toBe(true)
    expect(hasTaskList('  * [X] Nested')).toBe(true)
    expect(hasTaskList('- a plain list\n- [a link](x)')).toBe(false)
  })
})

describe("the editor's draft (§4.3)", () => {
  const checklist = {
    sections: [
      {
        key: 's1',
        title: 'Monitoring',
        help: null,
        items: [
          {
            key: 'i1',
            text: 'Dashboard green',
            help: null,
            helpPage: { id: 'p', number: 12, title: 'Dashboard', exists: true, archived: false },
            kind: 'Check',
            required: true,
            notApplicableAllowed: false,
            unit: null,
            min: null,
            max: null,
            photo: 'None',
          },
          {
            key: 'i2',
            text: 'Temperature',
            help: 'The display by the door',
            helpPage: null,
            kind: 'Value',
            required: false,
            notApplicableAllowed: true,
            unit: '°C',
            min: 18,
            max: 26,
            photo: 'Optional',
          },
        ],
      },
    ],
  } as unknown as Pick<Checklist, 'sections'>

  it('copies the checklist and sends it back as it was', () => {
    const draft = toDraft(checklist)
    draft[0]!.items[0]!.helpPage!.title = 'changed'
    expect(checklist.sections[0]!.items[0]!.helpPage!.title).toBe('Dashboard')
    expect(toRequest(toDraft(checklist))).toEqual([
      {
        key: 's1',
        title: 'Monitoring',
        help: null,
        items: [
          {
            key: 'i1',
            text: 'Dashboard green',
            help: null,
            helpPageId: 'p',
            kind: 'Check',
            required: true,
            notApplicableAllowed: false,
            unit: null,
            min: null,
            max: null,
            photo: 'None',
          },
          {
            key: 'i2',
            text: 'Temperature',
            help: 'The display by the door',
            helpPageId: null,
            kind: 'Value',
            required: false,
            notApplicableAllowed: true,
            unit: '°C',
            min: 18,
            max: 26,
            photo: 'Optional',
          },
        ],
      },
    ])
  })

  it('leaves out empty items and a Check item’s unit and range', () => {
    const s = newSection('Room')
    s.items = [{ ...newItem('Door locked'), unit: 'x', min: '1' }, newItem('  ')]
    expect(toRequest([s])[0]!.items).toEqual([
      expect.objectContaining({ key: null, text: 'Door locked', unit: null, min: null }),
    ])
  })

  it('moves items within and across sections, and sections', () => {
    const a = newSection('A')
    a.items = [newItem('a1'), newItem('a2'), newItem('a3')]
    const b = newSection('B')
    b.items = [newItem('b1')]
    const texts = (sections: (typeof a)[]) => sections.map((s) => s.items.map((i) => i.text))
    const a1 = a.items[0]!.uid
    // Dropped below itself in its own section: one place down.
    expect(texts(moveItem([a, b], a1, 0, 2))).toEqual([['a2', 'a1', 'a3'], ['b1']])
    expect(texts(moveItem([a, b], a1, 1, 0))).toEqual([
      ['a2', 'a3'],
      ['a1', 'b1'],
    ])
    // Over a section's edge with the arrows.
    const a3 = a.items[2]!.uid
    expect(texts(stepItem([a, b], a3, 1))).toEqual([
      ['a1', 'a2'],
      ['a3', 'b1'],
    ])
    expect(texts(stepItem([a, b], b.items[0]!.uid, -1))).toEqual([['a1', 'a2', 'a3', 'b1'], []])
    expect(texts(stepItem([a, b], a1, -1))).toEqual(texts([a, b]))
    expect(stepSection([a, b], b.uid, -1).map((s) => s.title)).toEqual(['B', 'A'])
    expect(moveSection([a, b], a.uid, 2).map((s) => s.title)).toEqual(['B', 'A'])
    // The originals stay as they were.
    expect(texts([a, b])).toEqual([['a1', 'a2', 'a3'], ['b1']])
  })

  it('finds what the server would refuse', () => {
    const s = newSection('')
    s.items = [{ ...newItem('T'), kind: 'Value', min: '30', max: '20' }, { ...newItem('x'.repeat(201)) }]
    const problems = draftProblems([s])
    expect(problems[s.uid]).toBe('A title.')
    expect(problems[s.items[0]!.uid]).toBe('The maximum is at least the minimum.')
    expect(problems[s.items[1]!.uid]).toBe('At most 200 characters.')
    expect(draftProblems(Array.from({ length: 31 }, () => newSection('S'))).sections).toBe('At most 30 sections.')
  })
})
