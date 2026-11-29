<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import Paginator from 'primevue/paginator'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { checklistKeys, checklistsApi } from '@/api/checklists'
import AuditHistory from '@/components/AuditHistory.vue'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { formatAbsolute } from '@/format'

/**
 * A checklist's History tab (docs/checklists-plan.md §4.2, §8.2): its revisions, newest first, each with what it changed (sections and
 * items added, removed, moved, reworded) and how many runs use it; then the audit log's entries, its runs' included.
 */
const props = defineProps<{ id: string; name: string }>()
const page = ref(1)
const pageSize = 20
const revisions = useQuery({
  queryKey: computed(() => checklistKeys.revisions(props.id, page.value)),
  queryFn: () => checklistsApi.revisions(props.id, page.value, pageSize),
  placeholderData: keepPreviousData,
})
const data = computed(() => revisions.data.value)
const icons: Record<string, string> = {
  SectionAdded: 'pi pi-plus',
  ItemAdded: 'pi pi-plus',
  SectionRemoved: 'pi pi-minus',
  ItemRemoved: 'pi pi-minus',
  SectionMoved: 'pi pi-arrows-v',
  ItemMoved: 'pi pi-arrows-v',
  SectionRenamed: 'pi pi-pencil',
  ItemReworded: 'pi pi-pencil',
}
</script>

<template>
  <div class="history">
    <section class="panel" aria-labelledby="revisions-title" data-test="checklist-revisions">
      <div id="revisions-title" class="panel-header">Revisions</div>
      <div class="panel-body">
        <ErrorState
          v-if="revisions.isError.value"
          :error="revisions.error.value"
          what="the revisions"
          @retry="revisions.refetch()"
        />
        <EmptyState v-else-if="data && !data.items.length" title="No revisions." />
        <ol v-else-if="data" class="revisions">
          <li v-for="r in data.items" :key="r.number" :data-test="`revision-${r.number}`">
            <div class="head">
              <strong>Revision {{ r.number }}</strong>
              <Tag v-if="r.current" value="Current" severity="info" />
              <span class="muted small">
                {{ formatAbsolute(r.createdAt) }}<template v-if="r.createdByName"> by {{ r.createdByName }}</template> ·
                {{ r.sections }} sections, {{ r.items }} items · {{ r.runs }} {{ r.runs === 1 ? 'run' : 'runs' }}
              </span>
            </div>
            <ul v-if="r.changes.length" class="changes">
              <li v-for="(c, i) in r.changes" :key="i">
                <i :class="icons[c.kind] ?? 'pi pi-sliders-h'" class="muted" aria-hidden="true" />
                {{ c.text }}
              </li>
            </ul>
            <p v-else class="muted small none">
              {{
                r.number === 1
                  ? 'The first revision.'
                  : 'The sections and items as before: the name, description, owner or colour changed.'
              }}
            </p>
          </li>
        </ol>
        <Paginator
          v-if="data && data.totalCount > pageSize"
          :first="(page - 1) * pageSize"
          :rows="pageSize"
          :total-records="data.totalCount"
          @page="(e) => (page = e.page + 1)"
        />
      </div>
    </section>
    <AuditHistory :subject-id="id" :name="name" />
  </div>
</template>

<style scoped>
.history {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-4);
  margin-top: var(--pnmt-space-3);
}

.revisions {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.changes {
  list-style: none;
  margin: var(--pnmt-space-1) 0 0;
  padding: 0;
  font-size: 0.929rem;
}

.changes li {
  display: flex;
  gap: var(--pnmt-space-2);
  align-items: baseline;
}

.small {
  font-size: 0.857rem;
}

.none {
  margin: var(--pnmt-space-1) 0 0;
}
</style>
