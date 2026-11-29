import { describe, expect, it } from 'vitest'
import { createMemoryHistory, createRouter, type RouteRecordRaw } from 'vue-router'
import { routes } from './index'

/** The app's routes with a stand-in for every page and without the guard: where a path leads. */
function paths() {
  const page = { template: '<div />' }
  return createRouter({
    history: createMemoryHistory(),
    routes: routes.map((r) => ('component' in r ? { ...r, component: page } : r) as RouteRecordRaw),
  })
}

const id = '3f2504e0-4f89-11d3-9a0c-0305e82c3301'

describe('the availability plan and the responsibilities in Operations (docs/checklists-plan.md §3)', () => {
  it.each([
    ['/admin/availability', 'availability', '/operations/availability'],
    ['/admin/availability/settings', 'availability', '/operations/availability/settings'],
    [
      '/admin/availability/plan?day=2026-12-01#today',
      'availability',
      '/operations/availability/plan?day=2026-12-01#today',
    ],
    ['/admin/responsibilities', 'responsibilities', '/operations/responsibilities'],
    [
      '/admin/responsibilities/links?q=fw-0&show=hosts',
      'responsibilities',
      '/operations/responsibilities/links?q=fw-0&show=hosts',
    ],
    [
      '/admin/responsibilities/overview?lines=both',
      'responsibilities',
      '/operations/responsibilities/overview?lines=both',
    ],
    [`/admin/responsibilities/${id}`, 'responsibility', `/operations/responsibilities/${id}`],
    [`/admin/responsibilities/${id}/edit`, 'responsibility-edit', `/operations/responsibilities/${id}/edit`],
  ])('%s still opens %s, at %s', async (old, name, path) => {
    const router = paths()
    await router.push(old)
    const at = router.currentRoute.value
    expect([at.name, at.fullPath]).toEqual([name, path])
    expect(at.redirectedFrom?.fullPath).toBe(old)
  })

  it('keeps the route names, so links inside the app lead to the new paths', () => {
    const router = paths()
    const href = (name: string, params: Record<string, string> = {}) => router.resolve({ name, params }).fullPath
    expect(href('availability')).toBe('/operations/availability')
    expect(href('availability', { tab: 'status' })).toBe('/operations/availability/status')
    expect(href('responsibilities', { tab: 'overview' })).toBe('/operations/responsibilities/overview')
    expect(href('responsibility', { id })).toBe(`/operations/responsibilities/${id}`)
    expect(href('responsibility-edit', { id })).toBe(`/operations/responsibilities/${id}/edit`)
  })

  it("still takes Admin → Cookie's old working hours to the plan's settings", async () => {
    const router = paths()
    await router.push('/admin/cookie/hours')
    expect(router.currentRoute.value.fullPath).toBe('/operations/availability/settings')
  })

  it('finds no page at a tab that never was, at the old path as at the new', async () => {
    const router = paths()
    for (const path of ['/admin/availability/nope', '/operations/availability/nope', '/admin/responsibilities/nope']) {
      await router.push(path)
      expect(router.currentRoute.value.name, path).toBe('not-found')
    }
  })
})
