<script setup lang="ts">
import type { RoadStatusItem } from './types'
import { dayTime } from './format'

// The status line (docs/roadboard-plan.md §8): one line for everyone on the road; the caller shows it only when it has text.
defineProps<{ status: RoadStatusItem; timeZone: string }>()

const symbols: Record<string, string> = { Alert: '▲', Warning: '▲', Maintenance: '■', Information: '●', Success: '✓' }
</script>

<template>
  <div class="road-status" :class="status.kind" role="status">
    <span class="sym" aria-hidden="true">{{ symbols[status.kind] ?? '●' }}</span>
    <div>
      <div class="text">{{ status.text }}</div>
      <div class="by">
        {{ status.source === 'Cookie' ? 'Cookie' : (status.setByName ?? 'PNMT') }}
        <template v-if="status.setAt"> · since {{ dayTime(status.setAt, timeZone) }}</template>
        <template v-if="status.until"> · until {{ dayTime(status.until, timeZone) }}</template>
      </div>
    </div>
  </div>
</template>
