<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import IconField from 'primevue/iconfield'
import InputIcon from 'primevue/inputicon'
import InputText from 'primevue/inputtext'
import Tag from 'primevue/tag'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { checklistKeys, checklistsApi, type ChecklistListItem } from '@/api/checklists'
import ColourDot from '@/components/ColourDot.vue'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { useMedia } from '@/composables/useMedia'
import { useNow } from '@/composables/useNow'
import { formatAbsolute, formatRelative } from '@/format'
import { useSession } from '@/stores/session'
import { stateSeverity, stateText } from './checklists'
import ImportDialog from './ImportDialog.vue'

/**
 * The Checklists tab (docs/checklists-plan.md §8.1): every checklist with its owner, assignments, last run and links, sorted by a
 * click on a column and searched over names, descriptions and items. Edit makes new ones, or imports a page's task list (§4.3).
 */
const router = useRouter()
const session = useSession()
const now = useNow()
const phone = useMedia('(max-width: 599px)')
const edit = computed(() => session.can('Checklists', 'Edit') && session.can('KnowledgeBase', 'View'))
const canCreate = computed(() => session.can('Checklists', 'Edit'))

const search = ref('')
const q = ref('')
let timer: ReturnType<typeof setTimeout> | undefined
watch(search, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => (q.value = value), 250)
})
onBeforeUnmount(() => clearTimeout(timer))
const archived = ref(false)
const query = computed(() => ({ q: q.value.trim() || undefined, archived: archived.value || undefined }))
const list = useQuery({
  queryKey: computed(() => checklistKeys.list(query.value)),
  queryFn: () => checklistsApi.list(query.value),
  placeholderData: keepPreviousData,
})
const items = computed(() => list.data.value ?? [])
const importing = ref(false)
const open = (c: ChecklistListItem) => router.push({ name: 'checklist', params: { id: c.id } })
</script>

<template>
  <ErrorState v-if="list.isError.value" :error="list.error.value" what="checklists" @retry="list.refetch()" />
  <template v-else>
    <div class="toolbar">
      <IconField class="search">
        <InputIcon class="pi pi-search" />
        <InputText v-model="search" placeholder="Name, description, items…" aria-label="Search checklists" fluid />
      </IconField>
      <label class="check">
        <Checkbox v-model="archived" binary input-id="archived" />
        <span>Archived</span>
      </label>
      <span class="actions">
        <Button
          v-if="edit"
          label="Import from a page"
          icon="pi pi-file-import"
          size="small"
          severity="secondary"
          data-test="import-checklist"
          @click="importing = true"
        />
        <Button
          v-if="canCreate"
          as="router-link"
          :to="{ name: 'checklist-new' }"
          label="New checklist"
          icon="pi pi-plus"
          size="small"
          data-test="new-checklist"
        />
      </span>
    </div>

    <ul v-if="phone" class="phone-list panel" data-test="checklists-table">
      <li v-for="c in items" :key="c.id">
        <RouterLink :to="{ name: 'checklist', params: { id: c.id } }" class="strong">
          <ColourDot :colour="c.color" class="dot" />{{ c.name }}
        </RouterLink>
        <span class="muted small">
          {{ c.items }} items<template v-if="c.owner"> · {{ c.owner.name }}</template>
        </span>
        <Tag
          v-if="c.lastRun"
          :value="stateText(c.lastRun.state, c.lastRun.late)"
          :severity="stateSeverity(c.lastRun.state, c.lastRun.late)"
        />
      </li>
      <li v-if="!items.length && list.data.value" class="muted">No checklists.</li>
    </ul>
    <DataTable
      v-else
      :value="items"
      :loading="list.isLoading.value"
      size="small"
      class="panel"
      data-key="id"
      row-hover
      removable-sort
      sort-field="name"
      :sort-order="1"
      data-test="checklists-table"
      @row-click="(e) => open(e.data)"
    >
      <Column header="Name" field="name" sortable>
        <template #body="{ data }">
          <ColourDot :colour="data.color" class="dot" />
          <RouterLink :to="{ name: 'checklist', params: { id: data.id } }" class="strong">{{ data.name }}</RouterLink>
          <span v-if="data.archivedAt" class="muted small"> · archived</span>
          <div v-if="data.summary" class="muted small">{{ data.summary }}</div>
        </template>
      </Column>
      <Column header="Owner" field="owner.name" sortable>
        <template #body="{ data }">
          <span :class="{ muted: !data.owner?.active }">{{ data.owner?.name ?? '–' }}</span>
        </template>
      </Column>
      <Column header="Items" field="items" sortable style="width: 6rem" />
      <Column header="Assignments" field="assignments" sortable style="width: 8rem" />
      <Column header="Last run" field="lastRun.at" sortable style="width: 14rem">
        <template #body="{ data }">
          <template v-if="data.lastRun">
            <Tag
              :value="stateText(data.lastRun.state, data.lastRun.late)"
              :severity="stateSeverity(data.lastRun.state, data.lastRun.late)"
            />
            <span class="muted small when" :title="formatAbsolute(data.lastRun.at)">{{
              formatRelative(data.lastRun.at, now)
            }}</span>
          </template>
          <span v-else class="muted">Never run</span>
        </template>
      </Column>
      <Column header="Links" field="links" sortable style="width: 6rem" />
      <template #empty>
        <EmptyState v-if="query.q" icon="pi pi-search" title="No checklist matches." text="Try other words." />
        <EmptyState
          v-else
          icon="pi pi-check-square"
          :title="archived ? 'No archived checklists.' : 'No checklists yet.'"
          text="A checklist is set up once and filled out often: a morning check, a server room walk, an onboarding."
        />
      </template>
    </DataTable>
    <ImportDialog v-model:visible="importing" />
  </template>
</template>

<style scoped>
.toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-3);
  margin: var(--pnmt-space-3) 0;
}

.search {
  flex: 1 1 18rem;
  max-width: 28rem;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
  margin-left: auto;
}

.dot {
  margin-right: var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}

.when {
  margin-left: var(--pnmt-space-2);
}

.phone-list {
  list-style: none;
  margin: 0;
  padding: 0;
}

.phone-list li {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1, 0.25rem);
  padding: var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.phone-list li:last-child {
  border-bottom: 0;
}
</style>
