<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Message from 'primevue/message'
import { computed } from 'vue'
import { api, keys } from '@/api/resources'
import { stripText } from './rolloutFormat'

/**
 * While a rollout hasn't ended (docs/fix-run1-plan.md §8.4.3): "1 rollout running: 12 of 40" on Admin → Servers, linking to it (or
 * to the list for several); a warning when one waits for a person.
 */
const running = useQuery({
  queryKey: [...keys.rollouts, 'running'],
  queryFn: api.rollouts.running,
  refetchInterval: 10_000,
})
const items = computed(() => running.data.value ?? [])
const text = computed(() => stripText(items.value))
const waiting = computed(() => items.value.some((r) => r.needsPerson))
const to = computed(() =>
  items.value.length === 1 ? { name: 'rollout', params: { id: items.value[0]!.id } } : { name: 'servers-rollouts' },
)
</script>

<template>
  <Message v-if="text" :severity="waiting ? 'warn' : 'info'" :closable="false" size="small" class="strip">
    <RouterLink :to="to">{{ text }}</RouterLink><template v-if="waiting">, one waits for a person</template>
  </Message>
</template>
