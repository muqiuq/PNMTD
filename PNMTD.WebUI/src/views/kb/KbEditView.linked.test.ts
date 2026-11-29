import { flushPromises } from '@vue/test-utils'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { kbApi, type KbPage } from '@/api/kb'
import MarkdownEditor from '@/components/markdown/MarkdownEditor.vue'
import { click, commit, mountView, repoId } from '@/views/admin/repositories/repositoriesTest'
import KbEditView from './KbEditView.vue'

/**
 * *Edit details* of a linked page (docs/git-repositories-plan.md §7.4): the title is shown, not entered, the content is read, not
 * edited, and the details save with the title and content as they are.
 */
vi.mock('@/api/kb', async (original) => {
  const actual = await original<typeof import('@/api/kb')>()
  return {
    ...actual,
    kbApi: Object.fromEntries(Object.keys(actual.kbApi).map((k) => [k, vi.fn()])) as unknown as typeof actual.kbApi,
  }
})
const api = vi.mocked(kbApi)

const linkedPage = (): KbPage =>
  ({
    id: 'p1',
    number: 42,
    title: 'VPN setup for branch offices',
    summary: 'How the branch routers dial in',
    content: '# VPN setup for branch offices\n\nSee [the setup](../setup.md).',
    status: 'Published',
    tags: [{ name: 'vpn', source: 'Manual' }],
    links: [],
    sensitive: false,
    revision: 7,
    createdAt: '2026-11-29T08:00:00Z',
    createdByName: 'Ops',
    updatedAt: '2026-11-29T09:00:00Z',
    updatedByName: 'Network docs',
    archivedAt: null,
    archivedByName: null,
    views: 3,
    files: [],
    linkedFrom: [],
    linksTo: [],
    editing: [],
    aiTags: false,
    writtenWithAi: false,
    reactions: { likes: 0, likedByMe: false, uses: 0, people: 0, myLastUse: null, canUseAgainAt: null, recentUses: [] },
    source: {
      repositoryId: repoId,
      repositoryName: 'Network docs',
      path: 'docs/runbooks/vpn.md',
      branch: 'main',
      commit,
      state: 'Ok',
      message: null,
      fetchedAt: '2026-11-29T09:00:00Z',
      lastCommit: { sha: commit, subject: 'Fix the VPN steps', authorName: 'Jane Doe', date: '2026-11-27T10:00:00Z' },
      linkedFiles: [{ path: 'docs/setup.md', number: 43 }],
      available: true,
    },
  }) as unknown as KbPage

describe('editing a linked page’s details', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('shows the title and content read-only, and saves the details with both as read', async () => {
    const page = linkedPage()
    api.get.mockResolvedValue(page)
    api.editing.mockResolvedValue([])
    api.update.mockResolvedValue({
      page: { ...page, summary: 'Dial-in for branches', revision: 8 },
      askAiTags: false,
      sameTitle: [],
    })
    const { page: view, router } = await mountView(KbEditView, {
      path: '/kb/42/edit',
      routes: [
        { path: '/kb/:number/edit', name: 'kb-edit' },
        { path: '/kb/:number', name: 'kb-page' },
      ],
      rights: { KnowledgeBase: 'Edit', Repositories: 'View' },
    })
    await flushPromises()

    expect(view.find('[data-test="kb-linked-title"]').text()).toContain('VPN setup for branch offices')
    expect(view.find('[data-test="kb-linked-title"]').text()).toContain('from docs/runbooks/vpn.md')
    expect(view.find('input[aria-label="Title"]').exists()).toBe(false)
    expect(view.find('[data-test="kb-source"]').text()).toContain('Network docs')
    const content = view.find('[data-test="kb-linked-content"]')
    expect(content.find('h1').text()).toBe('VPN setup for branch offices')
    // Its relative link leads to the linked file's page (§8).
    expect(content.text()).toContain('the setup')
    // No editor: nothing to type the content into.
    expect(view.find('textarea.md-textarea, .monaco-editor, .milkdown').exists()).toBe(false)

    await view.find('#kb-summary').setValue('Dial-in for branches')
    await click(view, 'Save details')
    expect(api.update).toHaveBeenCalledTimes(1)
    const [id, request] = api.update.mock.calls[0]!
    expect(id).toBe('p1')
    expect(request).toMatchObject({
      title: 'VPN setup for branch offices',
      content: page.content,
      summary: 'Dial-in for branches',
      revision: 7,
      tags: ['vpn'],
    })
    expect(router.currentRoute.value.fullPath).toBe('/kb/42')
    view.unmount()
  })

  it('still edits an ordinary page with the editor: its text and save reach the request', async () => {
    const page = { ...linkedPage(), source: null } as KbPage
    api.get.mockResolvedValue(page)
    api.editing.mockResolvedValue([])
    api.update.mockResolvedValue({ page: { ...page, revision: 8 }, askAiTags: false, sameTitle: [] })
    const { page: view } = await mountView(KbEditView, {
      path: '/kb/42/edit',
      routes: [
        { path: '/kb/:number/edit', name: 'kb-edit' },
        { path: '/kb/:number', name: 'kb-page' },
      ],
      rights: { KnowledgeBase: 'Edit' },
    })
    await flushPromises()
    expect(view.find('input[aria-label="Title"]').exists()).toBe(true)
    expect(view.find('[data-test="kb-linked-title"]').exists()).toBe(false)
    const editor = view.findComponent(MarkdownEditor)
    expect(editor.props('mode')).toBe('page')
    expect(editor.props('baseRevision')).toBe(7)
    editor.vm.$emit('update:modelValue', 'New text')
    await flushPromises()
    expect(editor.props('modelValue')).toBe('New text')
    editor.vm.$emit('save', {
      markdown: 'New text',
      revision: 7,
      overwrite: false,
      acknowledgeCredentials: false,
      markSensitive: false,
    })
    await flushPromises()
    expect(api.update).toHaveBeenCalledWith(
      'p1',
      expect.objectContaining({ content: 'New text', title: page.title, revision: 7 }),
    )
    view.unmount()
  })
})
