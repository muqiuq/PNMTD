<script setup lang="ts">
import { computed } from 'vue'
import type { S } from '@/api/resources'
import InlineField from '@/components/InlineField.vue'
import { canAcknowledgeType } from './acknowledge'

/**
 * Acknowledging in the Configuration box (docs/fix-run1-plan.md §4.1, §4.2), for SIMPLE, VALUECHECK, HEARTBEAT and
 * HEARTBEAT_VALUECHECK: whether a person may, and what it writes, a success code (0 to 399) and the message's start. Monitoring:
 * Edit, as the sensor's other settings.
 */
const props = defineProps<{
  sensor: S['SensorDetail']
  readonly: boolean
  save: (patch: Partial<S['SensorRequest']>) => Promise<unknown>
}>()
const shown = computed(() => canAcknowledgeType(props.sensor.type))
</script>

<template>
  <template v-if="shown">
    <dt>Acknowledgeable</dt>
    <dd>
      <InlineField
        :value="sensor.acknowledgeable"
        type="bool"
        label="Acknowledgeable"
        field="acknowledgeable"
        :readonly="readonly"
        :save="(v) => save({ acknowledgeable: Boolean(v) })"
      />
      <small class="field-hint">A person with Monitoring: Acknowledge can set it OK until its next event.</small>
    </dd>
    <template v-if="sensor.acknowledgeable">
      <dt>Acknowledgement code</dt>
      <dd>
        <InlineField
          :value="sensor.acknowledgeCode"
          type="number"
          label="Acknowledgement code"
          field="acknowledgeCode"
          :readonly="readonly"
          :save="(v) => save({ acknowledgeCode: Number(v) })"
        />
        <small class="field-hint">0–399, a success; 201 by default</small>
      </dd>
      <dt>Acknowledgement message</dt>
      <dd>
        <InlineField
          :value="sensor.acknowledgeMessage"
          label="Acknowledgement message"
          field="acknowledgeMessage"
          :readonly="readonly"
          :save="(v) => save({ acknowledgeMessage: String(v ?? '') })"
        />
        <small class="field-hint">“by” and the person’s name follow it</small>
      </dd>
    </template>
  </template>
</template>
