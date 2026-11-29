<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Column from 'primevue/column'
import InputText from 'primevue/inputtext'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import {
  checklistKeys,
  checklistsApi,
  type ChecklistRunRow,
  type ChecklistRunState,
  type RunsFilters,
} from '@/api/checklists'
import ColourDot from '@/components/ColourDot.vue'
import FilterBar from '@/components/FilterBar.vue'
import ListTable from '@/components/ListTable.vue'
import { useServerTable } from '@/composables/useServerTable'
import { formatAbsolute, formatDay, formatDuration } from '@/format'
import { allStates, stateLabels, stateSeverity, stateText } from './checklists'

/**
 * Every run (docs/checklists-plan.md §8.1), or one checklist's (§8.2): checklist, assignment, occurrence, who, started, completed,
 * duration, state and problems; filtered by checklist, assignment, person, state and days, from the run's own columns, kept in the
 * URL, and as CSV.
 */
const props = withDefaults(defineProps<{ checklistId?: string; syncUrl?: boolean }>(), {
  checklistId: undefined,
  syncUrl: false,
})
const route = useRoute()
const fromUrl = (k: string) => (props.syncUrl && typeof route.query[k] === 'string' ? (route.query[k] as string) : '')
const statesFromUrl = () => {
  const v = props.syncUrl ? route.query.state : undefined
  const list = Array.isArray(v) ? v : typeof v === 'string' ? v.split(',') : []
  return list.filter((s): s is ChecklistRunState => typeof s === 'string' && (allStates as string[]).includes(s))
}

const checklist = ref<string | null>(fromUrl('checklist') || null)
const assignment = ref<string | null>(fromUrl('assignment') || null)
const person = ref<string | null>(fromUrl('person') || null)
const states = ref<ChecklistRunState[]>(statesFromUrl())
const from = ref(fromUrl('from'))
const to = ref(fromUrl('to'))
const problems = ref(fromUrl('problems') === 'true')

const filters = computed<RunsFilters>(() => ({
  checklist: props.checklistId ?? checklist.value ?? undefined,
  assignment: assignment.value ?? undefined,
  person: person.value ?? undefined,
  state: states.value.length ? states.value : undefined,
  from: from.value || undefined,
  to: to.value || undefined,
  problems: problems.value || undefined,
}))
const table = useServerTable<ChecklistRunRow>({
  key: [...checklistKeys.runs, props.checklistId ?? 'all'],
  fetch: (q) => checklistsApi.runs({ ...q, ...filters.value }),
  defaultSort: '-day',
  pageSize: 50,
  filters: computed(() => ({ ...filters.value })),
  syncUrl: props.syncUrl,
  urlQuery: computed(() => ({
    checklist: props.checklistId ? undefined : (checklist.value ?? undefined),
    assignment: assignment.value ?? undefined,
    person: person.value ?? undefined,
    state: states.value.length ? states.value.join(',') : undefined,
    from: from.value || undefined,
    to: to.value || undefined,
    problems: problems.value ? 'true' : undefined,
  })),
})

const checklists = useQuery({
  queryKey: checklistKeys.list({}),
  queryFn: () => checklistsApi.list({}),
  enabled: computed(() => !props.checklistId),
  staleTime: 60_000,
})
const people = useQuery({ queryKey: checklistKeys.people, queryFn: checklistsApi.people, staleTime: 60_000 })
// The assignments seen in the runs so far: the runs' own columns (the assignments' list is their step's).
const seen = ref(new Map<string, string>())
watch(
  () => table.items.value,
  (rows) => {
    for (const r of rows) if (r.assignment) seen.value.set(r.assignment.id, r.assignment.name)
  },
  { immediate: true },
)
const assignments = computed(() => [...seen.value].map(([value, label]) => ({ value, label })))
const stateOptions = allStates.map((s) => ({ value: s, label: stateLabels[s] }))
const active = computed(
  () =>
    [
      checklist.value && !props.checklistId,
      assignment.value,
      person.value,
      states.value.length,
      from.value || to.value,
      problems.value,
    ].filter(Boolean).length,
)
const csv = computed(() => checklistsApi.runsCsvUrl({ ...filters.value, sort: table.sort.value || undefined }))
const duration = (s: number | null | undefined) => (s === null || s === undefined ? '–' : formatDuration(s * 1000))
</script>

<template>
  <div class="runs" data-test="runs-table">
    <FilterBar v-model:search="table.search.value" placeholder="Checklist, person, handover…" :active="active">
      <Select
        v-if="!checklistId"
        v-model="checklist"
        :options="checklists.data.value ?? []"
        option-label="name"
        option-value="id"
        filter
        show-clear
        placeholder="All checklists"
        size="small"
        aria-label="Checklist"
      />
      <Select
        v-if="assignments.length || assignment"
        v-model="assignment"
        :options="assignments"
        option-label="label"
        option-value="value"
        show-clear
        placeholder="Any assignment"
        size="small"
        aria-label="Assignment"
      />
      <Select
        v-model="person"
        :options="people.data.value ?? []"
        option-label="name"
        option-value="id"
        filter
        show-clear
        placeholder="Anyone"
        size="small"
        aria-label="Person"
      />
      <MultiSelect
        v-model="states"
        :options="stateOptions"
        option-label="label"
        option-value="value"
        placeholder="Every state"
        size="small"
        aria-label="States"
        data-test="runs-states"
      />
      <InputText v-model="from" type="date" size="small" aria-label="From" class="day" />
      <InputText v-model="to" type="date" size="small" aria-label="To" class="day" />
      <label class="check">
        <Checkbox v-model="problems" binary input-id="runs-problems" />
        <span>With problems</span>
      </label>
      <template #end>
        <Button as="a" :href="csv" download label="CSV" icon="pi pi-download" size="small" severity="secondary" text />
      </template>
    </FilterBar>
    <ListTable :table="table" what="runs" empty-text="No runs match.">
      <Column header="Day" field="day" sortable style="width: 8rem">
        <template #body="{ data }">
          <RouterLink
            :to="{ name: 'checklist-run', params: { runId: data.id } }"
            :title="formatAbsolute(data.createdAt)"
            >{{ formatDay(data.day) }}</RouterLink
          >
        </template>
      </Column>
      <Column v-if="!checklistId" header="Checklist" field="checklist" sortable>
        <template #body="{ data }">
          <span class="name">
            <ColourDot :colour="data.checklist.color" />
            <RouterLink :to="{ name: 'checklist', params: { id: data.checklist.id } }">{{
              data.checklist.name
            }}</RouterLink>
          </span>
        </template>
      </Column>
      <Column header="Assignment">
        <template #body="{ data }">
          <span v-if="data.assignment">{{ data.assignment.name }}</span>
          <span v-else class="muted">When needed</span>
        </template>
      </Column>
      <Column header="Who">
        <template #body="{ data }">{{
          data.completedByName ?? data.startedByName ?? data.assigneeName ?? '–'
        }}</template>
      </Column>
      <Column header="Started" style="width: 10rem">
        <template #body="{ data }"
          ><span class="muted">{{ data.startedAt ? formatAbsolute(data.startedAt) : '–' }}</span></template
        >
      </Column>
      <Column header="Completed" field="completed" sortable style="width: 10rem">
        <template #body="{ data }"
          ><span class="muted">{{ data.completedAt ? formatAbsolute(data.completedAt) : '–' }}</span></template
        >
      </Column>
      <Column header="Duration" field="duration" sortable style="width: 7rem">
        <template #body="{ data }">{{ duration(data.durationSeconds) }}</template>
      </Column>
      <Column header="State" field="state" sortable style="width: 12rem">
        <template #body="{ data }">
          <Tag :value="stateText(data.state, data.late)" :severity="stateSeverity(data.state, data.late)" />
        </template>
      </Column>
      <Column header="Items" style="width: 6rem">
        <template #body="{ data }">{{ data.filled }}/{{ data.total }}</template>
      </Column>
      <Column header="Problems" style="width: 6rem">
        <template #body="{ data }">
          <span :class="{ warn: data.problems }">{{ data.problems || '–' }}</span>
        </template>
      </Column>
      <template #mobile="{ item }">
        <div class="mobile-head">
          <RouterLink :to="{ name: 'checklist-run', params: { runId: item.id } }" class="strong">
            {{ checklistId ? formatDay(item.day) : item.checklist.name }}</RouterLink
          >
          <Tag :value="stateText(item.state, item.late)" :severity="stateSeverity(item.state, item.late)" />
        </div>
        <div class="muted small">
          <template v-if="!checklistId">{{ formatDay(item.day) }} · </template
          >{{ item.assignment?.name ?? 'When needed' }} ·
          {{ item.completedByName ?? item.startedByName ?? item.assigneeName ?? '–' }} · {{ item.filled }}/{{
            item.total
          }}
          <span v-if="item.problems" class="warn"> · {{ item.problems }} problems</span>
        </div>
      </template>
    </ListTable>
  </div>
</template>

<style scoped>
.runs {
  margin-top: var(--pnmt-space-3);
}

.name {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.day {
  width: 9.5rem;
}

.warn {
  color: var(--pnmt-warn);
}

.mobile-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}
</style>
