<script setup lang="ts">
import { computed } from 'vue'
import type { S } from '@/api/resources'
import { progressParts, progressText } from './rolloutFormat'

/**
 * A rollout's progress (docs/fix-run1-plan.md §8.4.3): one bar of every server, done, running, waiting, failed and skipped, with
 * "12 of 40"; the parts' counts in its label for screen readers and its title for the mouse.
 */
const props = defineProps<{ counts: S['RolloutCounts']; compact?: boolean }>()
const parts = computed(() => progressParts(props.counts))
const label = computed(
  () => `${progressText(props.counts)} done` + parts.value.map((p) => `, ${p.count} ${p.label}`).join(''),
)
</script>

<template>
  <div class="progress" :class="{ compact }">
    <div class="bar" role="img" :aria-label="label" :title="label">
      <span v-for="p in parts" :key="p.key" :class="['part', p.key]" :style="{ width: `${p.percent}%` }" />
    </div>
    <span class="text small">{{ progressText(counts) }}</span>
  </div>
</template>

<style scoped>
.progress {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-width: 10rem;
}

.bar {
  display: flex;
  flex: 1;
  height: 8px;
  overflow: hidden;
  border-radius: 4px;
  background: var(--pnmt-border);
}

.compact .bar {
  height: 6px;
}

.part {
  height: 100%;
}

.done {
  background: var(--pnmt-ok);
}

.running {
  background: var(--p-blue-500);
}

.waiting {
  background: var(--pnmt-border);
}

.failed {
  background: var(--pnmt-fail);
}

.skipped {
  background: var(--pnmt-muted);
  opacity: 0.5;
}

.text {
  white-space: nowrap;
}

.small {
  font-size: 0.857rem;
}
</style>
