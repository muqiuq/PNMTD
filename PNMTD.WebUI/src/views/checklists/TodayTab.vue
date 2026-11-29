<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { checklistKeys, checklistsApi } from '@/api/checklists'
import { checklistScheduleApi, checklistScheduleKeys, type ChecklistDayRun } from '@/api/checklistSchedule'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { useActions } from '@/composables/useActions'
import { formatDay } from '@/format'
import { clock, dueText, stateLabel, stateTone, toFill } from './schedule'

/**
 * Operations → Checklists → Today (docs/checklists-plan.md §8.1): <i>For you</i>, one's own runs of today with their state and deadline
 * and <i>Fill</i>, and the handover waiting for the next of them; <i>Everyone</i> (Checklists: View), every run of today with who it is
 * for, its state, who filled it and when; <i>Start a checklist</i> (Checklists: Run), the checklists one may start, searchable. For
 * everyone signed in: the assignee of a run needs no right (§10.1).
 */
const router = useRouter()
const { run } = useActions()
const today = useQuery({
  queryKey: checklistScheduleKeys.today(false),
  queryFn: () => checklistScheduleApi.today(false),
  refetchInterval: 60_000,
})
const t = computed(() => today.data.value)
const now = computed(() => today.dataUpdatedAt.value || Date.now())
const mine = computed(() => t.value?.mine ?? [])
const everyone = computed(() => t.value?.everyone ?? null)
const search = ref('')
const startable = computed(() => {
  const q = search.value.trim().toLowerCase()
  return (t.value?.startable ?? []).filter(
    (c) => !q || c.name.toLowerCase().includes(q) || (c.summary ?? '').toLowerCase().includes(q),
  )
})
const starting = ref<string | null>(null)

const nameOf = (r: ChecklistDayRun) => (r.assignmentName ? `${r.checklistName} · ${r.assignmentName}` : r.checklistName)
const whoOf = (r: ChecklistDayRun) =>
  r.assigneeName
    ? `${r.assigneeName}${r.assigneeAs && r.assigneeAs !== 'responsible' ? ` (${r.assigneeAs})` : ''}`
    : r.assignmentId
      ? 'nobody'
      : 'when needed'
const filledBy = (r: ChecklistDayRun) =>
  r.completedByName
    ? `${r.completedByName}, ${clock(r.completedAt)}`
    : r.startedByName
      ? `${r.startedByName} started ${clock(r.startedAt)}`
      : '–'
const handover = computed(() => (t.value?.handover?.note ? t.value.handover : null))

async function start(id: string) {
  starting.value = id
  try {
    const started = await run(() => checklistsApi.start(id), {
      failure: 'The checklist could not be started',
      invalidate: [checklistKeys.all],
    })
    if (started) await router.push({ name: 'checklist-run', params: { runId: started.id } })
  } finally {
    starting.value = null
  }
}
</script>

<template>
  <ErrorState
    v-if="today.isError.value && !t"
    :error="today.error.value"
    what="today's checklists"
    @retry="today.refetch()"
  />
  <div v-else-if="!t" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
  <div v-else class="today">
    <p class="muted small day">
      {{ formatDay(t.date) }} · {{ t.closed ? 'closed' : t.hours === 'always' ? 'open all day' : t.hours }}
    </p>

    <section v-if="handover" class="panel handover" aria-labelledby="today-handover">
      <header id="today-handover" class="panel-header">
        <i class="pi pi-arrow-right-arrow-left" aria-hidden="true" />
        Handover
        <span class="muted small normal ellipsis"
          >from {{ handover.checklistName }}{{ handover.date ? ` · ${formatDay(handover.date)}` : ''
          }}{{ handover.completedByName ? `, ${handover.completedByName}` : '' }}</span
        >
      </header>
      <p class="panel-body note">{{ handover.note }}</p>
    </section>

    <section class="panel" aria-labelledby="today-mine">
      <header id="today-mine" class="panel-header">For you</header>
      <ul v-if="mine.length" class="runs" aria-label="Your runs today">
        <li v-for="r in mine" :key="r.id" class="run" :class="{ overdue: dueText(r, now).startsWith('overdue') }">
          <span class="dot" :style="{ background: r.color ?? 'var(--pnmt-border)' }" aria-hidden="true" />
          <div class="what">
            <div class="name">{{ nameOf(r) }}</div>
            <div class="muted small">
              {{ dueText(r, now) }}<template v-if="r.items"> · {{ r.filled }} of {{ r.items }}</template>
            </div>
          </div>
          <Tag :value="stateLabel(r.state, r.late)" :severity="stateTone(r.state, r.late)" />
          <Button
            v-if="toFill(r.state)"
            as="router-link"
            :to="{ name: 'checklist-run', params: { runId: r.id } }"
            label="Fill"
            icon="pi pi-pencil"
            size="small"
            :aria-label="`Fill ${nameOf(r)}`"
          />
          <Button
            v-else-if="r.state !== 'Waiting'"
            as="router-link"
            :to="{ name: 'checklist-run', params: { runId: r.id } }"
            label="Open"
            size="small"
            text
            :aria-label="`Open ${nameOf(r)}`"
          />
        </li>
      </ul>
      <EmptyState
        v-else
        icon="pi pi-check-square"
        title="Nothing for you today."
        text="Runs that are yours show here."
      />
    </section>

    <section v-if="everyone" class="panel" aria-labelledby="today-everyone">
      <header id="today-everyone" class="panel-header">Everyone</header>
      <div class="table-wrap">
        <table v-if="everyone.length" class="table" aria-label="Every run of today">
          <thead>
            <tr>
              <th scope="col">Checklist</th>
              <th scope="col">For</th>
              <th scope="col">When</th>
              <th scope="col">State</th>
              <th scope="col">Filled by</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="r in everyone" :key="r.id">
              <td>
                <RouterLink :to="{ name: 'checklist-run', params: { runId: r.id } }">{{ nameOf(r) }}</RouterLink>
              </td>
              <td>{{ whoOf(r) }}</td>
              <td class="nowrap">{{ dueText(r, now) }}</td>
              <td><Tag :value="stateLabel(r.state, r.late)" :severity="stateTone(r.state, r.late)" /></td>
              <td class="muted">{{ filledBy(r) }}</td>
            </tr>
          </tbody>
        </table>
        <EmptyState
          v-else
          icon="pi pi-calendar"
          title="No runs today."
          text="Assignments make them; a closed day has none."
        />
      </div>
    </section>

    <section v-if="t.startable" class="panel" aria-labelledby="today-start">
      <header id="today-start" class="panel-header">
        Start a checklist
        <InputText
          v-model="search"
          size="small"
          placeholder="Search"
          aria-label="Search the checklists"
          class="search"
        />
      </header>
      <ul v-if="startable.length" class="runs" aria-label="Checklists to start">
        <li v-for="c in startable" :key="c.id" class="run">
          <span class="dot" :style="{ background: c.color ?? 'var(--pnmt-border)' }" aria-hidden="true" />
          <div class="what">
            <div class="name">{{ c.name }}</div>
            <div v-if="c.summary" class="muted small ellipsis">{{ c.summary }}</div>
          </div>
          <Button
            label="Start"
            icon="pi pi-play"
            size="small"
            outlined
            :loading="starting === c.id"
            :aria-label="`Start ${c.name}`"
            @click="start(c.id)"
          />
        </li>
      </ul>
      <p v-else class="panel-body muted">{{ search ? 'No checklist matches.' : 'No checklists yet.' }}</p>
    </section>
  </div>
</template>

<style scoped>
.today {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}

.day {
  margin: 0;
}

.normal {
  font-weight: 400;
}

.handover {
  border-left: 3px solid var(--p-amber-500);
}

.note {
  margin: 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.runs {
  list-style: none;
  margin: 0;
  padding: 0;
}

.run {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-3);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.run:last-child {
  border-bottom: 0;
}

.run.overdue .what .small {
  color: var(--p-red-700);
}

.dot {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  flex: none;
}

.what {
  flex: 1 1 auto;
  min-width: 0;
}

.name {
  font-weight: 500;
}

.search {
  margin-left: auto;
  font-weight: 400;
}

.table-wrap {
  overflow-x: auto;
}

.table {
  width: 100%;
  border-collapse: collapse;
}

.table th,
.table td {
  text-align: left;
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.table th {
  font-weight: 500;
  color: var(--pnmt-muted);
}
</style>
