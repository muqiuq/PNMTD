<script setup lang="ts">
import { computed, inject, onBeforeUnmount, ref, watch } from 'vue'
import { severities, severityLabel } from '@/shared/zabbix'
import FitList from '../FitList.vue'
import { motionKey } from '../inject'
import { defaultOpenSeverities } from '../layout'
import { since, type BoardTime } from '../time'
import type { BoardElement, BoardElementData, BoardProblem } from '../types'

/**
 * Open Zabbix problems (docs/zabbix-open-problems-plan.md §4, §5): only the open ones of the chosen severities, worst first as the server
 * orders them. A Disaster row is filled in Disaster's colour and blinks: on in even seconds, off in odd ones, by the wall clock, so
 * every blinking row on a board is in step, a row that arrives later too. It stays filled, without blinking, when the element's Blink
 * or the board's Motion is off, or the screen asks for reduced motion.
 */
const props = defineProps<{
  element: BoardElement
  data: BoardElementData
  fit: boolean
  time: BoardTime
  now: number
}>()

const motion = inject(motionKey, ref(true))
const problems = computed(() => props.data.problems ?? [])

/** "No open problems", naming the severities when the element doesn't show all six: a tick under a filter isn't "all clear". */
const empty = computed(() => {
  const chosen = props.element.settings.severities ?? defaultOpenSeverities
  const shown = severities.filter((s) => chosen.includes(s)).map(severityLabel)
  if (shown.length === 0 || shown.length === severities.length) return '✓ No open problems'
  const named = shown.length === 1 ? shown[0] : `${shown.slice(0, -1).join(', ')} or ${shown[shown.length - 1]}`
  return `✓ No open ${named} problems`
})

const blinking = computed(
  () => props.element.settings.blink && motion.value && problems.value.some((p) => p.severity === 'Disaster'),
)
const off = ref(false)
let timer: ReturnType<typeof setTimeout> | null = null

/** The phase of the wall clock's second, then again just after the next whole second. */
function tick() {
  const now = Date.now()
  off.value = Math.floor(now / 1000) % 2 === 1
  timer = setTimeout(tick, 1000 - (now % 1000) + 5)
}

function stop() {
  if (timer) clearTimeout(timer)
  timer = null
  off.value = false
}

watch(
  blinking,
  (on) => {
    stop()
    if (on) tick()
  },
  { immediate: true },
)
onBeforeUnmount(stop)

function rowAttrs(p: BoardProblem): Record<string, string | undefined> {
  return {
    class: 'board-open-row',
    'data-sev': p.severity,
    'data-blink': p.severity === 'Disaster' && blinking.value ? (off.value ? 'off' : 'on') : undefined,
  }
}
</script>

<template>
  <p v-if="!problems.length" class="board-good">{{ empty }}</p>
  <FitList v-else :items="problems" :fit="fit" :more="data.more" :key-of="(p) => p.eventId" :row-attrs="rowAttrs">
    <template #default="{ item }">
      <span class="board-sev" :data-sev="item.severity">{{ severityLabel(item.severity) }}</span>
      <span class="board-grow">
        <strong>{{ item.host }}</strong> · {{ item.name }}
      </span>
      <span v-if="item.acknowledged" class="board-open-ack">✓ ack</span>
      <span class="board-muted">since {{ time.when(item.started) }} ({{ since(item.started, now) }})</span>
    </template>
  </FitList>
</template>
