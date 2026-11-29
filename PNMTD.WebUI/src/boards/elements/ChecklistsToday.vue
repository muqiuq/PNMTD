<script setup lang="ts">
import { computed } from 'vue'
import FitList from '../FitList.vue'
import type { BoardTime } from '../time'
import type { BoardChecklistRun, BoardElementData } from '../types'

/**
 * Today's checklist runs (docs/checklists-plan.md §8.4), in the order they open: each with its tone as a mark and a glyph (green done,
 * amber late or with problems, red missed, grey skipped, outlined open or waiting), the checklist and assignment, its state with the
 * time, and who, as the board names people.
 */
const props = defineProps<{ data: BoardElementData; fit: boolean; time: BoardTime }>()
const today = computed(() => props.data.checklistsToday)

const glyph = { Done: '✓', Attention: '!', Missed: '✕', Skipped: '–', Open: '' } as const

function line(run: BoardChecklistRun): string {
  const at = (when: string | null | undefined) => (when ? props.time.time(when) : '')
  switch (run.state) {
    case 'Done':
      return run.late ? `done late ${at(run.completedAt)}` : `done ${at(run.completedAt)}`
    case 'DoneWithProblems':
      return `${run.problems === 1 ? '1 problem' : `${run.problems} problems`} · ${at(run.completedAt)}`
    case 'Missed':
      return 'missed'
    case 'Skipped':
      return 'skipped'
    case 'Waiting':
      return run.opensAt ? `opens ${at(run.opensAt)}` : 'waiting'
    default:
      return run.dueAt ? `due ${at(run.dueAt)}` : 'open'
  }
}
const who = (run: BoardChecklistRun) => run.completedBy ?? run.assignedTo
</script>

<template>
  <div v-if="today" class="checklists-today">
    <p v-if="!today.runs.length" class="board-muted">
      {{ today.closed ? 'Closed today: no checklists.' : 'No checklists today.' }}
    </p>
    <FitList v-else :items="today.runs" :fit="fit" :more="data.more" :key-of="(r) => r.runId">
      <template #default="{ item }">
        <span class="mark" :data-tone="item.tone" :aria-label="item.state">{{ glyph[item.tone] }}</span>
        <span class="board-grow"
          >{{ item.checklist }}<span v-if="item.assignment" class="board-muted"> · {{ item.assignment }}</span></span
        >
        <span class="state" :data-tone="item.tone">{{ line(item) }}</span>
        <span v-if="who(item)" class="board-muted who">{{ who(item) }}</span>
      </template>
    </FitList>
  </div>
</template>

<style scoped>
.checklists-today p {
  margin: 0;
}

.mark {
  flex: 0 0 auto;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 1.1em;
  height: 1.1em;
  border-radius: 0.25em;
  font-size: 0.85em;
  font-weight: 700;
  line-height: 1;
  border: 0.12em solid transparent;
  align-self: center;
}

.mark[data-tone='Done'] {
  background: var(--board-ok);
  color: var(--board-ok-on);
}

.mark[data-tone='Attention'] {
  background: var(--board-warn);
  color: var(--board-warn-on);
}

.mark[data-tone='Missed'] {
  background: var(--board-fail);
  color: var(--board-fail-on);
}

.mark[data-tone='Skipped'] {
  background: var(--board-unknown);
  color: var(--board-unknown-on);
}

.mark[data-tone='Open'] {
  border-color: var(--board-muted);
}

.state {
  white-space: nowrap;
}

.state[data-tone='Missed'] {
  color: var(--board-fail);
  font-weight: 700;
}

.who {
  white-space: nowrap;
}
</style>
