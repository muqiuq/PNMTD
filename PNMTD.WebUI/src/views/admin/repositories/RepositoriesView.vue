<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import {
  accessIcon,
  accessLabel,
  repositoriesApi,
  repositoryKeys,
  shortCommit,
  stateSeverity,
  stateText,
  type RepositoryListItem,
} from '@/api/repositories'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { formatBytes } from '@/format/bytes'
import { useSession } from '@/stores/session'

/**
 * Admin → Git repositories (docs/git-repositories-plan.md §5.8): the git service's volume on top (what the copies use, what is free,
 * the alarm's threshold), then every repository with its URL, branch, access, state, last fetch, size and linked pages, and *Fetch
 * now*. The list answers while the git service doesn't, and says so. A fetch that runs is polled until it ends.
 */
const router = useRouter()
const session = useSession()
const { run } = useActions()
const canManage = computed(() => session.can('Repositories', 'Manage'))

const query = useQuery({
  queryKey: repositoryKeys.list,
  queryFn: repositoriesApi.list,
  // While a fetch runs, every few seconds; otherwise every half minute.
  refetchInterval: (q) => (q.state.data?.items.some((r) => r.fetching) ? 3_000 : 30_000),
})
const data = computed(() => query.data.value)
const storage = computed(() => data.value?.storage)
/** The share of the volume the copies use, for the bar. */
const usedShare = computed(() => {
  const s = storage.value
  return s?.totalBytes ? Math.min(100, (s.usedBytes / s.totalBytes) * 100) : 0
})
const otherShare = computed(() => {
  const s = storage.value
  if (!s?.totalBytes || s.freeBytes === null || s.freeBytes === undefined) return 0
  return Math.max(0, Math.min(100 - usedShare.value, ((s.totalBytes - s.freeBytes - s.usedBytes) / s.totalBytes) * 100))
})

async function fetchNow(r: RepositoryListItem) {
  await run(() => repositoriesApi.fetch(r.id), {
    success: `Fetching ${r.name}`,
    invalidate: [repositoryKeys.all],
  })
}

const open = (r: RepositoryListItem) => router.push({ name: 'repository', params: { id: r.id } })
</script>

<template>
  <div class="page">
    <PageHeader title="Git repositories" :crumbs="[{ label: 'Admin' }]">
      <template #actions>
        <Button
          v-if="canManage"
          label="Add"
          icon="pi pi-plus"
          size="small"
          data-test="repository-add"
          :disabled="!!data && data.items.length >= data.maxRepositories"
          :title="
            data && data.items.length >= data.maxRepositories
              ? `At most ${data.maxRepositories} repositories`
              : undefined
          "
          @click="router.push({ name: 'repository-new' })"
        />
      </template>
    </PageHeader>

    <ErrorState
      v-if="query.isError.value && !data"
      :error="query.error.value"
      what="the repositories"
      @retry="query.refetch()"
    />
    <div v-else-if="!data" class="center"><ProgressSpinner style="width: 40px; height: 40px" /></div>
    <template v-else>
      <Message v-if="!data.serviceAvailable" severity="warn" :closable="false" data-test="service-down">
        The git service doesn't answer: nothing is fetched, and browsing waits. Linked pages keep their text.
      </Message>

      <section class="panel storage" aria-labelledby="storage-title" data-test="repository-storage">
        <div id="storage-title" class="panel-header">Storage</div>
        <div class="panel-body">
          <p class="storage-line">
            <strong>{{ formatBytes(storage!.usedBytes) }}</strong> in {{ data.items.length }}
            {{ data.items.length === 1 ? 'repository' : 'repositories' }}
            <template v-if="storage!.freeBytes !== null && storage!.freeBytes !== undefined">
              · <strong>{{ formatBytes(storage!.freeBytes) }}</strong> free
              <template v-if="storage!.totalBytes"> of {{ formatBytes(storage!.totalBytes) }}</template>
            </template>
            <span v-else class="muted"> · free space unknown</span>
          </p>
          <div
            v-if="storage!.totalBytes"
            class="bar"
            role="img"
            :aria-label="`The copies use ${usedShare.toFixed(1)} % of the volume`"
          >
            <span class="used" :style="{ width: `${usedShare}%` }" />
            <span class="other" :style="{ width: `${otherShare}%` }" />
          </div>
          <Message v-if="storage!.low" severity="error" :closable="false" class="low" data-test="storage-low">
            Less than {{ formatBytes(storage!.minFreeBytes) }} free on the git service's volume
            (Repositories__MinFreeMb): the alarm 432 is raised.
          </Message>
        </div>
      </section>

      <EmptyState
        v-if="!data.items.length"
        icon="pi pi-code"
        title="No repository yet."
        text="Add one over SSH or HTTPS: PNMT fetches it, shows its files, and can make knowledge base pages from its Markdown."
      />
      <DataTable
        v-else
        :value="data.items"
        data-key="id"
        size="small"
        class="panel"
        row-hover
        :row-class="() => 'clickable'"
        @row-click="(e) => open(e.data as RepositoryListItem)"
      >
        <Column header="Name">
          <template #body="{ data: r }">
            <RouterLink :to="{ name: 'repository', params: { id: r.id } }" class="name" @click.stop>{{
              r.name
            }}</RouterLink>
            <div class="muted mono small ellipsis url" :title="r.url">{{ r.url }}</div>
          </template>
        </Column>
        <Column header="Branch">
          <template #body="{ data: r }">
            <span v-if="r.branch" class="mono">{{ r.branch }}</span>
            <span v-else class="muted">–</span>
            <span v-if="r.headCommit" class="muted mono small"> @ {{ shortCommit(r.headCommit) }}</span>
          </template>
        </Column>
        <Column header="Access">
          <template #body="{ data: r }">
            <span class="access"
              ><i :class="accessIcon[r.access as RepositoryListItem['access']]" aria-hidden="true" />
              {{ accessLabel[r.access as RepositoryListItem['access']] }}</span
            >
            <div v-if="r.skipTlsVerify" class="warn small" data-test="tls-skipped">
              <i class="pi pi-exclamation-triangle" aria-hidden="true" /> Certificate not verified
            </div>
          </template>
        </Column>
        <Column header="State">
          <template #body="{ data: r }">
            <Tag :value="stateText(r)" :severity="stateSeverity(r)" />
            <div v-if="r.lastError && r.state === 'Failing'" class="muted small error-text" :title="r.lastError">
              {{ r.lastError }}
            </div>
          </template>
        </Column>
        <Column header="Fetched">
          <template #body="{ data: r }"><RelativeTime :value="r.lastSuccessAt" /></template>
        </Column>
        <Column header="Size" class="number">
          <template #body="{ data: r }">{{ formatBytes(r.sizeBytes) }}</template>
        </Column>
        <Column header="Pages" class="number">
          <template #body="{ data: r }">{{ r.linkedPages || '' }}</template>
        </Column>
        <Column>
          <template #body="{ data: r }">
            <Button
              label="Fetch now"
              icon="pi pi-sync"
              size="small"
              text
              :loading="r.fetching"
              :disabled="r.fetching || r.state === 'NotTested' || !data.serviceAvailable"
              :aria-label="`Fetch ${r.name} now`"
              @click.stop="fetchNow(r)"
            />
          </template>
        </Column>
      </DataTable>
    </template>
  </div>
</template>

<style scoped>
.storage-line {
  margin: 0 0 var(--pnmt-space-2);
}

.bar {
  display: flex;
  height: 0.6rem;
  border-radius: 999px;
  overflow: hidden;
  background: var(--pnmt-bg);
  border: 1px solid var(--pnmt-border);
}

.bar .used {
  background: var(--p-primary-color);
}

.bar .other {
  background: var(--pnmt-border);
}

.low {
  margin-top: var(--pnmt-space-2);
}

.name {
  font-weight: 500;
}

.url {
  max-width: 28rem;
}

.small {
  font-size: 0.857rem;
}

.access {
  white-space: nowrap;
}

.warn {
  color: var(--p-orange-600, #c2410c);
}

.error-text {
  max-width: 22rem;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

:deep(.clickable) {
  cursor: pointer;
}

:deep(td.number),
:deep(th.number) {
  text-align: right;
}
</style>
