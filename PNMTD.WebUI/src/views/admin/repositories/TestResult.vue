<script setup lang="ts">
import Button from 'primevue/button'
import Message from 'primevue/message'
import { computed, ref } from 'vue'
import { repositoriesApi, type RepositoryDetail, type RepositoryTestResult } from '@/api/repositories'
import { useActions } from '@/composables/useActions'

/**
 * What a *Test* found (docs/git-repositories-plan.md §5.1, §5.4): read access and the default branch, or what to do. An unknown or
 * changed host key is shown with its fingerprint and trusted here (Manage, audited), then tested again; an untrusted certificate
 * offers *Skip certificate verification*; a redirect offers to start over with the address the host named.
 */
const props = withDefaults(
  defineProps<{
    result: RepositoryTestResult
    repository: RepositoryDetail
    canManage: boolean
    allowStartOver?: boolean
  }>(),
  { allowStartOver: false },
)
const emit = defineEmits<{
  /** Test again, after a host key was trusted. */
  retest: []
  /** The repository after trusting a host key. */
  changed: [repository: RepositoryDetail]
  /** certificate_invalid: the person may turn verification off. */
  skipTls: []
  /** redirected: the address the host named. */
  startOver: [url: string]
}>()
const { run } = useActions()
const trusting = ref(false)

const ssh = computed(() => props.repository.access === 'SshKey')
const advice = computed(() => {
  const r = props.result
  switch (r.error) {
    case 'host_key_unknown':
      return `${r.hostKey?.host ?? 'The host'} offers a host key PNMT doesn't know yet. Compare its fingerprint with what the server's administrators publish, then trust it.`
    case 'host_key_changed':
      return `The host key of ${r.hostKey?.host ?? 'the host'} changed. Unless its administrators changed it, someone may be in between: trust the new key only once you know why.`
    case 'certificate_invalid':
      return "The server's certificate isn't trusted. If the server is yours (a self-signed certificate, or a CA of your own), you can skip certificate verification for this repository."
    case 'redirected':
      return `The host answers at another address${r.redirectedTo ? `: ${r.redirectedTo}` : ''}. PNMT doesn't follow redirects, so credentials only go where you said: add that address instead.`
    case 'auth_refused':
      return ssh.value
        ? "The host doesn't accept the key yet: add it to the repository as a deploy key, then Test again."
        : 'The host refuses the user name or password. Most hosts want a token as the password.'
    case 'not_found':
      return ssh.value || props.repository.access === 'HttpsBasic'
        ? 'No such repository, or no access to it with these credentials.'
        : 'Not found, or not public.'
    case 'key_missing':
      return 'The key is gone from the git service: Replace key, and add the new one on the host.'
    case 'password_missing':
      return 'The password is gone from the git service: enter it again.'
    case 'host_not_allowed':
      return 'This host isn’t in Repositories__AllowedHosts.'
    case 'timeout':
      return 'The host didn’t answer in time.'
    case 'network':
      return 'The host can’t be reached from the git service.'
    default:
      return null
  }
})

async function trust() {
  const key = props.result.hostKey?.key
  if (!key) return
  trusting.value = true
  try {
    const updated = await run(() => repositoriesApi.trustHostKey(props.repository.id, key), {
      success: 'Host key trusted',
    })
    if (updated) {
      emit('changed', updated)
      emit('retest')
    }
  } finally {
    trusting.value = false
  }
}
</script>

<template>
  <Message v-if="result.ok" severity="success" :closable="false" data-test="test-ok">
    Read access · default branch <span class="mono">{{ result.defaultBranch ?? '–' }}</span> ·
    {{ result.branches.length }} {{ result.branches.length === 1 ? 'branch' : 'branches' }}
  </Message>
  <Message
    v-else
    :severity="result.error === 'host_key_changed' ? 'error' : 'warn'"
    :closable="false"
    data-test="test-failed"
  >
    <div class="failure">
      <strong>{{ advice ?? 'The test failed.' }}</strong>
      <span v-if="result.message" class="muted detail">{{ result.message }}</span>
      <template v-if="result.hostKey">
        <dl class="facts">
          <dt>Host</dt>
          <dd class="mono">{{ result.hostKey.host }}</dd>
          <template v-if="result.hostKey.pinnedFingerprint">
            <dt>Trusted until now</dt>
            <dd class="mono">{{ result.hostKey.pinnedFingerprint }}</dd>
          </template>
          <dt>{{ result.hostKey.pinnedFingerprint ? 'Offered now' : 'Fingerprint' }}</dt>
          <dd class="mono" data-test="host-fingerprint">{{ result.hostKey.fingerprint }}</dd>
        </dl>
        <Button
          v-if="canManage"
          :label="result.error === 'host_key_changed' ? 'Trust the new key' : 'Trust this host key'"
          icon="pi pi-check"
          size="small"
          :severity="result.error === 'host_key_changed' ? 'danger' : undefined"
          :loading="trusting"
          data-test="trust-host-key"
          @click="trust"
        />
      </template>
      <Button
        v-if="result.error === 'certificate_invalid' && canManage && !repository.skipTlsVerify"
        label="Skip certificate verification…"
        icon="pi pi-exclamation-triangle"
        size="small"
        severity="warn"
        outlined
        @click="emit('skipTls')"
      />
      <Button
        v-if="result.error === 'redirected' && result.redirectedTo && canManage && allowStartOver"
        :label="`Start over with ${result.redirectedTo}`"
        size="small"
        outlined
        @click="emit('startOver', result.redirectedTo)"
      />
    </div>
  </Message>
</template>

<style scoped>
.failure {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
}

.detail {
  font-size: 0.857rem;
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
</style>
