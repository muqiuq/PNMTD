import { beforeEach, describe, expect, it, vi } from 'vitest'
import { repositoriesApi, type RepositoryFile, type RepositoryTree } from '@/api/repositories'
import RepositoryBrowser from './RepositoryBrowser.vue'
import { commit, detail, mountView, repoId } from './repositoriesTest'

/**
 * The browser (docs/git-repositories-plan.md §6): a folder with its entries (folders first as the server sends them), linked files
 * with their page, others with Create page; the README below; a Markdown file with its images from the copy at its commit; an LFS
 * pointer named; nothing before the first fetch.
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

const readme: RepositoryFile = {
  repositoryId: repoId,
  path: 'docs/README.md',
  name: 'README.md',
  kind: 'Markdown',
  size: 40,
  commit,
  text: '# Docs\n\n![map](images/net.png) and [VPN](vpn.md)',
  target: null,
  page: null,
  lastCommit: null,
  title: 'Docs',
  frontMatterSummary: null,
  frontMatterTags: [],
  linkedFiles: [{ path: 'docs/vpn.md', number: 42 }],
}
const tree: RepositoryTree = {
  repositoryId: repoId,
  repositoryName: 'Network docs',
  path: 'docs',
  commit,
  branch: 'main',
  fetchedAt: '2026-11-29T09:00:00Z',
  entries: [
    { name: 'images', path: 'docs/images', kind: 'Folder', size: null, markdown: false, page: null },
    { name: 'firewall.md', path: 'docs/firewall.md', kind: 'File', size: 2700, markdown: true, page: null },
    {
      name: 'vpn.md',
      path: 'docs/vpn.md',
      kind: 'File',
      size: 4100,
      markdown: true,
      page: { number: 42, title: 'VPN setup', archived: false },
    },
    { name: 'backup.sh', path: 'docs/backup.sh', kind: 'File', size: 1200, markdown: false, page: null },
  ],
  readme,
}

async function open(props: { path: string; blob: boolean }, repository = detail()) {
  return mountView(RepositoryBrowser, { props: { repository, ...props } })
}

describe('the repository browser', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('lists a folder, with linked files’ pages, Create page for the others, and the README below', async () => {
    api.tree.mockResolvedValue(tree)
    const { page } = await open({ path: 'docs', blob: false })
    expect(api.tree).toHaveBeenCalledWith(repoId, 'docs')
    const rows = page.findAll('[data-test="repository-entries"] li').map((r) => r.text())
    expect(rows[0]).toBe('..')
    expect(rows[1]).toContain('images')
    expect(rows[2]).toContain('firewall.md')
    expect(rows[2]).toContain('Create page')
    expect(rows[3]).toContain('KB-42 VPN setup')
    expect(rows[3]).not.toContain('Create page')
    expect(rows[4]).toContain('backup.sh')
    expect(rows[4]).not.toContain('Create page')
    // The README's image from the copy at the tree's commit; its link to a linked file leads to the page.
    expect(page.find('img').attributes('src')).toBe(`/api/v1/repositories/${repoId}/raw/${commit}/docs/images/net.png`)
    page.unmount()
  })

  it('shows no Create page without Knowledge base: Edit', async () => {
    api.tree.mockResolvedValue(tree)
    const { page } = await mountView(RepositoryBrowser, {
      props: { repository: detail(), path: 'docs', blob: false },
      rights: { Repositories: 'View', KnowledgeBase: 'View' },
    })
    expect(page.text()).not.toContain('Create page')
    page.unmount()
  })

  it('renders a Markdown file with Create page, and names an LFS pointer', async () => {
    api.file.mockResolvedValueOnce({ ...readme, path: 'docs/firewall.md', name: 'firewall.md', linkedFiles: [] })
    const { page } = await open({ path: 'docs/firewall.md', blob: true })
    const file = page.find('[data-test="repository-file"]')
    expect(file.find('h1').text()).toBe('Docs')
    expect(file.find('[data-test="file-create-page"]').exists()).toBe(true)
    expect(file.find('[data-test="file-download"]').attributes('href')).toBe(
      `/api/v1/repositories/${repoId}/raw/${commit}/docs/firewall.md`,
    )
    page.unmount()

    api.file.mockResolvedValueOnce({ ...readme, path: 'big.iso', name: 'big.iso', kind: 'LfsPointer', text: null })
    const lfs = await open({ path: 'big.iso', blob: true })
    expect(lfs.page.text()).toContain('Stored in Git LFS: not in PNMT')
    lfs.page.unmount()
  })

  it('says nothing is fetched yet before the first fetch', async () => {
    const { page } = await open({ path: '', blob: false }, detail({ headCommit: null, state: 'Ready' }))
    expect(page.text()).toContain('Not fetched yet.')
    expect(api.tree).not.toHaveBeenCalled()
    page.unmount()
  })
})
