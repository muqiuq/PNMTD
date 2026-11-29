<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import RadioButton from 'primevue/radiobutton'
import Select from 'primevue/select'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import {
  accessLabel,
  deployKeyHint,
  intervalLabel,
  repositoriesApi,
  repositoryKeys,
  skipTlsWarning,
  suggestName,
  urlKind,
  type RepositoryAccess,
  type RepositoryDetail,
  type RepositoryTestResult,
} from '@/api/repositories'
import CopyField from '@/components/CopyField.vue'
import PageHeader from '@/components/PageHeader.vue'
import { useActions } from '@/composables/useActions'
import TestResult from './TestResult.vue'

/**
 * Adding a repository (docs/git-repositories-plan.md §5.1): the URL, a name, the access and, for HTTPS, whether to skip certificate
 * verification (a warning confirmed once more). *Next* stores it, *Not tested yet*: for SSH the git service makes its key pair, shown
 * here to add as a read-only deploy key. *Test* reads the remote: an unknown host key is trusted here; on success the branch, the
 * interval and *Fetch automatically* are picked, and *Add* starts the first fetch. Leaving before, the repository stays in the list,
 * not tested.
 */
const router = useRouter()
const queryClient = useQueryClient()
const { run, done, ask, notify } = useActions()

const list = useQuery({ queryKey: repositoryKeys.list, queryFn: repositoriesApi.list })
const choices = computed(() => list.data.value?.fetchMinuteChoices ?? [5, 15, 30, 60, 180, 360, 720, 1440, 10080])
const intervalOptions = computed(() => choices.value.map((m) => ({ label: intervalLabel(m), value: m })))

const url = ref('')
const name = ref('')
const nameTouched = ref(false)
const access = ref<RepositoryAccess>('SshKey')
const username = ref('')
const password = ref('')
const skipTls = ref(false)
const errors = ref<Record<string, string>>({})
const creating = ref(false)

const kind = computed(() => urlKind(url.value))
const isHttps = computed(() => kind.value.kind === 'https')
const accessOptions = computed<RepositoryAccess[]>(() =>
  kind.value.kind === 'ssh' ? ['SshKey'] : kind.value.kind === 'https' ? ['HttpsPublic', 'HttpsBasic'] : [],
)
watch(kind, (k) => {
  if (k.kind === 'ssh') access.value = 'SshKey'
  else if (k.kind === 'https' && access.value === 'SshKey') access.value = 'HttpsPublic'
  if (k.kind !== 'https') skipTls.value = false
})
watch(url, (u) => {
  if (!nameTouched.value) name.value = suggestName(u)
})
const urlError = computed(() => errors.value.url ?? (kind.value.kind === 'invalid' ? kind.value.reason : null))
const canNext = computed(
  () =>
    (kind.value.kind === 'ssh' || kind.value.kind === 'https') &&
    name.value.trim().length > 0 &&
    (access.value !== 'HttpsBasic' || (username.value.trim() && password.value)),
)

async function setSkipTls(on: boolean) {
  if (!on) {
    skipTls.value = false
    return
  }
  if (await ask('Skip certificate verification?', skipTlsWarning(access.value), 'Skip verification')) {
    skipTls.value = true
  }
}

// --- after Next: the repository, its key, the test -------------------------------------------------
const repository = ref<RepositoryDetail | null>(null)
const result = ref<RepositoryTestResult | null>(null)
const testing = ref(false)
const branch = ref<string | null>(null)
const fetchMinutes = ref<number>(1440)
const autoFetch = ref(true)
const adding = ref(false)
watch(
  () => list.data.value?.defaultFetchMinutes,
  (d) => {
    if (d && !repository.value) fetchMinutes.value = d
  },
  { immediate: true },
)
const branchOptions = computed(() => (result.value?.branches ?? []).map((b) => ({ label: b.name, value: b.name })))

async function next() {
  errors.value = {}
  creating.value = true
  try {
    repository.value = await repositoriesApi.create({
      name: name.value.trim(),
      url: url.value.trim(),
      access: access.value,
      username: access.value === 'HttpsBasic' ? username.value.trim() : null,
      password: access.value === 'HttpsBasic' ? password.value : null,
      skipTlsVerify: isHttps.value && skipTls.value,
    })
    password.value = ''
    await queryClient.invalidateQueries({ queryKey: repositoryKeys.all })
    // Without a key to add, the test can run at once.
    if (repository.value.access !== 'SshKey') await test()
  } catch (e) {
    if (e instanceof ApiError && e.code === 'validation_failed') {
      errors.value = Object.fromEntries(Object.entries(e.errors).map(([k, v]) => [k.toLowerCase(), v[0] ?? '']))
      if (!Object.keys(errors.value).length) notify.error(e, 'Not added')
    } else if (e instanceof ApiError && e.code === 'duplicate_name') {
      errors.value = { name: e.message }
    } else if (e instanceof ApiError && e.code === 'host_not_allowed') {
      errors.value = { url: e.message }
    } else {
      notify.error(e, 'Not added')
    }
  } finally {
    creating.value = false
  }
}

async function test() {
  if (!repository.value) return
  testing.value = true
  try {
    const r = await repositoriesApi.test(repository.value.id)
    result.value = r
    repository.value = r.repository
    if (r.ok) branch.value = r.repository.branch ?? r.defaultBranch ?? r.branches[0]?.name ?? null
  } catch (e) {
    notify.error(e, 'Not tested')
  } finally {
    testing.value = false
  }
}

/** certificate_invalid: verification off for this repository, after the warning, then test again. */
async function skipTlsAfterTest() {
  const r = repository.value!
  if (!(await ask('Skip certificate verification?', skipTlsWarning(r.access), 'Skip verification'))) return
  const updated = await run(
    () =>
      repositoriesApi.update(r.id, {
        name: r.name,
        branch: r.branch,
        fetchMinutes: fetchMinutes.value,
        autoFetch: autoFetch.value,
        skipTlsVerify: true,
      }),
    { success: 'Certificate verification off for this repository' },
  )
  if (updated) {
    repository.value = updated
    await test()
  }
}

/** redirected: this repository goes, and the form starts again with the address the host named. */
async function startOver(redirected: string) {
  const r = repository.value!
  if (!(await done(() => repositoriesApi.remove(r.id), { invalidate: [repositoryKeys.all] }))) return
  repository.value = null
  result.value = null
  url.value = redirected
}

async function add() {
  const r = repository.value!
  adding.value = true
  try {
    const updated = await repositoriesApi.update(r.id, {
      name: r.name,
      branch: branch.value,
      fetchMinutes: fetchMinutes.value,
      autoFetch: autoFetch.value,
      skipTlsVerify: r.skipTlsVerify,
    })
    await repositoriesApi.fetch(updated.id)
    await queryClient.invalidateQueries({ queryKey: repositoryKeys.all })
    notify.success(`${updated.name} added`, 'The first fetch is running.')
    await router.push({ name: 'repository', params: { id: updated.id } })
  } catch (e) {
    notify.error(e, 'Not added')
  } finally {
    adding.value = false
  }
}
</script>

<template>
  <div class="page narrow-page">
    <PageHeader
      title="Add a git repository"
      :crumbs="[{ label: 'Admin' }, { label: 'Git repositories', to: { name: 'repositories' } }]"
    />

    <section class="panel" aria-labelledby="repo-form-title">
      <div id="repo-form-title" class="panel-header">Repository</div>
      <div class="panel-body form">
        <div class="field">
          <label for="repo-url">URL</label>
          <InputText
            id="repo-url"
            v-model="url"
            :disabled="!!repository"
            :invalid="!!urlError"
            placeholder="git@git.example.com:infra/network-docs.git"
            data-test="repo-url"
            fluid
          />
          <small v-if="urlError" class="field-error">{{ urlError }}</small>
          <small v-else class="muted"
            >ssh://…, user@host:path or https://…, without a user name or password in it.</small
          >
        </div>
        <div class="field">
          <label for="repo-name">Name</label>
          <InputText
            id="repo-name"
            v-model="name"
            :disabled="!!repository"
            :invalid="!!errors.name"
            maxlength="80"
            data-test="repo-name"
            fluid
            @input="nameTouched = true"
          />
          <small v-if="errors.name" class="field-error">{{ errors.name }}</small>
        </div>
        <div v-if="accessOptions.length" class="field">
          <span class="label">Access</span>
          <div class="options" role="radiogroup" aria-label="Access">
            <label v-for="a in accessOptions" :key="a" class="option">
              <RadioButton v-model="access" :value="a" :disabled="!!repository" :input-id="`repo-access-${a}`" />
              <span
                >{{ accessLabel[a]
                }}<span v-if="a === 'SshKey'" class="muted"> · a key pair made for this repository</span></span
              >
            </label>
          </div>
        </div>
        <template v-if="access === 'HttpsBasic' && !repository">
          <div class="field">
            <label for="repo-user">User name</label>
            <InputText id="repo-user" v-model="username" autocomplete="off" data-test="repo-user" fluid />
          </div>
          <div class="field">
            <label for="repo-password">Password or token</label>
            <Password
              v-model="password"
              input-id="repo-password"
              :feedback="false"
              toggle-mask
              autocomplete="new-password"
              data-test="repo-password"
              fluid
            />
            <small class="muted"
              >GitHub, GitLab, Gitea and Bitbucket want a token as the password, read-only. It is kept by the git
              service and never shown again.</small
            >
          </div>
        </template>
        <div v-if="isHttps" class="field switch">
          <ToggleSwitch
            :model-value="skipTls"
            input-id="repo-skip-tls"
            :disabled="!!repository"
            data-test="repo-skip-tls"
            @update:model-value="(v: boolean) => setSkipTls(v)"
          />
          <label for="repo-skip-tls">Skip certificate verification</label>
        </div>
        <Message v-if="isHttps && skipTls" severity="warn" :closable="false">{{ skipTlsWarning(access) }}</Message>
        <Message severity="secondary" :closable="false" class="note">
          Everyone with Repositories: View can read every file of this repository.
        </Message>
        <div v-if="!repository" class="buttons">
          <Button label="Cancel" severity="secondary" text @click="router.push({ name: 'repositories' })" />
          <Button label="Next" :disabled="!canNext" :loading="creating" data-test="repo-next" @click="next" />
        </div>
      </div>
    </section>

    <section v-if="repository?.access === 'SshKey'" class="panel" aria-labelledby="repo-key-title">
      <div id="repo-key-title" class="panel-header">Add this key to the repository as a read-only deploy key</div>
      <div class="panel-body">
        <CopyField :value="repository.publicKey ?? ''" label="The public key" data-test="repo-public-key" />
        <p class="muted mono">{{ repository.keyFingerprint }}</p>
        <p>{{ deployKeyHint(repository.host) }}</p>
        <p class="muted">Leave write access off: PNMT only reads.</p>
      </div>
    </section>

    <section v-if="repository" class="panel" aria-labelledby="repo-test-title">
      <div id="repo-test-title" class="panel-header">Test</div>
      <div class="panel-body form">
        <div class="buttons start">
          <Button
            :label="result ? 'Test again' : 'Test'"
            icon="pi pi-play"
            :loading="testing"
            data-test="repo-test"
            @click="test"
          />
        </div>
        <TestResult
          v-if="result"
          :result="result"
          :repository="repository"
          can-manage
          allow-start-over
          @changed="(r) => (repository = r)"
          @retest="test"
          @skip-tls="skipTlsAfterTest"
          @start-over="startOver"
        />
        <template v-if="result?.ok">
          <div class="field">
            <label for="repo-branch">Branch</label>
            <Select
              v-model="branch"
              :options="branchOptions"
              option-label="label"
              option-value="value"
              input-id="repo-branch"
              filter
              data-test="repo-branch"
            />
          </div>
          <div class="field">
            <label for="repo-interval">Fetch every</label>
            <Select
              v-model="fetchMinutes"
              :options="intervalOptions"
              option-label="label"
              option-value="value"
              input-id="repo-interval"
              data-test="repo-interval"
            />
          </div>
          <div class="field switch">
            <ToggleSwitch v-model="autoFetch" input-id="repo-auto" />
            <label for="repo-auto">Fetch automatically</label>
          </div>
          <div class="buttons">
            <Button label="Later" severity="secondary" text @click="router.push({ name: 'repositories' })" />
            <Button label="Add" :disabled="!branch" :loading="adding" data-test="repo-add" @click="add" />
          </div>
        </template>
        <p v-else class="muted">
          Leaving now keeps the repository in the list as <em>Not tested yet</em>; its settings can test it later.
        </p>
      </div>
    </section>
  </div>
</template>

<style scoped>
.narrow-page {
  max-width: 52rem;
}

.form {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.field {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.field.switch {
  flex-direction: row;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.label,
.field > label {
  font-weight: 500;
}

.options {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.option {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.buttons {
  display: flex;
  justify-content: flex-end;
  gap: var(--pnmt-space-2);
}

.buttons.start {
  justify-content: flex-start;
}

.field-error {
  color: var(--p-red-600, #b91c1c);
}

.note {
  font-size: 0.857rem;
}
</style>
