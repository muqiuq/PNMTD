import { checklistKeys } from './checklists'
import { call, client, type Schemas } from './client'

/**
 * A checklist's run calendar and its items' history (docs/checklists-plan.md §8.2), for its Runs tab: Checklists: View. Dates are
 * PNMT's local days, as yyyy-MM-dd; without them, this month and the two before it. Kept beside resources.ts, as kb.ts is.
 */

type S = Schemas
type Id = string

export type ChecklistCalendar = S['ChecklistCalendar']
export type ChecklistCalendarRow = S['ChecklistCalendarRow']
export type ChecklistCalendarCell = S['ChecklistCalendarCell']
export type { ChecklistRunState, ChecklistItemOutcome } from './checklists'
export type ChecklistRunTone = S['ChecklistRunTone']
export type ChecklistItemHistory = S['ChecklistItemHistory']
export type ChecklistItemPoint = S['ChecklistItemPoint']
export type ChecklistItemHistories = S['ChecklistItemHistories']

/** A range of local days, both included. */
export interface ChecklistRange {
  from?: string
  to?: string
}

export const checklistInsightsApi = {
  calendar: (id: Id, range: ChecklistRange = {}) =>
    call(client.GET('/api/v1/checklists/{id}/calendar', { params: { path: { id }, query: range } })),
  /** Every item of the current revision with its history. */
  items: (id: Id, range: ChecklistRange = {}) =>
    call(client.GET('/api/v1/checklists/{id}/items/history', { params: { path: { id }, query: range } })),
  /** One item's history by its key, across revisions. */
  item: (id: Id, key: string, range: ChecklistRange = {}) =>
    call(client.GET('/api/v1/checklists/{id}/items/{key}/history', { params: { path: { id, key }, query: range } })),
}

export const checklistInsightKeys = {
  all: [...checklistKeys.all, 'insights'] as const,
  calendar: (id: Id, range: ChecklistRange) => [...checklistInsightKeys.all, id, 'calendar', range] as const,
  items: (id: Id, range: ChecklistRange) => [...checklistInsightKeys.all, id, 'items', range] as const,
  item: (id: Id, key: string, range: ChecklistRange) => [...checklistInsightKeys.all, id, 'item', key, range] as const,
}
