<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import Select from 'primevue/select'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { kbNumber } from '@/api/kb'
import {
  accessLabel,
  deployKeyHint,
  intervalLabel,
  replaceKeyWarning,
  repositoriesApi,
  repositoryKeys,
  skipTlsWarning,
  type RepositoryDetail,
  type RepositoryTestResult,
} from '@/api/repositories'
import CopyField from '@/components/CopyField.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { formatAbsolute } from '@/format'
import TestResult from './TestResult.vue'

/**
 * A repository's settings (docs/git-repositories-plan.md §5.10): name, branch (from a *Test*), interval, *Fetch automatically*, and
 * for HTTPS *Skip certificate verification*; its credentials (*Replace key*, or a new user name and password), the pinned host key,
 * *Test*, and *Remove*, which unlinks its pages. Not the URL or the kind of access. Without Manage, the facts only.
 */
const props = defineProps<{ repository: RepositoryDetail; canManage: boolean }>()
const router = useRouter()
const queryClient = useQueryClient()
const { run, done, ask, notify } = useActions()

const list = useQuery({ queryKey: repositoryKeys.list, queryFn: repositoriesApi.list })
const choices = computed(() => list.data.value?.fetchMinuteChoices ?? [5, 15, 30, 60, 180, 360, 720, 1440, 10080])
const intervalOptions = computed(() => choices.value.map((m) => ({ label: intervalLabel(m), value: m })))

// The draft: its own copies of the repository's values (query data is read-only).
const name = ref('')
const branch = ref<string | null>(null)
const fetchMinutes = ref(1440)
const autoFetch = ref(true)
const skipTls = ref(false)
const nameError = ref<string | null>(null)
const saving = ref(false)
function reset(r: RepositoryDetail) {
  name.value = r.name
  branch.value = r.branch
  fetchMinutes.value = r.fetchMinutes
  autoFetch.value = r.autoFetch
  skipTls.value = r.skipTlsVerify
  nameError.value = null
}
watch(
  () => props.repository.id,
  () => reset(props.repository),
  { immediate: true },
)
const dirty = computed(
  () =>
    name.value.trim() !== props.repository.name ||
    branch.value !== props.repository.branch ||
    fetchMinutes.value !== props.repository.fetchMinutes ||
    autoFetch.value !== props.repository.autoFetch ||
    skipTls.value !== props.repository.skipTlsVerify,
)
const https = computed(() => props.repository.access !== 'SshKey')

const result = ref<RepositoryTestResult | null>(null)
const testing = ref(false)
const branchOptions = computed(() => {
  const names = new Set((result.value?.branches ?? []).map((b) => b.name))
  if (props.repository.branch) names.add(props.repository.branch)
  return [...names].sort().map((b) => ({ label: b, value: b }))
})

function store(updated: RepositoryDetail) {
  queryClient.setQueryData(repositoryKeys.detail(updated.id), updated)
  void queryClient.invalidateQueries({ queryKey: repositoryKeys.all })
}

async function setSkipTls(on: boolean) {
  if (
    on &&
    !(await ask('Skip certificate verification?', skipTlsWarning(props.repository.access), 'Skip verification'))
  ) {
    return
  }
  skipTls.value = on
}

async function save() {
  const r = props.repository
  saving.value = true
  nameError.value = null
  try {
    const branchChanged = branch.value !== r.branch && r.branch !== null
    const updated = await repositoriesApi.update(r.id, {
      name: name.value.trim(),
      branch: branch.value,
      fetchMinutes: fetchMinutes.value,
      autoFetch: autoFetch.value,
      skipTlsVerify: https.value && skipTls.value,
    })
    store(updated)
    reset(updated)
    notify.success('Saved', branchChanged ? `Fetching ${updated.branch} now.` : undefined)
  } catch (e) {
    if (e instanceof ApiError && (e.code === 'duplicate_name' || e.field('name'))) {
      nameError.value = e.field('name') ?? e.message
    } else {
      notify.error(e, 'Not saved')
    }
  } finally {
    saving.value = false
  }
}

async function test() {
  testing.value = true
  try {
    result.value = await repositoriesApi.test(props.repository.id)
    store(result.value.repository)
  } catch (e) {
    notify.error(e, 'Not tested')
  } finally {
    testing.value = false
  }
}

async function skipTlsAfterTest() {
  const r = props.repository
  if (!(await ask('Skip certificate verification?', skipTlsWarning(r.access), 'Skip verification'))) return
  const updated = await run(
    () =>
      repositoriesApi.update(r.id, {
        name: r.name,
        branch: r.branch,
        fetchMinutes: r.fetchMinutes,
        autoFetch: r.autoFetch,
        skipTlsVerify: true,
      }),
    { success: 'Certificate verification off for this repository' },
  )
  if (updated) {
    store(updated)
    reset(updated)
    await test()
  }
}

// --- credentials ---------------------------------------------------------------------------------
const replacing = ref(false)
async function replaceKey() {
  const old = props.repository.keyFingerprint
  if (!(await ask('Replace the key?', replaceKeyWarning, 'Replace key'))) return
  replacing.value = true
  try {
    const updated = await run(() => repositoriesApi.replaceCredentials(props.repository.id), {
      success: 'A new key',
    })
    if (updated) {
      store(updated)
      notify.info('Add the new key on the host', old ? `Remove the old one there too (${old}).` : undefined)
    }
  } finally {
    replacing.value = false
  }
}
const newUser = ref('')
const newPassword = ref('')
watch(
  () => props.repository.username,
  (u) => (newUser.value = u ?? ''),
  { immediate: true },
)
async function replacePassword() {
  replacing.value = true
  try {
    const updated = await run(
      () => repositoriesApi.replaceCredentials(props.repository.id, newUser.value.trim(), newPassword.value),
      { success: 'New user name and password kept by the git service' },
    )
    if (updated) {
      newPassword.value = ''
      store(updated)
    }
  } finally {
    replacing.value = false
  }
}

// --- removing ------------------------------------------------------------------------------------
const removing = ref(false)
const pages = useQuery({
  queryKey: computed(() => repositoryKeys.pages(props.repository.id)),
  queryFn: () => repositoriesApi.pages(props.repository.id),
  enabled: removing,
})
async function remove() {
  const r = props.repository
  const ok = await done(() => repositoriesApi.remove(r.id), {
    success: `${r.name} removed`,
    invalidate: [repositoryKeys.all, ['kb']],
  })
  if (ok) {
    removing.value = false
    queryClient.removeQueries({ queryKey: repositoryKeys.detail(r.id) })
    await router.push({ name: 'repositories' })
  }
}
</script>

<template>
  <div class="settings">
    <section class="panel" aria-labelledby="rs-settings-title">
      <div id="rs-settings-title" class="panel-header">Settings</div>
      <div class="panel-body form">
        <dl class="facts">
          <dt>URL</dt>
          <dd class="mono">{{ repository.url }}</dd>
          <dt>Access</dt>
          <dd>{{ accessLabel[repository.access] }}</dd>
          <dt>Added</dt>
          <dd>
            {{ formatAbsolute(repository.createdAt)
            }}<span v-if="repository.createdByName"> · {{ repository.createdByName }}</span>
          </dd>
        </dl>
        <template v-if="canManage">
          <div class="field">
            <label for="rs-name">Name</label>
            <InputText id="rs-name" v-model="name" maxlength="80" :invalid="!!nameError" />
            <small v-if="nameError" class="field-error">{{ nameError }}</small>
          </div>
          <div class="field">
            <label for="rs-branch">Branch</label>
            <Select
              v-model="branch"
              :options="branchOptions"
              option-label="label"
              option-value="value"
              input-id="rs-branch"
              filter
              placeholder="Test to list the branches"
            />
            <small class="muted">Test lists the branches. A new branch is fetched at once; its pages follow it.</small>
          </div>
          <div class="field">
            <label for="rs-interval">Fetch every</label>
            <Select
              v-model="fetchMinutes"
              :options="intervalOptions"
              option-label="label"
              option-value="value"
              input-id="rs-interval"
            />
          </div>
          <div class="field switch">
            <ToggleSwitch v-model="autoFetch" input-id="rs-auto" />
            <label for="rs-auto">Fetch automatically</label>
            <span class="muted small">Off: only <em>Fetch now</em> fetches.</span>
          </div>
          <div v-if="https" class="field switch">
            <ToggleSwitch
              :model-value="skipTls"
              input-id="rs-skip-tls"
              @update:model-value="(v: boolean) => setSkipTls(v)"
            />
            <label for="rs-skip-tls">Skip certificate verification</label>
          </div>
          <Message v-if="https && skipTls" severity="warn" :closable="false">{{
            skipTlsWarning(repository.access)
          }}</Message>
          <div class="buttons">
            <Button label="Discard" severity="secondary" text :disabled="!dirty" @click="reset(repository)" />
            <Button
              label="Save"
              :disabled="!dirty || !name.trim()"
              :loading="saving"
              data-test="rs-save"
              @click="save"
            />
          </div>
        </template>
        <dl v-else class="facts">
          <dt>Branch</dt>
          <dd class="mono">{{ repository.branch ?? '–' }}</dd>
          <dt>Fetch every</dt>
          <dd>{{ intervalLabel(repository.fetchMinutes) }}{{ repository.autoFetch ? '' : ' · only by Fetch now' }}</dd>
          <template v-if="https">
            <dt>Certificate</dt>
            <dd>{{ repository.skipTlsVerify ? 'Not verified' : 'Verified' }}</dd>
          </template>
        </dl>
      </div>
    </section>

    <section class="panel" aria-labelledby="rs-credentials-title">
      <div id="rs-credentials-title" class="panel-header">Credentials</div>
      <div class="panel-body form">
        <template v-if="repository.access === 'SshKey'">
          <CopyField :value="repository.publicKey ?? ''" label="The public key" />
          <p class="muted">
            <span class="mono">{{ repository.keyFingerprint }}</span>
            <template v-if="repository.keyCreatedAt">
              · made <RelativeTime :value="repository.keyCreatedAt"
            /></template>
          </p>
          <p class="muted small">{{ deployKeyHint(repository.host) }} Read-only.</p>
          <dl class="facts">
            <dt>Host key</dt>
            <dd class="mono">{{ repository.hostKeyFingerprint ?? 'None trusted yet: Test shows the host’s.' }}</dd>
          </dl>
          <div v-if="canManage">
            <Button
              label="Replace key…"
              icon="pi pi-refresh"
              size="small"
              outlined
              :loading="replacing"
              @click="replaceKey"
            />
          </div>
        </template>
        <template v-else-if="repository.access === 'HttpsBasic'">
          <dl class="facts">
            <dt>User name</dt>
            <dd class="mono">{{ repository.username }}</dd>
            <dt>Password</dt>
            <dd>
              {{
                repository.passwordSet ? 'Set, kept by the git service' : 'Gone from the git service: enter it again'
              }}
            </dd>
          </dl>
          <template v-if="canManage">
            <div class="field">
              <label for="rs-user">New user name</label>
              <InputText id="rs-user" v-model="newUser" autocomplete="off" />
            </div>
            <div class="field">
              <label for="rs-password">New password or token</label>
              <Password
                v-model="newPassword"
                input-id="rs-password"
                :feedback="false"
                toggle-mask
                autocomplete="new-password"
              />
            </div>
            <div>
              <Button
                label="Replace"
                size="small"
                outlined
                :disabled="!newUser.trim() || !newPassword"
                :loading="replacing"
                @click="replacePassword"
              />
            </div>
          </template>
        </template>
        <p v-else class="muted">Public: no credentials.</p>
      </div>
    </section>

    <section v-if="canManage" class="panel" aria-labelledby="rs-test-title">
      <div id="rs-test-title" class="panel-header">Test</div>
      <div class="panel-body form">
        <div>
          <Button label="Test" icon="pi pi-play" size="small" :loading="testing" data-test="rs-test" @click="test" />
        </div>
        <TestResult
          v-if="result"
          :result="result"
          :repository="repository"
          can-manage
          @changed="store"
          @retest="test"
          @skip-tls="skipTlsAfterTest"
        />
      </div>
    </section>

    <section v-if="canManage" class="panel danger-zone" aria-labelledby="rs-remove-title">
      <div id="rs-remove-title" class="panel-header">Remove</div>
      <div class="panel-body">
        <p class="muted">
          Its linked pages are unlinked and keep their title and text; the git service deletes the copy and the
          credentials.
        </p>
        <Button label="Remove…" icon="pi pi-trash" severity="danger" size="small" outlined @click="removing = true" />
      </div>
    </section>

    <Dialog v-model:visible="removing" modal :header="`Remove ${repository.name}?`" :style="{ width: '32rem' }">
      <p v-if="pages.data.value?.length">
        Its {{ pages.data.value.length }} linked {{ pages.data.value.length === 1 ? 'page is' : 'pages are' }} unlinked:
        each keeps its title and text and becomes editable here.
      </p>
      <ul v-if="pages.data.value?.length" class="pages">
        <li v-for="p in pages.data.value" :key="p.id">
          <span class="mono">{{ kbNumber(p.number) }}</span> {{ p.title }}
          <span class="muted mono small">{{ p.path }}</span>
        </li>
      </ul>
      <p>The git service deletes the copy and the credentials.</p>
      <Message severity="warn" :closable="false">
        Remove the
        {{ repository.access === 'SshKey' ? 'deploy key' : repository.access === 'HttpsBasic' ? 'token' : 'access' }} on
        the host too.
      </Message>
      <template #footer>
        <Button label="Cancel" severity="secondary" text @click="removing = false" />
        <Button label="Remove" severity="danger" data-test="rs-remove" @click="remove" />
      </template>
    </Dialog>
  </div>
</template>

<style scoped>
.settings {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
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

.field > label {
  font-weight: 500;
}

.facts {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: var(--pnmt-space-1) var(--pnmt-space-3);
  margin: 0;
}

.facts dt {
  color: var(--pnmt-muted);
}

.facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}

.buttons {
  display: flex;
  justify-content: flex-end;
  gap: var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}

.field-error {
  color: var(--p-red-600, #b91c1c);
}

.pages {
  margin: 0 0 var(--pnmt-space-2);
  padding-left: 1.2em;
}
</style>
