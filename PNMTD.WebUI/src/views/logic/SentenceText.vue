<script setup lang="ts">
import type { Segment } from './sentence'

/** The sentence of a logic (docs/logic-plan.md §8.1), its names and what matters in bold. */
defineProps<{ segments: Segment[] }>()
</script>

<template>
  <span class="sentence"
    ><template v-for="(s, i) in segments" :key="i"
      ><strong v-if="s.strong">{{ s.text }}</strong
      ><template v-else>{{ s.text }}</template></template
    ></span
  >
</template>

<style scoped>
.sentence strong {
  font-weight: 600;
}
</style>
