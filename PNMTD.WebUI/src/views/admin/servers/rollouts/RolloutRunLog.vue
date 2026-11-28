<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import ProgressSpinner from 'primevue/progressspinner'
import { api, keys } from '@/api/resources'
import ErrorState from '@/components/ErrorState.vue'
import AptLog from '@/views/sensors/linux/updates/AptLog.vue'

/** A server's run in a rollout (docs/fix-run1-plan.md §8.4.3): its log, live and downloadable, as on the server's OS updates tab. */
const props = defineProps<{ sensorId: string; runId: string }>()
const run = useQuery({
  queryKey: [...keys.osUpdatesServer(props.sensorId), 'run', props.runId],
  queryFn: () => api.linux.osUpdates.run(props.sensorId, props.runId),
})
</script>

<template>
  <ErrorState v-if="run.isError.value" :error="run.error.value" what="the run" @retry="run.refetch()" />
  <ProgressSpinner v-else-if="!run.data.value" style="width: 24px; height: 24px" />
  <AptLog v-else :sensor-id="sensorId" :run="run.data.value.run" height="18rem" @finished="run.refetch()" />
</template>
