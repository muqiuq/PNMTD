<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import { computed } from 'vue'
import { checklistScheduleApi, checklistScheduleKeys } from '@/api/checklistSchedule'
import { formatDay } from '@/format'
import { clock } from './schedule'

/**
 * The handover at the top of a run (docs/checklists-plan.md §5.2, §8.3): the last completed run of its chain and its note, so the
 * morning's responsible reads what the evening's left. For whoever may see the run (Checklists: View, or its assignee); nothing when
 * there is no run before it. A run without a note before it says so in a line.
 */
const props = defineProps<{ runId: string }>()
const handover = useQuery({
  queryKey: computed(() => checklistScheduleKeys.handover(props.runId)),
  queryFn: () => checklistScheduleApi.handover(props.runId),
  staleTime: 60_000,
})
const h = computed(() => handover.data.value ?? null)
const from = computed(() => {
  const v = h.value
  if (!v) return ''
  const name = v.assignmentName ? `${v.checklistName} (${v.assignmentName})` : v.checklistName
  const when = v.date ? formatDay(v.date) : ''
  const by = v.completedByName ? `, ${v.completedByName}` : ''
  return `${name}${when ? ` · ${when}` : ''}${v.completedAt ? ` ${clock(v.completedAt)}` : ''}${by}`
})
</script>

<template>
  <section v-if="h && h.note" class="panel handover" aria-labelledby="handover-title">
    <header id="handover-title" class="panel-header">
      <i class="pi pi-arrow-right-arrow-left" aria-hidden="true" />
      <span>Handover</span>
      <span class="muted normal small ellipsis">from {{ from }}</span>
      <span v-if="h.problems" class="problems small"
        ><i class="pi pi-exclamation-triangle" aria-hidden="true" /> {{ h.problems }}
        {{ h.problems === 1 ? 'problem' : 'problems' }}</span
      >
    </header>
    <p class="panel-body note">{{ h.note }}</p>
  </section>
  <p v-else-if="h" class="muted small no-note">No handover note from {{ from }}.</p>
</template>

<style scoped>
.handover {
  border-left: 3px solid var(--p-amber-500);
}

.normal {
  font-weight: 400;
}

.note {
  margin: 0;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.problems {
  margin-left: auto;
  color: var(--p-amber-700);
  white-space: nowrap;
}

.no-note {
  margin: 0;
}
</style>
