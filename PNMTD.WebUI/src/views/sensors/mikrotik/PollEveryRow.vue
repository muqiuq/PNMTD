<script setup lang="ts">
import { ref } from 'vue'
import { ApiError } from '@/api/client'
import type { S } from '@/api/resources'
import InlineField from '@/components/InlineField.vue'
import PollEveryField from './PollEveryField.vue'
import { connectionText, DEFAULT_POLL, pollError, pollLabel } from './pollInterval'

/**
 * A router's *Poll every* in the Configuration box (docs/fix-run1-plan.md §6.1), instead of the Interval in seconds: the presets
 * of PollEveryField, saved where it is shown, with what each poll does.
 */
const props = defineProps<{
  sensor: S['SensorDetail']
  readonly: boolean
  save: (patch: Partial<S['SensorRequest']>) => Promise<unknown>
}>()

const draft = ref<number | undefined>(undefined)
async function saveInterval() {
  const error = pollError(draft.value)
  if (error) throw new ApiError(400, { code: 'validation_failed', errors: { interval: [error] } })
  await props.save({ interval: draft.value })
}
</script>

<template>
  <dt>Poll every</dt>
  <dd>
    <InlineField
      :value="pollLabel(sensor.interval)"
      type="custom"
      label="Poll every"
      field="interval"
      :readonly="readonly"
      :save="saveInterval"
      @edit="draft = sensor.interval || DEFAULT_POLL"
    >
      <template #editor>
        <PollEveryField v-model="draft" input-id="router-row-poll" />
      </template>
    </InlineField>
    <small class="field-hint">{{ connectionText(sensor.mikrotik?.mode) }}.</small>
  </dd>
</template>
