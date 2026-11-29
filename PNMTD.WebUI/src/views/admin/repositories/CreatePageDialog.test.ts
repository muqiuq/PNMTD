import { flushPromises } from '@vue/test-utils'
import Select from 'primevue/select'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/api/client'
import { repositoriesApi, repositoryKeys, type RepositoryFile } from '@/api/repositories'
import CreatePageDialog from './CreatePageDialog.vue'
import { click, commit, mountView, repoId } from './repositoriesTest'

/**
 * *Create page* (docs/git-repositories-plan.md §7.2): the title is the file's and only shown, with where it came from; summary and tags
 * come from the front matter and can be changed; the page opens once made; already_linked names the page.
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

const file = (parts: Partial<RepositoryFile> = {}): RepositoryFile => ({
  repositoryId: repoId,
  path: 'docs/vpn.md',
  name: 'vpn.md',
  kind: 'Markdown',
  size: 4200,
  commit,
  text: '---\ndescription: How the branch routers dial in\ntags: [vpn, WireGuard]\n---\n# VPN setup for branch offices\n\nSteps.',
  target: null,
  page: null,
  lastCommit: null,
  title: 'VPN setup for branch offices',
  frontMatterSummary: 'How the branch routers dial in',
  frontMatterTags: ['vpn', 'WireGuard'],
  linkedFiles: [],
  ...parts,
})

async function open(f: RepositoryFile) {
  api.file.mockResolvedValue(f)
  return mountView(CreatePageDialog, {
    routes: [{ path: '/kb/:number', name: 'kb-page' }],
    props: { repositoryId: repoId, path: f.path, visible: true },
    seed: (q) => q.setQueryData(repositoryKeys.file(repoId, f.path), f),
  })
}

describe('creating a page from a file', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('shows the title from the first heading, prefills summary and tags, and opens the new page', async () => {
    api.createPage.mockResolvedValue({ number: 42 } as never)
    const { page, router } = await open(file())
    const dialog = page.find('[data-test="create-page-dialog"]')
    expect(dialog.find('[data-test="create-page-title"]').text()).toContain('VPN setup for branch offices')
    expect(dialog.text()).toContain('From the first heading')
    // The title is no field.
    expect(dialog.find('input[aria-label="Title"]').exists()).toBe(false)
    expect((dialog.find('#cp-summary').element as HTMLTextAreaElement).value).toBe('How the branch routers dial in')
    expect(dialog.text()).toContain('#vpn')
    expect(dialog.text()).toContain('#wireguard')

    await dialog.find('#cp-tags').setValue('runbook')
    await dialog.find('#cp-tags').trigger('keydown', { key: 'Enter' })
    page.findComponent(Select).vm.$emit('update:modelValue', 'Draft')
    await flushPromises()
    await click(page, 'Create')
    expect(api.createPage).toHaveBeenCalledWith({
      repositoryId: repoId,
      path: 'docs/vpn.md',
      summary: 'How the branch routers dial in',
      tags: ['vpn', 'wireguard', 'runbook'],
      status: 'Draft',
    })
    expect(router.currentRoute.value.fullPath).toBe('/kb/42')
    page.unmount()
  })

  it('says the title is the file’s name without a heading, and names the page a file is linked to already', async () => {
    api.createPage.mockRejectedValue(
      new ApiError(409, { code: 'already_linked', detail: 'docs/notes.md is linked to KB-7 already.' }),
    )
    const { page } = await open(
      file({
        path: 'docs/notes.md',
        name: 'notes.md',
        text: 'no heading',
        title: 'Notes',
        frontMatterSummary: null,
        frontMatterTags: [],
      }),
    )
    expect(page.text()).toContain('From the file’s name')
    await click(page, 'Create')
    expect(page.text()).toContain('linked to KB-7 already')
    page.unmount()
  })
})
