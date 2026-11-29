import { checklistKeys } from './checklists'
import { call, client, type Schemas } from './client'
import { queryString } from './licenses'

/**
 * Checklists' assignments and days (docs/checklists-plan.md §6, §8.1, §8.3, §12): a checklist's assignments, skipping an occurrence,
 * Today, the shift log, a run's handover, the availability plan's marks and Status column, and the settings. The checklists themselves
 * and their runs, starting one too, are checklists.ts's; the keys are under its prefix, so a run's change refreshes Today and the log.
 * Kept beside resources.ts, as kb.ts is.
 */

type S = Schemas
type Id = string

export type ChecklistAssignment = S['ChecklistAssignmentItem']
export type ChecklistAssignmentRequest = S['ChecklistAssignmentRequest']
export type ChecklistAssignmentOptions = S['ChecklistAssignmentOptions']
export type ChecklistSchedule = S['ChecklistSchedule']
export type ChecklistScheduleKind = S['ChecklistScheduleKind']
export type ChecklistAssignee = S['ChecklistAssignee']
export type ChecklistAlertLevel = S['ChecklistAlertLevel']
export type { ChecklistRunState } from './checklists'
export type ChecklistDayRun = S['ChecklistDayRun']
export type ChecklistToday = S['ChecklistToday']
export type ChecklistLog = S['ChecklistLog']
export type ChecklistLogDay = S['ChecklistLogDay']
export type ChecklistHandover = S['ChecklistHandover']
export type ChecklistPlanDay = S['ChecklistPlanDay']
export type ChecklistPlanMark = S['ChecklistPlanMark']
export type ChecklistPlanStatus = S['ChecklistPlanStatus']
export type ChecklistSettings = S['ChecklistSettings']
export type ChecklistSettingsItem = S['ChecklistSettingsItem']
export type DayOfWeek = S['DayOfWeek']

export interface LogQuery {
  from?: string
  to?: string
  checklistId?: Id
  userId?: Id
}

export const checklistScheduleKeys = {
  all: [...checklistKeys.all, 'schedule'] as const,
  assignments: (checklistId: Id) => [...checklistScheduleKeys.all, 'assignments', checklistId] as const,
  options: [...checklistKeys.all, 'schedule', 'options'] as const,
  today: (mine: boolean) => [...checklistScheduleKeys.all, 'today', mine] as const,
  log: (query: LogQuery) => [...checklistScheduleKeys.all, 'log', query] as const,
  handover: (runId: Id) => [...checklistScheduleKeys.all, 'handover', runId] as const,
  planMarks: (from: string, to: string) => [...checklistScheduleKeys.all, 'plan-marks', from, to] as const,
  planStatus: (year: number) => [...checklistScheduleKeys.all, 'plan-status', year] as const,
  settings: [...checklistKeys.all, 'schedule', 'settings'] as const,
}

export const checklistScheduleApi = {
  assignments: (checklistId: Id) =>
    call(client.GET('/api/v1/checklists/{id}/assignments', { params: { path: { id: checklistId } } })),
  createAssignment: (checklistId: Id, body: ChecklistAssignmentRequest) =>
    call(client.POST('/api/v1/checklists/{id}/assignments', { params: { path: { id: checklistId } }, body })),
  updateAssignment: (checklistId: Id, assignmentId: Id, body: ChecklistAssignmentRequest) =>
    call(
      client.PUT('/api/v1/checklists/{id}/assignments/{assignmentId}', {
        params: { path: { id: checklistId, assignmentId } },
        body,
      }),
    ),
  removeAssignment: (checklistId: Id, assignmentId: Id) =>
    call(
      client.DELETE('/api/v1/checklists/{id}/assignments/{assignmentId}', {
        params: { path: { id: checklistId, assignmentId } },
      }),
    ),
  /** An occurrence skipped by hand, today or later: 409 run_finished, 409 closed_day. */
  skip: (assignmentId: Id, occurrence: string, reason: string) =>
    call(
      client.POST('/api/v1/checklists/assignments/{id}/skip', {
        params: { path: { id: assignmentId } },
        body: { occurrence, reason },
      }),
    ),
  options: () => call(client.GET('/api/v1/checklists/assignments/options')),
  /** One's own runs of today; with View everyone's; mine: one's own only (the menu and the dashboard line). */
  today: (mine = false) => call(client.GET('/api/v1/checklists/today', { params: { query: { mine } } })),
  log: (query: LogQuery = {}) => call(client.GET('/api/v1/checklists/log', { params: { query } })),
  logExportUrl: (query: LogQuery = {}) => `/api/v1/checklists/log/export.csv${queryString(query)}`,
  /** The handover a run shows first; null when there is none (204). */
  handover: async (runId: Id) =>
    ((await call(client.GET('/api/v1/checklists/runs/{runId}/handover', { params: { path: { runId } } }))) ??
      null) as ChecklistHandover | null,
  planMarks: (from: string, to: string) =>
    call(client.GET('/api/v1/checklists/plan-marks', { params: { query: { from, to } } })),
  planStatus: (year: number) => call(client.GET('/api/v1/checklists/plan-status', { params: { query: { year } } })),
  settings: () => call(client.GET('/api/v1/checklists/settings')),
  saveSettings: (body: ChecklistSettings) => call(client.PUT('/api/v1/checklists/settings', { body })),
}
