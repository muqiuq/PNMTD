<script setup lang="ts">
import { designs, saveDesign, swatch } from '@/roadboard/designs'
import { road } from './state'
import { maybeUnicorn } from './unicorn'

/**
 * The design of this browser (docs/roadboard-plan.md §11.1): the admin UI's designs, and Default, which follows the phone's light or dark.
 * Stored in the browser only, and kept when the device is disconnected.
 */
function choose(id: string | null) {
  if (road.design === id) return
  road.design = id
  saveDesign(id)
  maybeUnicorn()
}
</script>

<template>
  <div class="road-designs" role="group" aria-label="Design">
    <button class="road-design" :aria-pressed="road.design === null" data-test="design-default" @click="choose(null)">
      <span class="mini" aria-hidden="true"
        ><span class="bar" /><span class="body"><span class="line" /><span class="dot" /></span
      ></span>
      Default
    </button>
    <button
      v-for="d in designs"
      :key="d.id"
      class="road-design"
      :aria-pressed="road.design === d.id"
      :title="d.line"
      :data-test="`design-${d.id}`"
      @click="choose(d.id)"
    >
      <span class="mini" :style="swatch(d)" aria-hidden="true"
        ><span class="bar" /><span class="body"><span class="line" /><span class="dot" /></span
      ></span>
      {{ d.name }}
    </button>
  </div>
</template>
