<script setup lang="ts">
import { computed } from 'vue'
import type { RoadElementData } from './types'
import RoadElementView from './RoadElementView.vue'

// Page 1 (docs/roadboard-plan.md §7.3): the elements in order; errors and warnings share a row when they are next to each other.
const props = defineProps<{ elements: RoadElementData[]; timeZone: string; stale?: boolean }>()

const halves = computed(() => {
  const set = new Set<string>()
  const list = props.elements
  for (let i = 0; i + 1 < list.length; i++) {
    const a = list[i]!.type
    const b = list[i + 1]!.type
    if ((a === 'Errors' && b === 'Warnings') || (a === 'Warnings' && b === 'Errors')) {
      set.add(list[i]!.id)
      set.add(list[i + 1]!.id)
      i++
    }
  }
  return set
})
</script>

<template>
  <div class="road-page">
    <div class="road-elements">
      <RoadElementView
        v-for="e in elements"
        :key="e.id"
        :element="e"
        :time-zone="timeZone"
        :half="halves.has(e.id)"
        :stale="stale"
      />
      <div v-if="elements.length === 0" class="road-empty">Nothing to show for you here. Ask an admin.</div>
    </div>
  </div>
</template>
