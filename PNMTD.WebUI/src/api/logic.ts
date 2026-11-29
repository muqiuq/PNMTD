import { call, client, type Schemas } from './client'
import { queryString } from './licenses'
import type { ListQuery } from './resources'

/**
 * Logic's calls (docs/logic-plan.md §13): the logics, their order and switch, the templates, the test, who an action reaches today,
 * the runs and End now, where an object is used, and who reads the lounge. Kept beside resources.ts, as checklists.ts is.
 */

type S = Schemas
type Id = string

export type LogicListItem = S['LogicListItem']
export type LogicDetail = S['LogicDetail']
export type LogicRequest = S['LogicRequest']
export type LogicDefinition = S['LogicDefinition']
export type LogicTrigger = S['LogicTrigger']
export type LogicScope = S['LogicScope']
export type LogicCondition = S['LogicCondition']
export type LogicAction = S['LogicAction']
export type LogicWho = S['LogicWho']
export type LogicMode = S['LogicMode']
export type LogicActionKind = S['LogicActionKind']
export type LogicConditionKind = S['LogicConditionKind']
export type LogicCodeKind = S['LogicCodeKind']
export type LogicChange = S['LogicChange']
export type LogicNotified = S['LogicNotified']
export type LogicMessageMode = S['LogicMessageMode']
export type LogicTimeWhen = S['LogicTimeWhen']
export type LogicSensorState = S['LogicSensorState']
export type LogicWhoKind = S['LogicWhoKind']
export type LogicIfNobody = S['LogicIfNobody']
export type LogicPushoverPriority = S['LogicPushoverPriority']
export type LogicRefName = S['LogicRefName']
export type LogicReferenceKind = S['LogicReferenceKind']
export type LogicBrief = S['LogicBrief']
export type LogicRunItem = S['LogicRunItem']
export type LogicRunState = S['LogicRunState']
export type LogicStepResult = S['LogicStepResult']
export type LogicStepOutcome = S['LogicStepOutcome']
export type LogicStepPreview = S['LogicStepPreview']
export type LogicDelivery = S['LogicDelivery']
export type LogicTestRequest = S['LogicTestRequest']
export type LogicTestResult = S['LogicTestResult']
export type LogicTestEventItem = S['LogicTestEventItem']
export type LogicWhoPreview = S['LogicWhoPreview']
export type LogicTemplate = S['LogicTemplate']
export type LogicUsedBy = S['LogicUsedBy']
export type LogicOpenRun = S['LogicOpenRun']
export type LogicLoungeAudience = S['LogicLoungeAudience']
export type LogicPickers = S['LogicPickers']
export type LogicStatus = S['LogicStatus']
export type BoardMessageKind = S['BoardMessageKind']
export type NotificationHours = S['NotificationHours']
export type Importance = S['Importance']
export type DayOfWeek = S['DayOfWeek']

/** The runs' filters (§8.4), as the API takes them. */
export interface LogicRunsFilters {
  logicId?: Id
  sensorId?: Id
  states?: LogicRunState[]
  from?: string
  to?: string
  tests?: boolean
}

export const logicApi = {
  /** Every logic, in the task's order. */
  list: () => call(client.GET('/api/v1/logic')),
  get: (id: Id) => call(client.GET('/api/v1/logic/{id}', { params: { path: { id } } })),
  /** 400 for the definition, 403 action_right, 409 duplicate_name, logic_cycle, too_many_logics. */
  create: (body: LogicRequest) => call(client.POST('/api/v1/logic', { body })),
  /** As create, and 409 edit_conflict when it changed since body.updatedAt. */
  update: (id: Id, body: LogicRequest) => call(client.PUT('/api/v1/logic/{id}', { params: { path: { id } }, body })),
  /** On checks cycles (409 logic_cycle); off ends its open runs without their end actions. */
  setEnabled: (id: Id, enabled: boolean) =>
    call(client.PUT('/api/v1/logic/{id}/enabled', { params: { path: { id } }, body: { enabled } })),
  /** Every logic's id once, in the new order. */
  order: (ids: Id[]) => call(client.PUT('/api/v1/logic/order', { body: { ids } })),
  /** A copy, off, named "… (copy)". */
  duplicate: (id: Id) => call(client.POST('/api/v1/logic/{id}/duplicate', { params: { path: { id } } })),
  remove: (id: Id) => call(client.DELETE('/api/v1/logic/{id}', { params: { path: { id } } })),
  /** The dry run of a definition, saved or not; send: for real, with "[Test] " (Logic: Edit). */
  test: (body: LogicTestRequest) => call(client.POST('/api/v1/logic/test', { body })),
  /** The scope's sensors' events of the last 7 days, newest first. */
  testEvents: (scope: LogicScope, limit = 50) =>
    call(client.POST('/api/v1/logic/test/events', { body: { scope, limit } })),
  /** Who an action would reach now, on its channel. */
  who: (who: LogicWho, channel: LogicActionKind) => call(client.POST('/api/v1/logic/who', { body: { who, channel } })),
  templates: () => call(client.GET('/api/v1/logic/templates')),
  runs: (query: ListQuery & LogicRunsFilters) => call(client.GET('/api/v1/logic/runs', { params: { query } })),
  runsCsvUrl: (filters: LogicRunsFilters & { sort?: string; search?: string }) =>
    `/api/v1/logic/runs/export.csv${queryString({ ...filters })}`,
  run: (id: Id) => call(client.GET('/api/v1/logic/runs/{id}', { params: { path: { id } } })),
  /** End now, with or without the run's end actions: 409 not_open. */
  endRun: (id: Id, endActions: boolean) =>
    call(client.POST('/api/v1/logic/runs/{id}/end', { params: { path: { id } }, body: { endActions } })),
  /** The logics that name an object, and their open runs on it. */
  usedBy: (kind: LogicReferenceKind, id: Id) =>
    call(client.GET('/api/v1/logic/used-by', { params: { query: { kind, id } } })),
  /** Who reads the lounge, for the lounge message's warning (§4.7). */
  loungeAudience: () => call(client.GET('/api/v1/logic/lounge-audience')),
  /** What the editor picks from, with Logic: View only (§8.2). */
  options: () => call(client.GET('/api/v1/logic/options')),
  /** The page's header: the logic task, the notification task, the Logic sensor (§8.1). */
  status: () => call(client.GET('/api/v1/logic/status')),
}

/** Query keys: everything of logic under one prefix, so a change refreshes the list, the editor, the runs and the Used by panels. */
export const logicKeys = {
  all: ['logic'] as const,
  list: ['logic', 'list'] as const,
  one: (id: Id) => ['logic', 'one', id] as const,
  templates: ['logic', 'templates'] as const,
  runs: ['logic', 'runs'] as const,
  run: (id: Id) => ['logic', 'run', id] as const,
  usedBy: (kind: LogicReferenceKind, id: Id) => ['logic', 'used-by', kind, id] as const,
  audience: ['logic', 'lounge-audience'] as const,
  options: ['logic', 'options'] as const,
  status: ['logic', 'status'] as const,
  who: (body: string) => ['logic', 'who', body] as const,
  testEvents: (scope: string) => ['logic', 'test-events', scope] as const,
}
