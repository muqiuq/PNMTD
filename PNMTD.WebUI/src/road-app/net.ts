/**
 * Every request of the roadboard app (docs/roadboard-plan.md §10.4): plain fetch to /pnmt-road/api with a timeout, so that nothing ever
 * hangs. Only PNMT's own ProblemDetails count as answers: a proxy's error page, a portal's login, a 502 or a timeout is "offline", never a
 * reason to log out.
 */

export type Failure = 'offline' | 'unknown' | 'locked' | 'lock_required' | 'off' | 'no_right' | 'problem' | 'too_old'

export const API = '/pnmt-road/api'
export const READ_TIMEOUT = 8000
export const WRITE_TIMEOUT = 15000

export class RoadError extends Error {
  constructor(
    readonly kind: Failure,
    readonly status: number,
    readonly code: string,
    detail: string,
    readonly body: Record<string, unknown> = {},
  ) {
    super(detail)
  }

  /** A field's message from a validation problem, else the detail. */
  field(name: string): string | null {
    const errors = this.body.errors as Record<string, string[]> | undefined
    return errors?.[name]?.[0] ?? null
  }
}

/** How a status and code map to what the app does (§10.4). */
export function classify(status: number, code: string | null): Failure {
  if (code === null) return 'offline'
  if (status === 401 && code === 'device_unknown') return 'unknown'
  if (status === 423 && code === 'device_locked') return 'locked'
  if (code === 'lock_required') return 'lock_required'
  if (code === 'roadboard_off') return 'off'
  if (code === 'no_right') return 'no_right'
  if (code === 'app_too_old') return 'too_old'
  if (status === 502 || status === 503 || status === 504) return 'offline'
  return 'problem'
}

export async function request<T>(method: string, path: string, body?: unknown, timeout?: number): Promise<T> {
  const write = method !== 'GET'
  const controller = new AbortController()
  const timer = setTimeout(() => controller.abort(), timeout ?? (write ? WRITE_TIMEOUT : READ_TIMEOUT))
  let response: Response
  try {
    response = await fetch(API + path, {
      method,
      credentials: 'same-origin',
      cache: 'no-store',
      signal: controller.signal,
      headers: {
        Accept: 'application/json',
        ...(write ? { 'X-Roadboard': '1', 'Content-Type': 'application/json' } : {}),
      },
      body: write ? JSON.stringify(body ?? {}) : undefined,
    })
  } catch {
    clearTimeout(timer)
    throw new RoadError('offline', 0, 'offline', 'No connection to PNMT.')
  }
  try {
    const type = response.headers.get('content-type') ?? ''
    const json = type.includes('json')
    if (response.ok) {
      if (response.status === 204 || !json) {
        if (!json && response.status !== 204)
          throw new RoadError('offline', response.status, 'offline', 'Not PNMT’s answer.')
        return undefined as T
      }
      return (await response.json()) as T
    }
    let problem: Record<string, unknown> = {}
    if (json) {
      try {
        problem = (await response.json()) as Record<string, unknown>
      } catch {
        problem = {}
      }
    }
    const code = typeof problem.code === 'string' ? problem.code : null
    const detail = typeof problem.detail === 'string' ? problem.detail : `PNMT answered ${response.status}.`
    throw new RoadError(classify(response.status, code), response.status, code ?? 'offline', detail, problem)
  } catch (e) {
    if (e instanceof RoadError) throw e
    throw new RoadError('offline', 0, 'offline', 'No connection to PNMT.')
  } finally {
    clearTimeout(timer)
  }
}

export const api = {
  get: <T>(path: string) => request<T>('GET', path),
  post: <T>(path: string, body?: unknown) => request<T>('POST', path, body),
  put: <T>(path: string, body?: unknown) => request<T>('PUT', path, body),
  del: <T>(path: string) => request<T>('DELETE', path),
}
