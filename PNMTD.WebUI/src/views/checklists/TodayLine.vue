<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import { computed } from 'vue'
import { checklistScheduleApi, checklistScheduleKeys } from '@/api/checklistSchedule'
import { useSession } from '@/stores/session'
import { todayLine } from './schedule'

/**
 * The dashboard's line for the assignee (docs/checklists-plan.md §8.4): while a run of theirs is open, "Your morning check is due at
 * 09:00 · Fill", one line per run, overdue ones in red. For everyone signed in, rights or not: one's own runs need none.
 */
const session = useSession()
const today = useQuery({
  queryKey: checklistScheduleKeys.today(true),
  queryFn: () => checklistScheduleApi.today(true),
  refetchInterval: 60_000,
  staleTime: 30_000,
  enabled: computed(() => !!session.user),
})
const now = computed(() => today.dataUpdatedAt.value || Date.now())
const open = computed(() =>
  (today.data.value?.mine ?? []).filter((r) => r.state === 'Open' || r.state === 'InProgress'),
)
const overdue = (dueAt: string | null) => !!dueAt && Date.parse(dueAt) <= now.value
</script>

<template>
  <section v-if="open.length" class="today-line" aria-label="Your checklists today">
    <p v-for="r in open" :key="r.id" class="line" :class="{ overdue: overdue(r.dueAt) }">
      <i class="pi pi-check-square" aria-hidden="true" />
      <span>{{ todayLine(r, now) }}</span>
      <span v-if="r.items" class="muted small">{{ r.filled }} of {{ r.items }}</span>
      <RouterLink :to="{ name: 'checklist-run', params: { runId: r.id } }" class="fill">Fill</RouterLink>
    </p>
  </section>
</template>

<style scoped>
.today-line {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border: 1px solid var(--p-blue-200);
  border-left: 3px solid var(--p-blue-500);
  border-radius: var(--p-border-radius-md);
  background: var(--pnmt-panel);
}

.line {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  margin: 0;
  flex-wrap: wrap;
}

.line.overdue > i,
.line.overdue > span:first-of-type {
  color: var(--p-red-700);
}

.fill {
  font-weight: 600;
}

.fill::before {
  content: '·';
  margin-right: var(--pnmt-space-2);
  color: var(--pnmt-muted);
}
</style>
