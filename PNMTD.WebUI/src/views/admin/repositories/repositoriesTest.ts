import { QueryClient, VueQueryPlugin } from '@tanstack/vue-query'
import { flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import PrimeVue from 'primevue/config'
import ConfirmationService from 'primevue/confirmationservice'
import ConfirmDialog from 'primevue/confirmdialog'
import Toast from 'primevue/toast'
import ToastService from 'primevue/toastservice'
import { vi } from 'vitest'
import { h, type Component } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { RepositoryDetail, RepositoryList, RepositoryListItem } from '@/api/repositories'
import { useSession } from '@/stores/session'
import { mountWithUi } from '@/test/mount'

/** The component tests' fixtures for Admin → Git repositories (docs/git-repositories-plan.md §5, §6, §7.2). */

export const repoId = 'a1b2c3d4-0000-0000-0000-000000000001'
export const commit = 'abc1234def5678abc1234def5678abc1234def56'

export function listItem(parts: Partial<RepositoryListItem> = {}): RepositoryListItem {
  return {
    id: repoId,
    name: 'Network docs',
    url: 'git@git.example.com:infra/network-docs.git',
    host: 'git.example.com',
    access: 'SshKey',
    skipTlsVerify: false,
    branch: 'main',
    fetchMinutes: 1440,
    autoFetch: true,
    state: 'Ok',
    fetching: false,
    headCommit: commit,
    sizeBytes: 88_080_384,
    lastFetchAt: '2026-11-29T09:00:00Z',
    lastSuccessAt: '2026-11-29T09:00:00Z',
    failures: 0,
    lastError: null,
    linkedPages: 2,
    ...parts,
  }
}

export function detail(parts: Partial<RepositoryDetail> = {}): RepositoryDetail {
  return {
    ...listItem(),
    username: null,
    passwordSet: false,
    publicKey: 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExample pnmt:network-docs',
    keyFingerprint: 'SHA256:q3xExampleFingerprint',
    keyCreatedAt: '2026-11-29T08:00:00Z',
    hostKeyFingerprint: null,
    createdAt: '2026-11-29T08:00:00Z',
    createdByName: 'Ops',
    ...parts,
  }
}

export function list(items: RepositoryListItem[], parts: Partial<RepositoryList> = {}): RepositoryList {
  return {
    serviceAvailable: true,
    storage: {
      usedBytes: 1_503_238_553,
      freeBytes: 39_943_405_568,
      totalBytes: 53_687_091_200,
      minFreeBytes: 2_147_483_648,
      low: false,
    },
    items,
    maxRepositories: 50,
    fetchMinuteChoices: [5, 15, 30, 60, 180, 360, 720, 1440, 10080],
    defaultFetchMinutes: 1440,
    ...parts,
  }
}

// Textarea's auto-resize watches its size.
vi.stubGlobal(
  'ResizeObserver',
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
)
vi.stubGlobal('matchMedia', (query: string) => ({
  matches: false,
  media: query,
  addEventListener: () => {},
  removeEventListener: () => {},
}))

/** Mounts a view with a seeded QueryClient, a memory router at `path`, a session with `rights`, toasts and confirmations. */
export async function mountView(
  component: Component,
  options: {
    path?: string
    routes?: { path: string; name: string }[]
    rights?: Record<string, string>
    seed?: (queryClient: QueryClient) => void
    props?: Record<string, unknown>
    info?: Record<string, unknown>
  } = {},
) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  options.seed?.(queryClient)
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      ...(options.routes ?? []).map((r) => ({ ...r, component: { template: '<div />' } })),
      { path: '/:any(.*)*', name: 'any', component: { template: '<div />' } },
    ],
  })
  await router.push(options.path ?? '/')
  const pinia = createPinia()
  setActivePinia(pinia)
  const session = useSession()
  session.set(
    {
      id: 'u1',
      username: 'ops',
      displayName: 'Ops',
      isAdmin: false,
      rights: (options.rights ?? { Repositories: 'Manage', KnowledgeBase: 'Edit' }) as never,
      isTotpEnabled: false,
      designId: null,
      passkeyCount: 0,
    },
    null,
  )
  session.info = { identity: 'test', repositories: true, ...(options.info ?? {}) } as never
  const page = mountWithUi(
    { render: () => h('div', [h(Toast), h(ConfirmDialog), h(component, options.props ?? {})]) },
    {
      attachTo: document.body,
      global: {
        plugins: [
          [PrimeVue, { unstyled: true }],
          ToastService,
          ConfirmationService,
          [VueQueryPlugin, { queryClient }],
          router,
          pinia,
        ],
        stubs: { teleport: true, RouterLink: { template: '<a><slot /></a>' } },
      },
    },
  )
  await flushPromises()
  return { page, router, queryClient }
}

/** Clicks the first button whose text is `label`. */
export async function click(page: ReturnType<typeof mountWithUi>, label: string) {
  const button = page.findAll('button').find((b) => b.text().trim() === label)
  if (!button)
    throw new Error(
      `No button "${label}" in: ${page
        .findAll('button')
        .map((b) => b.text())
        .join(' | ')}`,
    )
  await button.trigger('click')
  await flushPromises()
}
