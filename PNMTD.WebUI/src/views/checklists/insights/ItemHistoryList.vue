<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import ProgressSpinner from 'primevue/progressspinner'
import SelectButton from 'primevue/selectbutton'
import { computed, ref } from 'vue'
import { checklistInsightKeys, checklistInsightsApi, type ChecklistRange } from '@/api/checklistInsights'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { addDays, dayLabel } from './calendar'
import ItemHistory from './ItemHistory.vue'

/**
 * Every item of a checklist with its history (docs/checklists-plan.md §8.2), in the current revision's order under its sections: a Value
 * item's numbers as a line, the others' outcomes as a row. One request for all of them; the range is three months, a month or a year.
 */
const props = defineProps<{ checklistId: string }>()

type Span = '3m' | '30d' | '1y'
const spans: { value: Span; label: string }[] = [
  { value: '30d', label: '30 days' },
  { value: '3m', label: '3 months' },
  { value: '1y', label: 'A year' },
]
const span = ref<Span>('3m')
/** The browser's today as yyyy-MM-dd: near enough to PNMT's for a range of weeks. */
function today(): string {
  const now = new Date()
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, '0')}-${String(now.getDate()).padStart(2, '0')}`
}
const range = computed<ChecklistRange>(() => {
  if (span.value === '3m') return {}
  const to = today()
  return { from: addDays(to, span.value === '30d' ? -29 : -364), to }
})
const query = useQuery({
  queryKey: computed(() => checklistInsightKeys.items(props.checklistId, range.value)),
  queryFn: () => checklistInsightsApi.items(props.checklistId, range.value),
  placeholderData: keepPreviousData,
})
const data = computed(() => query.data.value)
/** The items under their sections, as the checklist shows them. */
const groups = computed(() => {
  const list: { section: string | null; items: NonNullable<typeof data.value>['items'] }[] = []
  for (const item of data.value?.items ?? []) {
    const lastGroup = list.at(-1)
    if (lastGroup && lastGroup.section === item.section) lastGroup.items.push(item)
    else list.push({ section: item.section, items: [item] })
  }
  return list
})
</script>

<template>
  <section class="item-history-list" aria-labelledby="item-history-title" data-test="item-history-list">
    <header class="head">
      <h3 id="item-history-title" class="title">Each item's history</h3>
      <span v-if="data" class="muted dates">{{ dayLabel(data.from) }} – {{ dayLabel(data.to) }}</span>
      <SelectButton
        v-model="span"
        :options="spans"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
        aria-label="Range"
      />
    </header>
    <ErrorState
      v-if="query.isError.value"
      :error="query.error.value"
      what="the items' history"
      @retry="query.refetch()"
    />
    <div v-else-if="!data" class="loading"><ProgressSpinner style="width: 2rem; height: 2rem" /></div>
    <EmptyState
      v-else-if="!data.items.length"
      icon="pi pi-list-check"
      title="No items"
      text="This checklist has no items yet."
    />
    <template v-else>
      <div v-for="(group, g) in groups" :key="g" class="group">
        <h4 v-if="group.section" class="section">{{ group.section }}</h4>
        <ItemHistory
          v-for="item in group.items"
          :key="item.key"
          :checklist-id="checklistId"
          :item-key="item.key"
          :history="item"
          :range="range"
        />
      </div>
    </template>
  </section>
</template>

<style scoped>
.item-history-list {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2) var(--pnmt-space-3);
}

.title {
  margin: 0;
  font-size: 1rem;
}

.dates {
  font-size: 0.857rem;
}

.head :deep(.p-selectbutton) {
  margin-left: auto;
}

.group {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.section {
  margin: 0;
  font-size: 0.857rem;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--pnmt-muted);
}

.loading {
  padding: var(--pnmt-space-3);
}
</style>
