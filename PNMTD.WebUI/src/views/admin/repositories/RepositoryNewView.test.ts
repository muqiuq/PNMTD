import { flushPromises } from '@vue/test-utils'
import Password from 'primevue/password'
import RadioButton from 'primevue/radiobutton'
import Select from 'primevue/select'
import ToggleSwitch from 'primevue/toggleswitch'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { repositoriesApi, repositoryKeys, type RepositoryTestResult } from '@/api/repositories'
import RepositoryNewView from './RepositoryNewView.vue'
import { click, detail, list, mountView, repoId } from './repositoriesTest'

/**
 * Adding a repository (docs/git-repositories-plan.md §5.1): the access follows the URL; SSH shows its key after Next; an unknown host
 * key is trusted and tested again; a passing test offers the branch and the interval, and Add saves them and starts the first fetch.
 * HTTPS can skip certificate verification only after the warning.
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

const created = detail({ state: 'NotTested', branch: null, headCommit: null, lastSuccessAt: null, linkedPages: 0 })
const testResult = (parts: Partial<RepositoryTestResult>): RepositoryTestResult => ({
  ok: false,
  error: null,
  message: null,
  defaultBranch: null,
  branches: [],
  hostKey: null,
  redirectedTo: null,
  repository: created,
  ...parts,
})

async function open() {
  api.list.mockResolvedValue(list([]))
  return mountView(RepositoryNewView, {
    routes: [
      { path: '/admin/repositories/:id/:tab?', name: 'repository' },
      { path: '/admin/repositories', name: 'repositories' },
    ],
    seed: (q) => q.setQueryData(repositoryKeys.list, list([])),
  })
}

describe('adding a repository', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    document.body.innerHTML = ''
  })

  it('offers the access the URL allows, suggests a name, and refuses what isn’t allowed', async () => {
    const { page } = await open()
    const url = page.find('[data-test="repo-url"]')
    await url.setValue('git@git.example.com:infra/network-docs.git')
    expect((page.find('[data-test="repo-name"]').element as HTMLInputElement).value).toBe('Network docs')
    expect(page.findAllComponents(RadioButton)).toHaveLength(1)
    await url.setValue('https://gitlab.com/acme/runbooks.git')
    expect(page.findAllComponents(RadioButton)).toHaveLength(2)
    expect(page.text()).toContain('Skip certificate verification')
    await url.setValue('http://git.example.com/a.git')
    expect(page.text()).toContain('Plain http:// isn’t allowed')
    expect(page.find('[data-test="repo-next"]').attributes('disabled')).toBeDefined()
    page.unmount()
  })

  it('shows the key after Next, trusts an unknown host key, and adds with the branch and interval', async () => {
    api.create.mockResolvedValue(created)
    api.test
      .mockResolvedValueOnce(
        testResult({
          error: 'host_key_unknown',
          message: 'Host key verification failed.',
          hostKey: {
            host: 'git.example.com',
            key: 'ssh-ed25519 AAAAhost',
            fingerprint: 'SHA256:hostfp',
            pinnedFingerprint: null,
          },
        }),
      )
      .mockResolvedValueOnce(
        testResult({
          ok: true,
          defaultBranch: 'main',
          branches: [
            { name: 'docs', commit: 'b' },
            { name: 'main', commit: 'a' },
          ],
          repository: { ...created, state: 'Ready', branch: 'main', hostKeyFingerprint: 'SHA256:hostfp' },
        }),
      )
    api.trustHostKey.mockResolvedValue({ ...created, hostKeyFingerprint: 'SHA256:hostfp' })
    api.update.mockResolvedValue({ ...created, state: 'Ready', branch: 'main' })
    api.fetch.mockResolvedValue({ ...created, fetching: true })
    const { page, router } = await open()
    await page.find('[data-test="repo-url"]').setValue('git@git.example.com:infra/network-docs.git')
    await click(page, 'Next')
    expect(api.create).toHaveBeenCalledWith({
      name: 'Network docs',
      url: 'git@git.example.com:infra/network-docs.git',
      access: 'SshKey',
      username: null,
      password: null,
      skipTlsVerify: false,
    })
    expect(page.find('[data-test="repo-public-key"]').text()).toContain('ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExample')
    // SSH waits for the key to be added: no test yet.
    expect(api.test).not.toHaveBeenCalled()

    await click(page, 'Test')
    expect(page.find('[data-test="host-fingerprint"]').text()).toBe('SHA256:hostfp')
    await click(page, 'Trust this host key')
    expect(api.trustHostKey).toHaveBeenCalledWith(repoId, 'ssh-ed25519 AAAAhost')
    expect(api.test).toHaveBeenCalledTimes(2)
    expect(page.find('[data-test="test-ok"]').text()).toContain('main')

    const [branch, interval] = page.findAllComponents(Select)
    expect(branch!.props('modelValue')).toBe('main')
    expect(interval!.props('modelValue')).toBe(1440)
    branch!.vm.$emit('update:modelValue', 'docs')
    interval!.vm.$emit('update:modelValue', 60)
    await flushPromises()
    await click(page, 'Add')
    expect(api.update).toHaveBeenCalledWith(repoId, {
      name: 'Network docs',
      branch: 'docs',
      fetchMinutes: 60,
      autoFetch: true,
      skipTlsVerify: false,
    })
    expect(api.fetch).toHaveBeenCalledWith(repoId)
    expect(router.currentRoute.value.name).toBe('repository')
    page.unmount()
  })

  it('skips certificate verification only after the warning, and tests HTTPS at once', async () => {
    const basic = detail({
      access: 'HttpsBasic',
      url: 'https://git.lab.local/lab/configs.git',
      publicKey: null,
      state: 'NotTested',
    })
    api.create.mockResolvedValue({ ...basic, skipTlsVerify: true })
    api.test.mockResolvedValue(testResult({ error: 'auth_refused', message: 'HTTP 401', repository: basic }))
    const { page } = await open()
    await page.find('[data-test="repo-url"]').setValue('https://git.lab.local/lab/configs.git')
    page.findAllComponents(RadioButton)[1]!.vm.$emit('update:modelValue', 'HttpsBasic')
    await flushPromises()
    await page.find('[data-test="repo-user"]').setValue('pnmt')
    page.findComponent(Password).vm.$emit('update:modelValue', 'fixture-token')
    page.findComponent(ToggleSwitch).vm.$emit('update:modelValue', true)
    await flushPromises()
    // The warning names the password, and nothing changes until it is confirmed.
    expect(document.body.textContent).toContain('and read the password')
    expect(page.findComponent(ToggleSwitch).props('modelValue')).toBe(false)
    await click(page, 'Skip verification')
    expect(page.findComponent(ToggleSwitch).props('modelValue')).toBe(true)

    await click(page, 'Next')
    expect(api.create).toHaveBeenCalledWith(
      expect.objectContaining({
        access: 'HttpsBasic',
        username: 'pnmt',
        password: 'fixture-token',
        skipTlsVerify: true,
      }),
    )
    expect(api.test).toHaveBeenCalledTimes(1)
    expect(page.find('[data-test="test-failed"]').text()).toContain('refuses the user name or password')
    page.unmount()
  })
})
