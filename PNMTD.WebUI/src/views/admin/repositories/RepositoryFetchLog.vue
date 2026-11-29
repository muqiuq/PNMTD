<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed } from 'vue'
import {
  fetchTriggerLabel,
  repositoriesApi,
  repositoryKeys,
  shortCommit,
  type RepositoryFetchItem,
} from '@/api/repositories'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { formatAbsolute, formatDuration } from '@/format'

/** The fetch log (docs/git-repositories-plan.md §6): when, why, who pressed Fetch now, from and to, the pages it touched, the error. */
const props = defineProps<{ repositoryId: string; fetching: boolean }>()
const query = useQuery({
  queryKey: computed(() => repositoryKeys.fetches(props.repositoryId)),
  queryFn: () => repositoriesApi.fetches(props.repositoryId),
  refetchInterval: computed(() => (props.fetching ? 3_000 : 60_000)),
})
const duration = (f: RepositoryFetchItem) =>
  f.finishedAt ? formatDuration(new Date(f.finishedAt).getTime() - new Date(f.startedAt).getTime()) : 'running'
</script>

<template>
  <ErrorState
    v-if="query.isError.value && !query.data.value"
    :error="query.error.value"
    what="the fetch log"
    @retry="query.refetch()"
  />
  <div v-else-if="!query.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
  <EmptyState v-else-if="!query.data.value.length" icon="pi pi-history" title="No fetch yet." />
  <DataTable v-else :value="query.data.value" data-key="id" size="small" class="panel" data-test="fetch-log">
    <Column header="When">
      <template #body="{ data: f }"
        ><span :title="formatAbsolute(f.startedAt)"><RelativeTime :value="f.startedAt" /></span
      ></template>
    </Column>
    <Column header="Why">
      <template #body="{ data: f }"
        >{{ fetchTriggerLabel[f.trigger as RepositoryFetchItem['trigger']]
        }}<span v-if="f.byName" class="muted"> · {{ f.byName }}</span></template
      >
    </Column>
    <Column header="Commits">
      <template #body="{ data: f }">
        <span class="mono">{{ shortCommit(f.fromCommit) || '–' }}</span>
        <template v-if="f.toCommit && f.toCommit !== f.fromCommit">
          → <span class="mono">{{ shortCommit(f.toCommit) }}</span></template
        >
        <span v-else-if="f.toCommit" class="muted"> unchanged</span>
      </template>
    </Column>
    <Column header="Pages">
      <template #body="{ data: f }">
        <span v-if="f.pagesChanged">{{ f.pagesChanged }} changed</span>
        <span v-if="f.pagesMissing" class="warn"> · {{ f.pagesMissing }} gone</span>
        <span v-if="f.pagesRefused" class="warn"> · {{ f.pagesRefused }} refused</span>
      </template>
    </Column>
    <Column header="Took">
      <template #body="{ data: f }">{{ duration(f) }}</template>
    </Column>
    <Column header="Result">
      <template #body="{ data: f }">
        <Tag v-if="f.error" severity="danger" value="Failed" :title="f.error" />
        <Tag v-else-if="!f.finishedAt" severity="info" value="Running" />
        <Tag v-else severity="success" value="OK" />
        <div v-if="f.error" class="muted small">{{ f.error }}</div>
      </template>
    </Column>
  </DataTable>
</template>

<style scoped>
.small {
  font-size: 0.857rem;
}

.warn {
  color: var(--p-orange-600, #c2410c);
}
</style>
