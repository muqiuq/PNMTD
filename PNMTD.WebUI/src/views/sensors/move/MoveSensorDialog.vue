<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import { computed, ref, watch } from 'vue'
import { api, keys, type S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import HostChoice from '@/views/hosts/HostChoice.vue'
import { movesAlong } from './moveRules'

/**
 * Move to another host (docs/more-features-2-plan.md §1): an existing host or a new one made right here. Its events, notes and rule links
 * stay its own; what applies to a whole host (rules, responsibilities, the uptime) now comes from the new one.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ sensor: S['SensorDetail'] }>()
const queryClient = useQueryClient()
const { run, busy } = useActions()
const hostId = ref<string | null>(null)
const ready = ref(false)
const choice = ref<InstanceType<typeof HostChoice>>()
const intro = computed(() =>
  [
    `${props.sensor.name} is on ${props.sensor.host.name}.`,
    movesAlong(props.sensor),
    'Its events, notes and notification rules stay its own; rules and responsibilities for a whole host now come from the new host,',
    "and the old host's uptime no longer counts it.",
  ]
    .filter(Boolean)
    .join(' '),
)

watch(visible, (on) => {
  if (on) hostId.value = null
})

async function move() {
  const host = await run(() => choice.value!.resolve(), { failure: 'Host not created' })
  if (!host) return
  const from = props.sensor.host.id
  const moved = await run(() => api.sensors.move(props.sensor.id, host.id), {
    success: `${props.sensor.name} moved to ${host.name}`,
    failure: 'Not moved',
    invalidate: [keys.host(from), keys.host(host.id), keys.hosts, keys.sensors, keys.network, keys.udp],
  })
  if (!moved) return
  queryClient.setQueryData(keys.sensor(props.sensor.id), moved)
  visible.value = false
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Move to another host"
    modal
    :style="{ width: '36rem' }"
    :breakpoints="{ '640px': '95vw' }"
  >
    <form class="form" @submit.prevent="move">
      <p class="muted intro">{{ intro }}</p>
      <HostChoice
        ref="choice"
        v-model:host-id="hostId"
        v-model:ready="ready"
        :active="visible"
        :exclude="sensor.host.id"
      />
    </form>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button label="Move" icon="pi pi-arrow-right-arrow-left" :loading="busy" :disabled="!ready" @click="move" />
    </template>
  </Dialog>
</template>

<style scoped>
.intro {
  margin: 0;
}
</style>
