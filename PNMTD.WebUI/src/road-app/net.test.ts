import { afterEach, describe, expect, it, vi } from 'vitest'
import { classify, request, RoadError } from './net'

/**
 * docs/roadboard-plan.md §10.4: the app never hangs and never logs out because of a proxy. Only PNMT's own ProblemDetails count; a timeout,
 * a proxy's page, a 502 or a 401 without PNMT's code is "offline".
 */
function answer(status: number, body: unknown, type = 'application/problem+json') {
  return Promise.resolve(
    new Response(typeof body === 'string' ? body : JSON.stringify(body), { status, headers: { 'content-type': type } }),
  )
}

describe('roadboard requests', () => {
  afterEach(() => {
    vi.useRealTimers()
  })

  it('classifies only PNMT’s own codes as answers', () => {
    expect(classify(401, 'device_unknown')).toBe('unknown')
    expect(classify(401, null)).toBe('offline')
    expect(classify(423, 'device_locked')).toBe('locked')
    expect(classify(403, 'lock_required')).toBe('lock_required')
    expect(classify(403, 'roadboard_off')).toBe('off')
    expect(classify(502, 'whatever')).toBe('offline')
    expect(classify(403, 'pin_wrong')).toBe('problem')
  })

  it('treats a proxy’s HTML 401 as no connection, never as a logout', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(() =>
      answer(401, '<html>Sign in to the hotel Wi-Fi</html>', 'text/html'),
    )
    const error = await request('GET', '/view').catch((e: RoadError) => e)
    expect(error).toBeInstanceOf(RoadError)
    expect((error as RoadError).kind).toBe('offline')
  })

  it('logs out on PNMT’s device_unknown', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(() => answer(401, { code: 'device_unknown', detail: 'gone' }))
    const error = (await request('GET', '/view').catch((e: RoadError) => e)) as RoadError
    expect(error.kind).toBe('unknown')
  })

  it('treats a 200 that isn’t JSON (a captive portal) as no connection', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation(() => answer(200, '<html>portal</html>', 'text/html'))
    const error = (await request('GET', '/view').catch((e: RoadError) => e)) as RoadError
    expect(error.kind).toBe('offline')
  })

  it('ends a request that hangs within its timeout', async () => {
    vi.useFakeTimers()
    vi.spyOn(globalThis, 'fetch').mockImplementation(
      (_input, init) =>
        new Promise((_resolve, reject) => {
          init?.signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')))
        }),
    )
    const pending = request('GET', '/view').catch((e: RoadError) => e)
    await vi.advanceTimersByTimeAsync(8000)
    const error = (await pending) as RoadError
    expect(error.kind).toBe('offline')
  })

  it('sends the app’s header and JSON with every write', async () => {
    const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(() => answer(200, { ok: true }, 'application/json'))
    await request('PUT', '/plan/cells', { cells: [] })
    const init = fetch.mock.calls[0]![1]!
    expect((init.headers as Record<string, string>)['X-Roadboard']).toBe('1')
    expect((init.headers as Record<string, string>)['Content-Type']).toBe('application/json')
    expect(init.credentials).toBe('same-origin')
  })
})
