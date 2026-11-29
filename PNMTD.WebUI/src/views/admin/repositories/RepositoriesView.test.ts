import { beforeEach, describe, expect, it, vi } from 'vitest'
import { repositoriesApi, repositoryKeys } from '@/api/repositories'
import RepositoriesView from './RepositoriesView.vue'
import { click, list, listItem, mountView } from './repositoriesTest'

/**
 * Admin → Git repositories (docs/git-repositories-plan.md §5.8): the volume's storage on top, the rows with their state, the
 * certificate warning, Cloning…, and Fetch now; a git service that doesn't answer, and a nearly full volume.
 */
vi.mock('@/api/repositories', async (original) => {
  const actual = await original<typeof import('@/api/repositories')>()
  return {
    ...actual,
    repositoriesApi: Object.fromEntries(
      Object.keys(actual.repositoriesApi).map((k) => [k, vi.fn()]),
    ) as unknown as typeof actual.repositoriesApi,
  }
})
const api = vi.mocked(repositoriesApi)

const items = [
  listItem(),
  listItem({
    id: 'b2',
    name: 'Lab configs',
    url: 'https://git.lab.local/lab/configs.git',
    host: 'git.lab.local',
    access: 'HttpsBasic',
    skipTlsVerify: true,
    state: 'Ready',
    fetching: true,
    headCommit: null,
    sizeBytes: null,
    linkedPages: 0,
  }),
  listItem({ id: 'c3', name: 'Vendor notes', state: 'Failing', lastError: 'The host refuses the key', failures: 4 }),
]

async function open(data = list(items), rights?: Record<string, string>) {
  api.list.mockResolvedValue(data)
  return mountView(RepositoriesView, {
    rights,
    routes: [{ path: '/admin/repositories/new', name: 'repository-new' }],
    seed: (q) => q.setQueryData(repositoryKeys.list, data),
  })
}

describe('the repositories list', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('shows the storage, a row per repository, Cloning… and the certificate warning', async () => {
    const { page } = await open()
    const storage = page.find('[data-test="repository-storage"]').text()
    expect(storage).toContain('1.40 GiB')
    expect(storage).toContain('3 repositories')
    expect(storage).toMatch(/37\.2 GiB\s+free\s+of 50\.0 GiB/)
    const rows = page.findAll('tbody tr').map((r) => r.text())
    expect(rows[0]).toContain('Network docs')
    expect(rows[0]).toContain('Up to date')
    expect(rows[1]).toContain('Cloning…')
    expect(rows[1]).toContain('Certificate not verified')
    expect(rows[2]).toContain('Failing')
    expect(rows[2]).toContain('The host refuses the key')
    expect(page.find('[data-test="service-down"]').exists()).toBe(false)
    expect(page.find('[data-test="repository-add"]').exists()).toBe(true)
    page.unmount()
  })

  it('fetches a repository now', async () => {
    api.fetch.mockResolvedValue({ ...items[0]!, fetching: true })
    const { page } = await open()
    await page.find('button[aria-label="Fetch Network docs now"]').trigger('click')
    expect(api.fetch).toHaveBeenCalledWith(items[0]!.id)
    page.unmount()
  })

  it('says when the git service doesn’t answer, or its volume is nearly full; Add only for Manage', async () => {
    const data = list(items, {
      serviceAvailable: false,
      storage: { usedBytes: 10, freeBytes: null, totalBytes: null, minFreeBytes: 2_147_483_648, low: true },
    })
    const { page } = await open(data, { Repositories: 'View' })
    expect(page.find('[data-test="service-down"]').text()).toContain("doesn't answer")
    expect(page.find('[data-test="storage-low"]').text()).toContain('432')
    expect(page.find('[data-test="repository-storage"]').text()).toContain('free space unknown')
    expect(page.find('[data-test="repository-add"]').exists()).toBe(false)
    // Nothing can be fetched while the git service is away.
    expect(page.find('button[aria-label="Fetch Network docs now"]').attributes('disabled')).toBeDefined()
    page.unmount()
  })

  it('shows an empty list with what a repository is for, and Add opens the wizard', async () => {
    const { page, router } = await open(list([]))
    expect(page.text()).toContain('No repository yet.')
    await click(page, 'Add')
    expect(router.currentRoute.value.name).toBe('repository-new')
    page.unmount()
  })
})
