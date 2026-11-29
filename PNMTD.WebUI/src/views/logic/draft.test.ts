import { describe, expect, it } from 'vitest'
import { reactive, readonly } from 'vue'
import { ApiError } from '@/api/client'
import type { LogicDefinition, LogicDetail } from '@/api/logic'
import {
  codesValid,
  draftProblems,
  moveTo,
  newAction,
  newCondition,
  newDraft,
  snapshot,
  step,
  toDefinition,
  toDraft,
  toRequest,
  withoutBlanks,
} from './draft'
import { cycleText, mapSaveError, parsePath, restOf } from './errors'

/**
 * docs/logic-plan.md §8.2: the editor's draft. A deep copy of the query's data (which is deeply readonly: an edit that reached it would
 * vanish); back to the API with each kind's fields and the mode's; the server's refusals at their fields.
 */

/** U1 as §12 writes it, every field the API sends. */
const u1: LogicDefinition = {
  v: 1,
  trigger: {
    scope: { sensorIds: ['ups'], hostIds: [], everything: false, importanceAtLeast: null, excludeSensorIds: [] },
    codes: '471',
    codeKind: 'NotOk',
    change: 'Starts',
    message: null,
    notified: 'Any',
  },
  conditions: [],
  waitMinutes: null,
  cooldownMinutes: 0,
  duringRollouts: false,
  actions: [
    {
      kind: 'BoardMessage',
      title: null,
      text: null,
      boardIds: ['wall'],
      allBoards: false,
      boardKind: 'Alert',
      seconds: 3600,
      withdrawWhenOver: true,
    },
    {
      kind: 'Pushover',
      title: null,
      text: null,
      who: {
        kind: 'DayResponsible',
        id: null,
        fallbacks: true,
        hours: 'Always',
        standInUserId: null,
        standInGroupId: null,
        ifNobody: 'Warn',
      },
      priority: 'High',
      escalateEveryMinutes: null,
    },
  ],
  endActions: [
    {
      kind: 'Pushover',
      title: 'Resolved: {sensor}',
      text: '{sensor} is {state} again (since {since}).',
      who: { kind: 'Same' },
      priority: 'ByImportance',
      escalateEveryMinutes: null,
    },
  ],
}

const detail = (definition: LogicDefinition): LogicDetail => ({
  id: 'l1',
  name: 'UPS on battery',
  description: 'The cellar',
  enabled: true,
  position: 0,
  mode: 'WhileItLasts',
  definition,
  names: [],
  openNow: 0,
  lastRun: null,
  runs24h: 0,
  problems: [],
  createdAt: '2026-11-29T10:00:00Z',
  createdByName: 'Anna',
  updatedAt: '2026-11-29T10:00:00Z',
  updatedByName: 'Anna',
  reactsTo: [],
  reactedBy: [],
})

describe("the editor's draft", () => {
  it('round-trips U1: the request has what the server sent', () => {
    const draft = toDraft(detail(u1))
    expect(toRequest(draft, '2026-11-29T10:00:00Z')).toEqual({
      name: 'UPS on battery',
      description: 'The cellar',
      enabled: true,
      mode: 'WhileItLasts',
      definition: u1,
      updatedAt: '2026-11-29T10:00:00Z',
    })
  })

  it("shares no object or array with the query's data, which stays as it was", () => {
    // As Vue Query hands it out: reactive and readonly, deep.
    const source = readonly(reactive(detail(JSON.parse(JSON.stringify(u1)) as LogicDefinition)))
    const draft = toDraft(source as LogicDetail)
    draft.trigger.scope.sensorIds.push('other')
    draft.actions[0]!.boardIds.push('lobby')
    draft.actions[1]!.who.fallbacks = false
    draft.actions.push(newAction('Acknowledge'))
    draft.endActions[0]!.title = 'Over'
    expect(source.definition.trigger!.scope!.sensorIds).toEqual(['ups'])
    expect(source.definition.actions![0]!.boardIds).toEqual(['wall'])
    expect(source.definition.actions![1]!.who!.fallbacks).toBe(true)
    expect(source.definition.actions).toHaveLength(2)
    expect(source.definition.endActions![0]!.title).toBe('Resolved: {sensor}')
    // The edits are in the draft, and so in what is saved.
    const sent = toDefinition(draft)
    expect(sent.trigger!.scope!.sensorIds).toEqual(['ups', 'other'])
    expect(sent.actions![0]!.boardIds).toEqual(['wall', 'lobby'])
    expect(sent.actions![1]!.who!.fallbacks).toBe(false)
    expect(sent.actions![2]).toEqual({ kind: 'Acknowledge', text: null })
    expect(sent.endActions![0]!.title).toBe('Over')
  })

  it('fills what an older or a template definition leaves out with the defaults', () => {
    const draft = toDraft({
      mode: 'EachTime',
      definition: { trigger: { codes: '975' }, actions: [{ kind: 'Pushover' }] },
    })
    expect(draft.trigger.codeKind).toBe('NotOk')
    expect(draft.trigger.change).toBe('Starts')
    expect(draft.trigger.scope).toEqual({
      sensorIds: [],
      hostIds: [],
      everything: false,
      importanceAtLeast: null,
      excludeSensorIds: [],
    })
    expect(draft.actions[0]!.who).toEqual({
      kind: 'DayResponsible',
      id: null,
      fallbacks: true,
      hours: 'Always',
      standInUserId: null,
      standInGroupId: null,
      ifNobody: 'Warn',
    })
    expect(draft.name).toBe('')
  })

  it("leaves a template's blanks empty for the pickers", () => {
    const empty = '00000000-0000-0000-0000-000000000000'
    const draft = toDraft({
      mode: 'WhileItLasts',
      definition: withoutBlanks({
        trigger: { scope: { sensorIds: [empty], hostIds: ['h1', empty] }, codes: '471' },
        conditions: [{ kind: 'Sensor', sensorId: empty }],
        actions: [
          { kind: 'BoardMessage', boardIds: [empty] },
          { kind: 'Pushover', who: { kind: 'Responsibility', id: empty } },
        ],
      }),
    })
    expect(draft.trigger.scope.sensorIds).toEqual([])
    expect(draft.trigger.scope.hostIds).toEqual(['h1'])
    expect(draft.conditions[0]!.sensorId).toBeNull()
    expect(draft.actions[0]!.boardIds).toEqual([])
    expect(draft.actions[1]!.who).toMatchObject({ kind: 'Responsibility', id: null })
    expect(draft.trigger.codes).toBe('471')
  })

  it("sends each kind's fields only", () => {
    const d = newDraft()
    const kinds = [
      'BoardMessage',
      'LoungeMessage',
      'Pushover',
      'Email',
      'Address',
      'SensorEvent',
      'Acknowledge',
      'ChecklistRun',
      'RedmineTicket',
    ] as const
    d.actions = kinds.map((k) => newAction(k))
    const keys = toDefinition(d).actions!.map((a) => Object.keys(a).sort())
    expect(keys).toEqual([
      ['allBoards', 'boardIds', 'boardKind', 'kind', 'seconds', 'text', 'title', 'withdrawWhenOver'],
      ['boardKind', 'forVoices', 'kind', 'text', 'title'],
      ['escalateEveryMinutes', 'kind', 'priority', 'text', 'title', 'who'],
      ['escalateEveryMinutes', 'kind', 'text', 'title', 'who'],
      ['address', 'kind', 'text', 'title'],
      ['code', 'kind', 'passThrough', 'sensorId', 'text'],
      ['kind', 'text'],
      ['checklistId', 'dueMinutes', 'kind', 'who'],
      ['kind', 'projectId', 'text', 'title', 'trackerId'],
    ])
  })

  it('sends the conditions with their kind’s fields', () => {
    const d = newDraft()
    const window = {
      ...newCondition('Time'),
      when: 'Window' as const,
      weekdays: ['Monday' as const],
      from: '08:00',
      to: '',
    }
    d.conditions = [
      newCondition('Time'),
      window,
      newCondition('Sensor'),
      newCondition('HowOften'),
      newCondition('HowMany'),
    ]
    d.conditions[2]!.sensorId = 's1'
    expect(toDefinition(d).conditions).toEqual([
      { kind: 'Time', when: 'WorkingHours' },
      { kind: 'Time', when: 'Window', weekdays: ['Monday'], from: '08:00', to: null },
      { kind: 'Sensor', sensorId: 's1', state: 'Ok', is: true },
      { kind: 'HowOften', count: 3, withinMinutes: 1440, perSensor: true },
      { kind: 'HowMany', atLeast: 2, state: 'NotOk' },
    ])
  })

  it('sends what the mode has: the wait, escalation and end actions while it lasts, the cooldown each time', () => {
    const d = toDraft(detail(u1))
    d.waitMinutes = 5
    d.cooldownMinutes = 30
    d.actions[1]!.escalateEveryMinutes = 15
    const lasting = toDefinition(d)
    expect([lasting.waitMinutes, lasting.cooldownMinutes, lasting.endActions!.length]).toEqual([5, 0, 1])
    expect(lasting.actions![1]!.escalateEveryMinutes).toBe(15)
    expect(lasting.actions![0]!.withdrawWhenOver).toBe(true)

    d.mode = 'EachTime'
    const each = toDefinition(d)
    expect([each.waitMinutes, each.cooldownMinutes, each.endActions]).toEqual([null, 30, []])
    expect(each.actions![1]!.escalateEveryMinutes).toBeNull()
    expect(each.actions![0]!.withdrawWhenOver).toBe(false)

    // The draft keeps them: back to while it lasts, nothing was lost.
    d.mode = 'WhileItLasts'
    expect(toDefinition(d)).toEqual(lasting)
  })

  it('sends empty texts as null (the defaults), all boards without ids, a stand-in only with fallbacks', () => {
    const d = newDraft()
    const box = newAction('BoardMessage')
    box.title = '   '
    box.boardIds = ['wall']
    box.allBoards = true
    const push = newAction('Pushover')
    push.who = { ...push.who, kind: 'Person', id: 'anna', fallbacks: false, standInUserId: 'ben' }
    const day = newAction('Email')
    day.who = { ...day.who, id: 'left-over', standInGroupId: 'it' }
    d.actions = [box, push, day]
    const [b, p, e] = toDefinition(d).actions!
    expect([b!.title, b!.boardIds, b!.allBoards]).toEqual([null, [], true])
    expect(p!.who).toEqual({
      kind: 'Person',
      id: 'anna',
      fallbacks: false,
      hours: 'Always',
      standInUserId: null,
      standInGroupId: null,
      ifNobody: 'Warn',
    })
    expect([e!.who!.id, e!.who!.standInGroupId]).toEqual([null, 'it'])
  })

  it('sends a message filter only with a text, and the importance only with everything', () => {
    const d = newDraft()
    d.trigger.messageMode = 'Contains'
    expect(toDefinition(d).trigger!.message).toBeNull()
    d.trigger.messageText = 'approved'
    expect(toDefinition(d).trigger!.message).toEqual({ mode: 'Contains', text: 'approved' })
    d.trigger.messageMode = 'Any'
    expect(toDefinition(d).trigger!.message).toBeNull()
    d.trigger.scope.importanceAtLeast = 'High'
    expect(toDefinition(d).trigger!.scope!.importanceAtLeast).toBeNull()
    d.trigger.scope.everything = true
    expect(toDefinition(d).trigger!.scope!.importanceAtLeast).toBe('High')
  })

  it("makes an end action's people the same ones", () => {
    expect(newAction('Pushover', true).who.kind).toBe('Same')
    expect(newAction('Pushover').who.kind).toBe('DayResponsible')
    expect(newAction('SensorEvent', true).code).toBe(200)
    expect(toDefinition({ ...newDraft(), endActions: [newAction('Email', true)] }).endActions![0]!.who).toEqual({
      kind: 'Same',
    })
  })

  it('says what the browser can tell before saving', () => {
    expect(draftProblems(newDraft())).toEqual([
      'A name is needed.',
      'When: choose sensors, hosts or everything.',
      'Then: add an action.',
    ])
    const d = toDraft(detail(u1))
    expect(draftProblems(d)).toEqual([])
    d.trigger.codes = '471, abc'
    expect(draftProblems(d)).toEqual(['When: codes are numbers or ranges, "471, 473-479".'])
    expect(codesValid('471, 473-479')).toBe(true)
    expect(codesValid('471,473 - 479,')).toBe(true)
    expect(codesValid('47')).toBe(false)
  })

  it('tells a change by the snapshot, the uids aside', () => {
    const a = toDraft(detail(u1))
    const b = toDraft(detail(u1))
    expect(a.actions[0]!.uid).not.toBe(b.actions[0]!.uid)
    expect(snapshot(a)).toBe(snapshot(b))
    b.actions[0]!.title = 'Power'
    expect(snapshot(a)).not.toBe(snapshot(b))
  })

  it('moves actions by a step and by dropping', () => {
    const list = ['a', 'b', 'c'].map((uid) => ({ uid }))
    expect(step(list, 'b', -1).map((x) => x.uid)).toEqual(['b', 'a', 'c'])
    expect(step(list, 'a', -1)).toBe(list)
    expect(moveTo(list, 'a', 3).map((x) => x.uid)).toEqual(['b', 'c', 'a'])
    expect(moveTo(list, 'c', 0).map((x) => x.uid)).toEqual(['c', 'a', 'b'])
  })
})

describe("the server's refusals", () => {
  const draft = () => {
    const d = toDraft(detail(u1))
    d.conditions = [newCondition('Sensor')]
    return d
  }

  it('reads the paths, prefixes and case aside', () => {
    expect(parsePath('definition.actions[1].who.id')).toEqual({ head: 'actions', index: 1, rest: 'who.id' })
    expect(parsePath('Definition.Actions[0].BoardIds[2]')).toEqual({ head: 'actions', index: 0, rest: 'boardIds' })
    expect(parsePath('name')).toEqual({ head: 'name', index: null, rest: '' })
    expect(parsePath('definition.trigger.scope.sensorIds')).toEqual({
      head: 'trigger',
      index: null,
      rest: 'scope.sensorIds',
    })
    expect(parsePath('request.definition.waitMinutes')).toEqual({ head: 'waitMinutes', index: null, rest: '' })
  })

  it('puts 400 field errors on their cards and fields, by uid', () => {
    const d = draft()
    const e = new ApiError(400, {
      code: 'validation_failed',
      detail: 'One or more fields are invalid.',
      errors: {
        name: ['A name is needed.'],
        'definition.trigger.scope': ['Choose sensors.'],
        'definition.trigger.codes': ['Not a code: 47.'],
        'definition.conditions[0].sensorId': ['Not a sensor.'],
        'definition.actions[0].title': ['Unknown placeholder {sensr}.'],
        'definition.actions[1].who.id': ['Not a person.'],
        'definition.actions[1]': ['Pushover needs a key.'],
        'definition.endActions[0].text': ['Too long.'],
        'definition.waitMinutes': ['1 to 240.'],
        'definition.actions[7].title': ['Nowhere.'],
        'something.else': ['Elsewhere.'],
      },
    })
    const errors = mapSaveError(e, d)!
    expect(errors.name).toBe('A name is needed.')
    expect(errors.trigger).toEqual({ scope: 'Choose sensors.', codes: 'Not a code: 47.' })
    expect(errors.conditions[d.conditions[0]!.uid]).toEqual({ sensorId: 'Not a sensor.' })
    expect(errors.actions[d.actions[0]!.uid]).toEqual({ title: 'Unknown placeholder {sensr}.' })
    expect(errors.actions[d.actions[1]!.uid]).toEqual({ 'who.id': 'Not a person.', '': 'Pushover needs a key.' })
    expect(errors.endActions[d.endActions[0]!.uid]).toEqual({ text: 'Too long.' })
    expect(errors.limits).toEqual({ waitMinutes: '1 to 240.' })
    expect(errors.general).toEqual(['Nowhere.', 'Elsewhere.'])
    expect(restOf(errors.actions[d.actions[1]!.uid], ['who.id'])).toEqual(['Pushover needs a key.'])
  })

  it('reads 409 logic_cycle as its circle, duplicate_name at the name, edit_conflict with who', () => {
    const d = draft()
    const cycle = mapSaveError(
      new ApiError(409, {
        code: 'logic_cycle',
        detail: 'Would loop.',
        cycle: ['Internet combined', 'Internet down', 'Internet combined'],
      }),
      d,
    )!
    expect(cycleText(cycle.cycle!)).toBe('Would loop: Internet combined → Internet down → Internet combined')
    const named = mapSaveError(
      new ApiError(409, {
        code: 'logic_cycle',
        detail: 'Would loop.',
        logics: [
          { id: 'a', name: 'A' },
          { id: 'b', name: 'B' },
        ],
      }),
      d,
    )!
    expect(named.cycle).toEqual(['A', 'B'])
    const bare = mapSaveError(new ApiError(409, { code: 'logic_cycle', detail: 'Would loop: A → A' }), d)!
    expect([bare.cycle, bare.general]).toEqual([null, ['Would loop: A → A']])

    expect(mapSaveError(new ApiError(409, { code: 'duplicate_name', detail: 'Taken.' }), d)!.name).toBe('Taken.')
    expect(
      mapSaveError(
        new ApiError(409, { code: 'edit_conflict', detail: 'Changed.', by: 'Ben', at: '2026-11-29T11:00:00Z' }),
        d,
      )!.conflict,
    ).toEqual({ by: 'Ben', at: '2026-11-29T11:00:00Z' })
  })

  it('reads 403 action_right as the right, on the action when the body says which', () => {
    const d = draft()
    const right = mapSaveError(
      new ApiError(403, { code: 'action_right', detail: 'Board message needs Boards: Message.', index: 0 }),
      d,
    )!
    expect(right.right).toBe('Board message needs Boards: Message.')
    expect(right.actions[d.actions[0]!.uid]).toEqual({ '': 'Board message needs Boards: Message.' })
    const end = mapSaveError(
      new ApiError(403, { code: 'action_right', detail: 'Lounge: Use.', index: 0, end: true }),
      d,
    )!
    expect(end.endActions[d.endActions[0]!.uid]).toEqual({ '': 'Lounge: Use.' })
  })

  it('leaves anything else to the toast', () => {
    expect(mapSaveError(new ApiError(500, { code: 'internal_error' }), draft())).toBeNull()
    expect(mapSaveError(new Error('offline'), draft())).toBeNull()
    expect(mapSaveError(new ApiError(400, { code: 'validation_failed', detail: 'Bad.' }), draft())!.general).toEqual([
      'Bad.',
    ])
  })
})
