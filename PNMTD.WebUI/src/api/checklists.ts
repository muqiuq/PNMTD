import { call, client, readCookie, type Schemas } from './client'
import { queryString } from './licenses'
import type { ListQuery } from './resources'

/**
 * Checklists' calls (docs/checklists-plan.md §12): checklists, their revisions and links, the panels, and runs when needed with
 * their items, completion and files. Assignments, Today, the shift log and the settings are in checklistSchedule.ts. Kept beside
 * resources.ts, as kb.ts is.
 */

type S = Schemas
type Id = string

export type Checklist = S['ChecklistDetail']
export type ChecklistListItem = S['ChecklistListItem']
export type ChecklistRequest = S['ChecklistRequest']
export type ChecklistSectionRequest = S['ChecklistSectionRequest']
export type ChecklistItemRequest = S['ChecklistItemRequest']
export type ChecklistSectionView = S['ChecklistSectionView']
export type ChecklistItemView = S['ChecklistItemView']
export type ChecklistItemKind = S['ChecklistItemKind']
export type ChecklistPhoto = S['ChecklistPhoto']
export type ChecklistLink = S['ChecklistLinkView']
export type ChecklistLinkKind = S['ChecklistLinkKind']
export type ChecklistLinked = S['ChecklistLinked']
export type ChecklistLinkedItem = S['ChecklistLinkedItem']
export type ChecklistRevision = S['ChecklistRevisionItem']
export type ChecklistPerson = S['ChecklistPerson']
export type ChecklistLastRun = S['ChecklistLastRun']
export type ChecklistPageRef = S['ChecklistPageRef']
export type ChecklistRun = S['ChecklistRunDetail']
export type ChecklistRunRow = S['ChecklistRunRow']
export type ChecklistRunItem = S['ChecklistRunItemView']
export type ChecklistRunSection = S['ChecklistRunSectionView']
export type ChecklistRunEntry = S['ChecklistRunEntry']
export type ChecklistRunFile = S['ChecklistRunFile']
export type ChecklistRunProgress = S['ChecklistRunProgress']
export type ChecklistRunState = S['ChecklistRunState']
export type ChecklistItemOutcome = S['ChecklistItemOutcome']
export type ChecklistRunItemRequest = S['ChecklistRunItemRequest']

/** The Runs tab's filters (§8.1), as the API takes them. */
export interface RunsFilters {
  checklist?: Id
  assignment?: Id
  person?: Id
  state?: ChecklistRunState[]
  from?: string
  to?: string
  problems?: boolean
}

/** A panel's object (§4.4): exactly one of them. */
export type LinkedQuery = { page?: Id; host?: Id; location?: Id; responsibility?: Id }

export const checklistsApi = {
  list: (query: { q?: string; archived?: boolean } = {}) =>
    call(client.GET('/api/v1/checklists', { params: { query } })),
  get: (id: Id) => call(client.GET('/api/v1/checklists/{id}', { params: { path: { id } } })),
  revisions: (id: Id, page = 1, pageSize = 20) =>
    call(client.GET('/api/v1/checklists/{id}/revisions', { params: { path: { id }, query: { page, pageSize } } })),
  create: (body: ChecklistRequest) => call(client.POST('/api/v1/checklists', { body })),
  /** The editor's save, a new revision: 409 edit_conflict, 409 duplicate_name, 422 looks_like_credential. */
  update: (id: Id, body: ChecklistRequest) =>
    call(client.PUT('/api/v1/checklists/{id}', { params: { path: { id } }, body })),
  duplicate: (id: Id, name?: string) =>
    call(client.POST('/api/v1/checklists/{id}/duplicate', { params: { path: { id } }, body: { name: name ?? null } })),
  /** A checklist from a page's task lists (§4.3): 422 no_task_list. */
  import: (pageId: Id, name?: string) =>
    call(client.POST('/api/v1/checklists/import', { body: { pageId, name: name ?? null } })),
  archive: (id: Id, archived: boolean) =>
    call(client.POST('/api/v1/checklists/{id}/archive', { params: { path: { id } }, body: { archived } })),
  remove: (id: Id) => call(client.DELETE('/api/v1/checklists/{id}', { params: { path: { id } } })),
  setLinks: (id: Id, links: { kind: ChecklistLinkKind; id: Id }[]) =>
    call(client.PUT('/api/v1/checklists/{id}/links', { params: { path: { id } }, body: { links } })),
  /** The checklists of one page, host, location or responsibility, for its panel. */
  linked: (query: LinkedQuery) => call(client.GET('/api/v1/checklists/linked', { params: { query } })),
  /** Pages, hosts and locations by name, for the link picker and the items' help pages. */
  targets: (q: string) => call(client.GET('/api/v1/checklists/targets', { params: { query: { q } } })),
  responsibilities: () => call(client.GET('/api/v1/checklists/responsibilities')),
  people: () => call(client.GET('/api/v1/checklists/people')),
  runs: (query: ListQuery & RunsFilters) => call(client.GET('/api/v1/checklists/runs', { params: { query } })),
  runsCsvUrl: (filters: RunsFilters & { sort?: string; search?: string }) =>
    `/api/v1/checklists/runs/export.csv${queryString({ ...filters })}`,
  start: (id: Id, from: { hostId?: Id | null; locationId?: Id | null } = {}) =>
    call(
      client.POST('/api/v1/checklists/{id}/runs', {
        params: { path: { id } },
        body: { hostId: from.hostId ?? null, locationId: from.locationId ?? null },
      }),
    ),
  run: (runId: Id) => call(client.GET('/api/v1/checklists/runs/{runId}', { params: { path: { runId } } })),
  /** One item, the whole of it: outcome, value and comment (§5.2). */
  setItem: (runId: Id, key: string, body: ChecklistRunItemRequest) =>
    call(client.PUT('/api/v1/checklists/runs/{runId}/items/{key}', { params: { path: { runId, key } }, body })),
  complete: (runId: Id, body: { handoverNote: string | null; note: string | null }) =>
    call(client.POST('/api/v1/checklists/runs/{runId}/complete', { params: { path: { runId } }, body })),
  cancel: (runId: Id, reason: string) =>
    call(client.POST('/api/v1/checklists/runs/{runId}/cancel', { params: { path: { runId } }, body: { reason } })),
  reopen: (runId: Id, reason: string) =>
    call(client.POST('/api/v1/checklists/runs/{runId}/reopen', { params: { path: { runId } }, body: { reason } })),
  removeRun: (runId: Id) => call(client.DELETE('/api/v1/checklists/runs/{runId}', { params: { path: { runId } } })),
  removeFile: (runId: Id, fileId: Id) =>
    call(client.DELETE('/api/v1/checklists/runs/{runId}/files/{fileId}', { params: { path: { runId, fileId } } })),
}

/**
 * A photo for an item, or a file on the run (§5.4): the file as the body, by XMLHttpRequest for the progress, the CSRF header as
 * client.ts sends it. Resolves with the run; rejects with the problem's detail.
 */
export function uploadRunFile(
  runId: Id,
  file: Blob,
  name: string,
  itemKey?: string,
  onProgress?: (fraction: number) => void,
): Promise<ChecklistRun> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest()
    xhr.open('POST', `/api/v1/checklists/runs/${runId}/files${queryString({ name, item: itemKey })}`)
    xhr.withCredentials = true
    xhr.setRequestHeader('Accept', 'application/json')
    xhr.setRequestHeader('Content-Type', file.type || 'application/octet-stream')
    const token = readCookie('XSRF-TOKEN')
    if (token) xhr.setRequestHeader('X-XSRF-TOKEN', token)
    xhr.upload.onprogress = (event) => {
      if (event.lengthComputable && event.total > 0) onProgress?.(event.loaded / event.total)
    }
    xhr.onload = () => {
      let body: unknown = null
      try {
        body = JSON.parse(xhr.responseText)
      } catch {
        // Not JSON: a proxy's page.
      }
      if (xhr.status >= 200 && xhr.status < 300 && body) resolve(body as ChecklistRun)
      else
        reject(
          new Error(
            (body as { detail?: string } | null)?.detail ??
              (xhr.status === 413
                ? `${name} is larger than PNMT accepts.`
                : `${name} wasn’t uploaded (${xhr.status}).`),
          ),
        )
    }
    xhr.onerror = () => reject(new Error(`${name} wasn’t uploaded: PNMT can’t be reached.`))
    xhr.send(file)
  })
}

/** Query keys: everything of checklists under one prefix, so a change refreshes the lists, the page, the runs and the panels. */
export const checklistKeys = {
  all: ['checklists'] as const,
  list: (query: { q?: string; archived?: boolean }) => ['checklists', 'list', query] as const,
  one: (id: Id) => ['checklists', 'one', id] as const,
  revisions: (id: Id, page: number) => ['checklists', 'revisions', id, page] as const,
  linked: (query: LinkedQuery) => ['checklists', 'linked', query] as const,
  runs: ['checklists', 'runs'] as const,
  run: (runId: Id) => ['checklists', 'run', runId] as const,
  people: ['checklists', 'people'] as const,
  responsibilities: ['checklists', 'responsibilities'] as const,
}
