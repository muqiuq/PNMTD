<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  checklistScheduleApi,
  checklistScheduleKeys,
  type ChecklistDayRun,
  type LogQuery,
} from '@/api/checklistSchedule'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { formatDay } from '@/format'
import { addDays, clock, isoDay, stateLabel, stateTone } from './schedule'

/**
 * Operations → Checklists → Log (docs/checklists-plan.md §8.3), the shift log, for Checklists: View: a day per row, newest first, with the
 * plan's responsible, the day's runs in time order with who, the times, the state and the problems, and the handover notes in full.
 * Filtered by dates and checklist (in the URL, ?from=&to=&checklist=) and by a person's name; printable, with CSV.
 */
const route = useRoute()
const router = useRouter()
const day = (v: unknown) => (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v) ? v : null)
const todayIso = isoDay(new Date())
const to = ref(day(route.query.to) ?? todayIso)
const from = ref(day(route.query.from) ?? addDays(to.value, -6))
const checklistId = ref<string | null>(typeof route.query.checklist === 'string' ? route.query.checklist : null)
const person = ref('')
watch([from, to, checklistId], ([f, t, c]) => {
  const query: Record<string, string> = { ...(route.query as Record<string, string>) }
  delete query.from
  delete query.to
  delete query.checklist
  if (f !== addDays(t, -6) || t !== todayIso) Object.assign(query, { from: f, to: t })
  if (c) query.checklist = c
  void router.replace({ query })
})

const query = computed<LogQuery>(() => ({
  from: from.value,
  to: to.value,
  checklistId: checklistId.value ?? undefined,
}))
const valid = computed(() => !!day(from.value) && !!day(to.value) && from.value <= to.value)
const log = useQuery({
  queryKey: computed(() => checklistScheduleKeys.log(query.value)),
  queryFn: () => checklistScheduleApi.log(query.value),
  enabled: valid,
  placeholderData: keepPreviousData,
})
const l = computed(() => log.data.value)
// The checklists the shown days have, and the chosen one even when it has none in them.
const seen = ref(new Map<string, string>())
watch(
  () => l.value,
  (v) => v?.days.forEach((d) => d.runs.forEach((r) => seen.value.set(r.checklistId, r.checklistName))),
  { immediate: true },
)
const checklistOptions = computed(() => [
  { label: 'Every checklist', value: null as string | null },
  ...[...seen.value.entries()].sort((a, b) => a[1].localeCompare(b[1])).map(([value, label]) => ({ label, value })),
])
const matches = (r: ChecklistDayRun) => {
  const q = person.value.trim().toLowerCase()
  return !q || [r.assigneeName, r.startedByName, r.completedByName].some((n) => (n ?? '').toLowerCase().includes(q))
}
const days = computed(() =>
  (l.value?.days ?? [])
    .map((d) => ({ ...d, shown: d.runs.filter(matches) }))
    .filter((d) => d.shown.length || !person.value.trim()),
)
const csv = computed(() => checklistScheduleApi.logExportUrl(query.value))
const nameOf = (r: ChecklistDayRun) => (r.assignmentName ? `${r.checklistName} · ${r.assignmentName}` : r.checklistName)
const times = (r: ChecklistDayRun) => {
  const parts: string[] = []
  if (r.startedAt) parts.push(`started ${clock(r.startedAt)}${r.startedByName ? ` by ${r.startedByName}` : ''}`)
  if (r.completedAt)
    parts.push(`completed ${clock(r.completedAt)}${r.completedByName ? ` by ${r.completedByName}` : ''}`)
  if (!parts.length && r.dueAt) parts.push(`due ${clock(r.dueAt)}`)
  return parts.join(', ')
}
const print = () => window.print()
</script>

<template>
  <div class="log">
    <div class="filters" role="search">
      <label class="filter">
        <span class="muted small">From</span>
        <InputText v-model="from" type="date" size="small" aria-label="From" />
      </label>
      <label class="filter">
        <span class="muted small">To</span>
        <InputText v-model="to" type="date" size="small" aria-label="To" />
      </label>
      <Select
        v-model="checklistId"
        :options="checklistOptions"
        option-label="label"
        option-value="value"
        size="small"
        placeholder="Every checklist"
        aria-label="Checklist"
        class="checklist"
      />
      <InputText v-model="person" size="small" placeholder="Person" aria-label="Person" />
      <i v-if="log.isFetching.value" class="pi pi-spin pi-spinner muted" aria-label="Loading" />
      <span class="end">
        <Button label="Print" icon="pi pi-print" size="small" text @click="print" />
        <Button as="a" :href="csv" download label="CSV" icon="pi pi-download" size="small" text />
      </span>
    </div>
    <small v-if="!valid" class="field-error">From and to as days, from before to.</small>

    <ErrorState v-if="log.isError.value" :error="log.error.value" what="the shift log" @retry="log.refetch()" />
    <div v-else-if="!l" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <EmptyState v-else-if="!days.length" icon="pi pi-book" title="Nothing in these days." />
    <ol v-else class="days" aria-label="The shift log">
      <li v-for="d in days" :key="d.date" class="panel day" :class="{ closed: d.closed }">
        <header class="panel-header">
          <span>{{ d.weekday }} {{ formatDay(d.date) }}</span>
          <span v-if="d.holiday" class="muted normal">· {{ d.holiday }}</span>
          <span v-else-if="d.closed" class="muted normal">· closed</span>
          <span class="muted normal small end">{{
            d.responsible ? `Responsible: ${d.responsible}` : 'Nobody responsible'
          }}</span>
        </header>
        <ul v-if="d.shown.length" class="runs">
          <li v-for="r in d.shown" :key="r.id" class="run">
            <div class="line">
              <span class="time mono">{{ clock(r.opensAt ?? r.startedAt) }}</span>
              <RouterLink :to="{ name: 'checklist-run', params: { runId: r.id } }" class="name">{{
                nameOf(r)
              }}</RouterLink>
              <Tag :value="stateLabel(r.state, r.late)" :severity="stateTone(r.state, r.late)" />
              <span v-if="r.assigneeName" class="muted small">for {{ r.assigneeName }}</span>
              <span class="muted small">{{ times(r) }}</span>
            </div>
            <p v-if="r.reason" class="muted small reason">{{ r.reason }}</p>
            <ul v-if="r.problems.length" class="problems" aria-label="Problems">
              <li v-for="p in r.problems" :key="p.key">
                <i class="pi pi-exclamation-triangle" aria-hidden="true" />
                {{ p.text }}<template v-if="p.value"> ({{ p.value }})</template
                ><template v-if="p.comment">: {{ p.comment }}</template>
              </li>
            </ul>
            <blockquote v-if="r.handoverNote" class="handover">
              <span class="muted small">Handover note</span>
              <p>{{ r.handoverNote }}</p>
            </blockquote>
            <p v-if="r.note" class="small note">{{ r.note }}</p>
          </li>
        </ul>
        <p v-else class="panel-body muted small">No runs.</p>
      </li>
    </ol>
  </div>
</template>

<style scoped>
.log {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.filters {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.filter {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.checklist {
  min-width: 12rem;
}

.end {
  margin-left: auto;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}

.days {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.day.closed {
  opacity: 0.8;
}

.normal {
  font-weight: 400;
}

.runs {
  list-style: none;
  margin: 0;
  padding: 0;
}

.run {
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.run:last-child {
  border-bottom: 0;
}

.line {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.time {
  color: var(--pnmt-muted);
}

.name {
  font-weight: 500;
}

.reason,
.note {
  margin: var(--pnmt-space-1) 0 0;
}

.problems {
  margin: var(--pnmt-space-1) 0 0;
  padding-left: var(--pnmt-space-4);
  list-style: none;
  color: var(--p-amber-700);
}

.handover {
  margin: var(--pnmt-space-2) 0 0;
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-left: 3px solid var(--p-amber-500);
  background: var(--pnmt-hover, transparent);
}

.handover p {
  margin: var(--pnmt-space-1) 0 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

@media print {
  .filters {
    display: none;
  }
}
</style>
