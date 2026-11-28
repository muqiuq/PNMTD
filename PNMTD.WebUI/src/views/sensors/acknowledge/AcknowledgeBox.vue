<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import { computed, ref, toRef } from 'vue'
import { api, keys, type S } from '@/api/resources'
import { isProblem } from '@/api/statusCodes'
import SinceText from '@/components/SinceText.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { useActions } from '@/composables/useActions'
import { usesGracePeriod } from '@/composables/useLookups'
import { useSession } from '@/stores/session'
import SensorAlarmsPanel from '../alarms/SensorAlarmsPanel.vue'
import { useSensorAlarms } from '../alarms/useSensorAlarms'
import AcknowledgeDialog from './AcknowledgeDialog.vue'

/**
 * The top of the Configuration box (docs/fix-run1-plan.md §4.3), one box for what there is to acknowledge: an acknowledgeable
 * sensor that isn't OK, with its state, since when, and *Acknowledge…*; Monitoring: Acknowledge. With `alarms` (a server or a
 * router, §5.6, §6.2) its alarms' rows in the same box, while it has any, each acknowledged in the same dialog.
 */
const props = withDefaults(defineProps<{ sensor: S['SensorDetail']; alarms?: boolean }>(), { alarms: false })
const sensorAlarms = useSensorAlarms(
  toRef(() => props.sensor.id),
  toRef(() => props.alarms),
)
const hasAlarms = computed(
  () => props.alarms && (sensorAlarms.open.value.length > 0 || sensorAlarms.ended.value.length > 0),
)
const session = useSession()
const queryClient = useQueryClient()
const { run } = useActions()

const canAcknowledge = computed(() => session.can('Monitoring', 'Acknowledge'))
const due = computed(() => canAcknowledge.value && props.sensor.acknowledgeable && isProblem(props.sensor.state))
const name = computed(() => `${props.sensor.host.name} / ${props.sensor.name}`)
const heartbeat = computed(() =>
  usesGracePeriod(props.sensor.type)
    ? 'A heartbeat fails again after its interval and grace period if nothing arrives.'
    : null,
)

const open = ref(false)
const busy = ref(false)
async function acknowledge(note: string | null) {
  busy.value = true
  try {
    const updated = await run(() => api.sensors.acknowledge(props.sensor.id, { note, confirmed: true }), {
      success: 'Acknowledged',
      failure: 'Not acknowledged',
      invalidate: [keys.events, keys.host(props.sensor.host.id), keys.hosts],
    })
    if (updated) {
      queryClient.setQueryData(keys.sensor(props.sensor.id), updated)
      open.value = false
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div v-if="due || hasAlarms" class="acknowledge-box" role="group" aria-label="To acknowledge">
    <div v-if="due" class="line">
      <StatusBadge :status="sensor.state" />
      <span class="muted">since <SinceText :since="sensor.failingSince" /></span>
      <Button label="Acknowledge…" icon="pi pi-check" size="small" class="go" @click="open = true" />
    </div>
    <SensorAlarmsPanel v-if="hasAlarms" :sensor-id="sensor.id" :name="name" embedded />
    <AcknowledgeDialog
      v-model:visible="open"
      :header="`Acknowledge ${sensor.name}?`"
      :name="name"
      :code="sensor.acknowledgeCode"
      :message="sensor.acknowledgeMessage"
      :extra="heartbeat"
      :busy="busy"
      @confirm="acknowledge"
    />
  </div>
</template>

<style scoped>
.acknowledge-box {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
  background: var(--pnmt-bg);
}

.line {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.go {
  margin-left: auto;
}
</style>
