<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed } from 'vue'
import { kbNumber, kbStatusLabel, kbStatusSeverity, type KbStatus } from '@/api/kb'
import {
  blobRoute,
  repositoriesApi,
  repositoryKeys,
  shortCommit,
  sourceStateLabel,
  type KbSourceState,
} from '@/api/repositories'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'

/** The pages linked to the repository's files (docs/git-repositories-plan.md §6), archived ones too, by path. */
const props = defineProps<{ repositoryId: string }>()
const query = useQuery({
  queryKey: computed(() => repositoryKeys.pages(props.repositoryId)),
  queryFn: () => repositoriesApi.pages(props.repositoryId),
})
const stateSeverity = (s: KbSourceState) => (s === 'Ok' ? 'success' : 'warn')
</script>

<template>
  <ErrorState
    v-if="query.isError.value && !query.data.value"
    :error="query.error.value"
    what="the pages"
    @retry="query.refetch()"
  />
  <div v-else-if="!query.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
  <EmptyState
    v-else-if="!query.data.value.length"
    icon="pi pi-book"
    title="No page follows a file of this repository."
    text="Open a Markdown file under Files, then Create page or Link to a page."
  />
  <DataTable v-else :value="query.data.value" data-key="id" size="small" class="panel" data-test="linked-pages">
    <Column header="Page">
      <template #body="{ data: p }">
        <span class="mono muted">{{ kbNumber(p.number) }}</span>
        <RouterLink :to="{ name: 'kb-page', params: { number: p.number } }" class="title">{{ p.title }}</RouterLink>
        <span v-if="p.archived" class="muted"> · archived</span>
      </template>
    </Column>
    <Column header="File">
      <template #body="{ data: p }">
        <RouterLink :to="blobRoute(repositoryId, p.path)" class="mono">{{ p.path }}</RouterLink>
        <span v-if="p.sourceCommit" class="muted mono small"> @ {{ shortCommit(p.sourceCommit) }}</span>
      </template>
    </Column>
    <Column header="File state">
      <template #body="{ data: p }">
        <Tag :value="sourceStateLabel[p.state as KbSourceState]" :severity="stateSeverity(p.state)" />
        <div v-if="p.message" class="muted small">{{ p.message }}</div>
      </template>
    </Column>
    <Column header="Status">
      <template #body="{ data: p }">
        <Tag
          v-if="p.status !== 'Published'"
          :value="kbStatusLabel[p.status as KbStatus]"
          :severity="kbStatusSeverity(p.status)"
        />
        <span v-else class="muted">Published</span>
      </template>
    </Column>
  </DataTable>
</template>

<style scoped>
.title {
  margin-left: var(--pnmt-space-2);
  font-weight: 500;
}

.small {
  font-size: 0.857rem;
}
</style>
