<script setup lang="ts">
import type { ChecklistPlanMark } from '@/api/checklistSchedule'
import { markIcon, markKind, stateLabel } from './schedule'

/**
 * The availability plan's day marks (docs/checklists-plan.md §8.3): the day's runs of day's-responsible assignments as small marks, done,
 * late, with problems, missed or open, each a link to its run. Planning stays the plan's comment and notes (§16, question 11).
 */
defineProps<{ marks: readonly ChecklistPlanMark[] }>()
const title = (m: ChecklistPlanMark) =>
  `${m.checklistName}${m.assignmentName ? ` (${m.assignmentName})` : ''}: ${stateLabel(m.state, m.late)}${m.assigneeName ? `, ${m.assigneeName}` : ''}`
</script>

<template>
  <span v-if="marks.length" class="marks" role="list" aria-label="Checklists">
    <span v-for="m in marks" :key="m.runId" role="listitem" class="item">
      <RouterLink
        class="mark"
        :class="markKind(m)"
        :to="{ name: 'checklist-run', params: { runId: m.runId } }"
        :title="title(m)"
        :aria-label="title(m)"
        @mousedown.stop
      >
        <i :class="markIcon[markKind(m)]" aria-hidden="true" />
      </RouterLink>
    </span>
  </span>
</template>

<style scoped>
.marks {
  display: inline-flex;
  gap: 2px;
  vertical-align: middle;
}

.item,
.mark {
  display: inline-flex;
  font-size: 0.75rem;
  line-height: 1;
  text-decoration: none;
}

.mark.done {
  color: var(--p-green-600);
}

.mark.late,
.mark.problems {
  color: var(--p-amber-600);
}

.mark.missed {
  color: var(--p-red-600);
}

.mark.open {
  color: var(--p-blue-600);
}

.mark.other {
  color: var(--pnmt-muted);
}
</style>
