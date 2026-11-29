import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import type { ComponentMountingOptions } from '@vue/test-utils'
import PrimeVue from 'primevue/config'
import type { Component } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import { mountWithUi } from '@/test/mount'

/**
 * The insights mounted for a test: PrimeVue, a query client that doesn't retry, and a router with the routes their links name
 * (`checklist-run`, `checklist`), so that a link's href can be checked.
 */
export function mountInsights<C extends Component>(component: C, options: ComponentMountingOptions<C> = {}) {
  const page = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component: page },
      { path: '/operations/checklists/:id', name: 'checklist', component: page },
      { path: '/operations/checklists/runs/:runId', name: 'checklist-run', component: page },
    ],
  })
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return mountWithUi(component, {
    ...options,
    global: {
      plugins: [[PrimeVue, { unstyled: true }], router, [VueQueryPlugin, { queryClient }]],
      stubs: {},
    },
  } as ComponentMountingOptions<C>)
}
