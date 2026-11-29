import { describe, expect, it } from 'vitest'
import type { LogicAction, LogicCondition, LogicDefinition, LogicMode, LogicRefName, LogicTrigger } from '@/api/logic'
import { sentence, sentenceMarkdown, sentenceText, type SentenceNames } from './sentence'

/** docs/logic-plan.md §8.1: the sentence of a logic, from its definition and the names; every part of §4. */

const ref = (kind: LogicRefName['kind'], id: string, name: string, exists = true): LogicRefName => ({
  kind,
  id,
  name,
  exists,
  detail: null,
})
const names: SentenceNames = {
  names: [
    ref('Sensor', 'ups', 'UPS cellar'),
    ref('Sensor', 'up-a', 'Uplink A'),
    ref('Sensor', 'up-b', 'Uplink B'),
    ref('Sensor', 'internet', 'Internet'),
    ref('Sensor', 'nas', 'Backup NAS'),
    ref('Sensor', 'gone', 'Old sensor', false),
    ref('Host', 'web1', 'Web 1'),
    ref('Host', 'web2', 'Web 2'),
    ref('Board', 'wall', 'Office wall'),
    ref('Board', 'lobby', 'Lobby'),
    ref('User', 'anna', 'Anna Muster'),
    ref('User', 'ben', 'Ben Keller'),
    ref('Group', 'it', 'IT group'),
    ref('Responsibility', 'net', 'Network'),
    ref('Checklist', 'power', 'Power outage'),
  ],
  projects: { 7: 'IT' },
}

const ups: LogicTrigger = { scope: { sensorIds: ['ups'] }, codes: '471', change: 'Starts' }
const def = (parts: Partial<LogicDefinition>): LogicDefinition => ({ v: 1, trigger: ups, actions: [], ...parts })
const md = (d: LogicDefinition, mode: LogicMode = 'WhileItLasts', n: SentenceNames = names) =>
  sentenceMarkdown(sentence(d, mode, n))
const board: LogicAction = { kind: 'BoardMessage', boardIds: ['wall'], boardKind: 'Alert', withdrawWhenOver: true }
const push: LogicAction = { kind: 'Pushover', who: { kind: 'DayResponsible', fallbacks: true } }
/** The sentence of one action, While it lasts unless said. */
const then = (a: LogicAction, mode: LogicMode = 'WhileItLasts') =>
  md(def({ actions: [a] }), mode)
    .replace(/^When \*\*UPS cellar\*\* sends \*\*471\*\*: /, '')
    .replace(/^Each time \*\*UPS cellar\*\* sends \*\*471\*\*: /, '')
const only = (c: LogicCondition) =>
  md(def({ conditions: [c], actions: [push] }))
    .replace(/^When \*\*UPS cellar\*\* sends \*\*471\*\*, only if /, '')
    .replace(/: Pushover to .*$/, '')

describe('the sentence', () => {
  it("says U1 as the plan does: the box, the push with fallbacks, withdraw and resolved when it's over", () => {
    const u1 = def({
      actions: [board, push],
      endActions: [{ kind: 'Pushover', who: { kind: 'Same' } }],
    })
    expect(md(u1)).toBe(
      "When **UPS cellar** sends **471**: an alert on **Office wall**, and Pushover to **the day's responsible** (with fallbacks)." +
        " When it's over: withdraw, resolved.",
    )
    expect(sentenceText(sentence(u1, 'WhileItLasts', names))).toBe(
      "When UPS cellar sends 471: an alert on Office wall, and Pushover to the day's responsible (with fallbacks)." +
        " When it's over: withdraw, resolved.",
    )
  })

  describe('When', () => {
    const trigger = (t: LogicTrigger) => md(def({ trigger: t, actions: [push] })).replace(/: Pushover to .*$/, '')

    it('names the sensors, with "or", and counts past three', () => {
      expect(trigger({ scope: { sensorIds: ['up-a', 'up-b'] }, codeKind: 'Failure' })).toBe(
        'When **Uplink A** or **Uplink B** **fails**',
      )
      expect(trigger({ scope: { sensorIds: ['up-a', 'up-b', 'ups'] }, codeKind: 'Failure' })).toBe(
        'When **Uplink A**, **Uplink B** or **UPS cellar** **fails**',
      )
      expect(trigger({ scope: { sensorIds: ['up-a', 'up-b', 'ups', 'nas'] }, codeKind: 'Failure' })).toBe(
        'When **Uplink A**, **Uplink B** or 2 more sensors **fails**',
      )
    })

    it('says the hosts, everything and the importance, and the exclusions', () => {
      expect(trigger({ scope: { hostIds: ['web1', 'web2'] }, codeKind: 'Failure' })).toBe(
        'When a sensor of **Web 1** or **Web 2** **fails**',
      )
      expect(trigger({ scope: { sensorIds: ['ups'], hostIds: ['web1'] }, codeKind: 'Failure' })).toBe(
        'When **UPS cellar** or a sensor of **Web 1** **fails**',
      )
      expect(trigger({ scope: { everything: true, importanceAtLeast: 'High' }, codeKind: 'Failure' })).toBe(
        'When a sensor of importance **High** **fails**',
      )
      expect(trigger({ scope: { everything: true, importanceAtLeast: 'Normal' }, codeKind: 'Failure' })).toBe(
        'When a sensor of importance **Normal or higher** **fails**',
      )
      expect(trigger({ scope: { everything: true, importanceAtLeast: 'Low' }, codeKind: 'NotOk' })).toBe(
        'When **any sensor** turns **not OK**',
      )
      expect(trigger({ scope: { everything: true, excludeSensorIds: ['nas'] }, codeKind: 'NotOk' })).toBe(
        'When **any sensor** (except **Backup NAS**) turns **not OK**',
      )
      expect(trigger({ scope: {}, codeKind: 'NotOk' })).toBe('When **no sensor yet** turns **not OK**')
    })

    it('says a deleted and an unknown reference', () => {
      expect(trigger({ scope: { sensorIds: ['gone', 'nobody'] }, codes: '200' })).toBe(
        'When **Old sensor (deleted)** or **?** sends **200**',
      )
    })

    it('says the codes as typed, and each kind of code', () => {
      expect(trigger({ scope: { sensorIds: ['ups'] }, codes: '471,473 - 479' })).toBe(
        'When **UPS cellar** sends **471, 473-479**',
      )
      const kind = (codeKind: LogicTrigger['codeKind']) => trigger({ scope: { sensorIds: ['ups'] }, codeKind })
      expect(kind('Any')).toBe('When **UPS cellar** sends **any code**')
      expect(kind('Ok')).toBe('When **UPS cellar** turns **OK**')
      expect(kind('Warning')).toBe('When **UPS cellar** turns **Warning**')
      expect(kind('Failure')).toBe('When **UPS cellar** **fails**')
      expect(kind('NotOk')).toBe('When **UPS cellar** turns **not OK**')
      // Not OK is the default (§4.1).
      expect(trigger({ scope: { sensorIds: ['ups'] } })).toBe('When **UPS cellar** turns **not OK**')
    })

    it('says every event, the message and what the rules did', () => {
      expect(trigger({ ...ups, change: 'EveryEvent' })).toBe('When **UPS cellar** sends **471** (every event)')
      expect(trigger({ ...ups, message: { mode: 'Contains', text: 'approved' } })).toBe(
        'When **UPS cellar** sends **471** with “**approved**” in the message',
      )
      expect(trigger({ ...ups, message: { mode: 'Matches', text: '^RMA \\d+' } })).toBe(
        'When **UPS cellar** sends **471** with a message matching **/^RMA \\d+/**',
      )
      expect(trigger({ ...ups, message: { mode: 'Contains', text: '  ' } })).toBe('When **UPS cellar** sends **471**')
      expect(trigger({ ...ups, notified: 'NobodyReached' })).toBe(
        'When **UPS cellar** sends **471** and **no notification rule reached anybody**',
      )
      expect(trigger({ ...ups, notified: 'SomebodyReached' })).toBe(
        'When **UPS cellar** sends **471** and **a notification rule reached somebody**',
      )
    })
  })

  describe('Only if', () => {
    it('says each time condition', () => {
      expect(only({ kind: 'Time', when: 'WorkingHours' })).toBe('**in working hours**')
      expect(only({ kind: 'Time', when: 'OutsideWorkingHours' })).toBe('**outside working hours**')
      expect(only({ kind: 'Time', when: 'WorkingDay' })).toBe('**on a working day**')
      expect(only({ kind: 'Time', when: 'ClosedDay' })).toBe('**on a closed day**')
      expect(only({ kind: 'Time', when: 'Window', weekdays: ['Tuesday', 'Monday'], from: '08:00', to: '12:00' })).toBe(
        'on **Mon, Tue** from **08:00** to **12:00**',
      )
      expect(only({ kind: 'Time', when: 'Window', weekdays: [], from: '22:00', to: '06:00' })).toBe(
        'from **22:00** to **06:00**',
      )
      expect(only({ kind: 'Time', when: 'Window', weekdays: ['Saturday', 'Sunday'] })).toBe('on **Sat, Sun**')
    })

    it("says another sensor's state, is and isn't", () => {
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'Ok', is: true })).toBe('**Uplink A** is OK')
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'Failure', is: true })).toBe('**Uplink A** fails')
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'Warning', is: true })).toBe('**Uplink A** warns')
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'NotOk', is: true })).toBe("**Uplink A** isn't OK")
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'Ok', is: false })).toBe("**Uplink A** isn't OK")
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'Failure', is: false })).toBe("**Uplink A** doesn't fail")
      expect(only({ kind: 'Sensor', sensorId: 'up-a', state: 'NotOk', is: false })).toBe('**Uplink A** is OK')
    })

    it('says how often and how many at once', () => {
      expect(only({ kind: 'HowOften', count: 3, withinMinutes: 1440, perSensor: true })).toBe(
        'it matched **3 times** within **24 h** on the same sensor',
      )
      expect(only({ kind: 'HowOften', count: 1, withinMinutes: 45, perSensor: false })).toBe(
        'it matched **1 time** within **45 min** on any of its sensors',
      )
      expect(only({ kind: 'HowMany', atLeast: 3, state: 'NotOk' })).toBe('at least **3** of its sensors are **not OK**')
      expect(only({ kind: 'HowMany', atLeast: 2, state: 'Failure' })).toBe(
        'at least **2** of its sensors are **failing**',
      )
    })

    it('joins several with "and"', () => {
      const d = def({
        conditions: [
          { kind: 'Time', when: 'WorkingHours' },
          { kind: 'Sensor', sensorId: 'up-a', state: 'Ok' },
          { kind: 'HowMany', atLeast: 2, state: 'NotOk' },
        ],
        actions: [push],
      })
      expect(md(d)).toContain(
        ', only if **in working hours**, **Uplink A** is OK, and at least **2** of its sensors are **not OK**: ',
      )
    })
  })

  describe('Then', () => {
    it('says each kind of box, and the boards', () => {
      expect(then({ ...board, boardKind: 'Warning', withdrawWhenOver: false })).toBe('a warning on **Office wall**.')
      expect(then({ ...board, boardKind: 'Maintenance', withdrawWhenOver: false })).toBe(
        'a maintenance note on **Office wall**.',
      )
      expect(then({ ...board, boardKind: 'Information', withdrawWhenOver: false })).toBe(
        'an information on **Office wall**.',
      )
      expect(then({ ...board, boardKind: 'Success', withdrawWhenOver: false })).toBe('an all-clear on **Office wall**.')
      expect(then({ ...board, boardIds: ['wall', 'lobby'], withdrawWhenOver: false })).toBe(
        'an alert on **Office wall** and **Lobby**.',
      )
      expect(then({ ...board, allBoards: true, boardIds: [], withdrawWhenOver: false })).toBe(
        'an alert on **every board**.',
      )
      expect(then({ kind: 'BoardMessage', boardIds: [] })).toBe('an alert on **no board yet**.')
    })

    it('says the lounge, and whether the voices may take it up', () => {
      expect(then({ kind: 'LoungeMessage', boardKind: 'Warning' })).toBe('a warning in **the lounge**.')
      expect(then({ kind: 'LoungeMessage', boardKind: 'Information', forVoices: true })).toBe(
        'an information in **the lounge** (the voices may take it up).',
      )
    })

    it('says whom Pushover and e-mail reach, with or without fallbacks, the stand-in, the hours and the priority', () => {
      expect(then({ kind: 'Pushover', who: { kind: 'DayResponsible', fallbacks: false } })).toBe(
        "Pushover to **the day's responsible** (no fallbacks).",
      )
      expect(then({ kind: 'Pushover', who: { kind: 'DayResponsible', fallbacks: true, standInGroupId: 'it' } })).toBe(
        "Pushover to **the day's responsible** (with fallbacks, then **IT group**).",
      )
      expect(then({ kind: 'Pushover', who: { kind: 'Responsibility', id: 'net' }, priority: 'High' })).toBe(
        'Pushover (high) to the responsible of **Network** (with fallbacks).',
      )
      expect(then({ kind: 'Pushover', who: { kind: 'Person', id: 'anna', standInUserId: 'ben' } })).toBe(
        'Pushover to **Anna Muster** (then **Ben Keller**).',
      )
      // Without fallbacks the stand-in doesn't count (D3).
      expect(
        then({ kind: 'Pushover', who: { kind: 'Person', id: 'anna', fallbacks: false, standInUserId: 'ben' } }),
      ).toBe('Pushover to **Anna Muster**.')
      expect(then({ kind: 'Email', who: { kind: 'Group', id: 'it', hours: 'WorkingHours' } })).toBe(
        'an e-mail to the group **IT group** (working hours only).',
      )
      expect(then({ kind: 'Pushover', who: { kind: 'DayResponsible' }, priority: 'Emergency' })).toBe(
        "Pushover (emergency) to **the day's responsible** (with fallbacks).",
      )
    })

    it('says escalation while it lasts only (§4.5)', () => {
      const escalating: LogicAction = { ...push, escalateEveryMinutes: 15 }
      expect(then(escalating)).toBe(
        "Pushover to **the day's responsible** (with fallbacks), escalating every **15 min**.",
      )
      expect(then(escalating, 'EachTime')).toBe("Pushover to **the day's responsible** (with fallbacks).")
    })

    it('says an address, an event with or without pass through, acknowledging, a checklist run and a ticket', () => {
      expect(then({ kind: 'Address', address: 'https://chat.example/hooks/abcdefghijklmnopqrstuvwxyz0123' })).toBe(
        'a message to **https://chat.example/hooks/abcdefghijkl…**.',
      )
      expect(then({ kind: 'Address', address: '' })).toBe('a message to **no address yet**.')
      expect(then({ kind: 'SensorEvent', sensorId: 'internet', code: 400 })).toBe('an event **400** on **Internet**.')
      expect(then({ kind: 'SensorEvent', sensorId: 'internet', code: 400, passThrough: true })).toBe(
        'an event **400** on **Internet** (passed through to logic).',
      )
      expect(then({ kind: 'Acknowledge', text: 'Closed day, expected' })).toBe('acknowledge it.')
      expect(then({ kind: 'ChecklistRun', checklistId: 'power', who: { kind: 'DayResponsible' } })).toBe(
        "a run of **Power outage** for **the day's responsible** (with fallbacks).",
      )
      expect(then({ kind: 'RedmineTicket', projectId: 7 })).toBe('a Redmine ticket in **IT**.')
      expect(then({ kind: 'RedmineTicket', projectId: 8 })).toBe('a Redmine ticket.')
    })

    it('joins actions with ", and" as the plan says them, and says when there is nothing yet', () => {
      expect(then({ kind: 'Acknowledge' })).toBe('acknowledge it.')
      expect(md(def({ actions: [board, push, { kind: 'Acknowledge' }] }))).toContain(
        "an alert on **Office wall**, Pushover to **the day's responsible** (with fallbacks), and acknowledge it.",
      )
      expect(md(def({ actions: [] }))).toBe('When **UPS cellar** sends **471**: **nothing yet**.')
    })
  })

  describe("while it lasts, each time, and when it's over", () => {
    it('says the wait', () => {
      expect(md(def({ waitMinutes: 5, actions: [push] }))).toBe(
        "When **UPS cellar** sends **471** and it lasts **5 min**: Pushover to **the day's responsible** (with fallbacks).",
      )
    })

    it('says each time with the cooldown, and leaves out the wait and the end actions', () => {
      const d = def({
        waitMinutes: 5,
        cooldownMinutes: 20160,
        actions: [{ ...board, withdrawWhenOver: true }],
        endActions: [{ kind: 'Pushover', who: { kind: 'Same' } }],
      })
      expect(md(d, 'EachTime')).toBe(
        'Each time **UPS cellar** sends **471**: an alert on **Office wall**. At most once every **14 days** per sensor.',
      )
      expect(md({ ...d, cooldownMinutes: 0 }, 'EachTime')).toBe(
        'Each time **UPS cellar** sends **471**: an alert on **Office wall**.',
      )
    })

    it('says each end action: resolved to the same people or others, an address, an event, the lounge line', () => {
      const d = def({
        actions: [{ ...board, withdrawWhenOver: false }],
        endActions: [
          { kind: 'Pushover', who: { kind: 'Same' } },
          { kind: 'Email', who: { kind: 'Same' } },
          { kind: 'Pushover', who: { kind: 'Person', id: 'ben' } },
          { kind: 'Email', who: { kind: 'Group', id: 'it' } },
          { kind: 'Address', address: 'ops@example.org' },
          { kind: 'SensorEvent', sensorId: 'internet', code: 200 },
          { kind: 'LoungeLine' },
        ],
      })
      expect(md(d)).toBe(
        'When **UPS cellar** sends **471**: an alert on **Office wall**.' +
          " When it's over: resolved, resolved by e-mail, resolved to **Ben Keller**, resolved by e-mail to the group **IT group**," +
          ' resolved to **ops@example.org**, an event **200** on **Internet**, a line in the lounge.',
      )
    })

    it("says nothing for when it's over when there is nothing to do then", () => {
      expect(md(def({ actions: [{ ...board, withdrawWhenOver: false }] }))).toBe(
        'When **UPS cellar** sends **471**: an alert on **Office wall**.',
      )
    })

    it('says also during rollouts', () => {
      expect(md(def({ duringRollouts: true, actions: [{ kind: 'Acknowledge' }] }))).toBe(
        'When **UPS cellar** sends **471**: acknowledge it. Also during rollouts.',
      )
    })
  })

  it('reads an empty definition without failing', () => {
    expect(md({} as LogicDefinition)).toBe('When **no sensor yet** turns **not OK**: **nothing yet**.')
    expect(md({ trigger: {}, actions: [{}] } as LogicDefinition, 'EachTime')).toBe(
      'Each time **no sensor yet** turns **not OK**: an alert on **no board yet**.',
    )
  })

  it('says the use cases U7 and U16 as a chain', () => {
    const u7 = def({
      trigger: { scope: { sensorIds: ['up-a', 'up-b'] }, codeKind: 'Any', change: 'EveryEvent' },
      conditions: [{ kind: 'HowMany', atLeast: 2, state: 'Failure' }],
      actions: [{ kind: 'SensorEvent', sensorId: 'internet', code: 400, passThrough: true }],
      endActions: [{ kind: 'SensorEvent', sensorId: 'internet', code: 200 }],
    })
    expect(md(u7)).toBe(
      'When **Uplink A** or **Uplink B** sends **any code** (every event), only if at least **2** of its sensors are **failing**:' +
        " an event **400** on **Internet** (passed through to logic). When it's over: an event **200** on **Internet**.",
    )
  })
})
