<script setup lang="ts">
import InputNumber from 'primevue/inputnumber'
import Select from 'primevue/select'
import { computed, ref, watch } from 'vue'
import { MAX_POLL, POLL_PRESETS } from './pollInterval'

/**
 * *Poll every* (docs/fix-run1-plan.md §6.1): 1, 5, 15 or 60 minutes, or a custom number of minutes or hours, from 1 minute to 24
 * hours, as CheckEveryField. The model is the interval in seconds, undefined while a custom one is empty.
 */
const model = defineModel<number | undefined>({ required: true })
defineProps<{ inputId: string; invalid?: boolean }>()

const CUSTOM = 'custom'
const MINUTE = 60
const HOUR = 3_600
const isPreset = (seconds: number | undefined) => POLL_PRESETS.some((p) => p.seconds === seconds)
const unitOf = (seconds: number) => (seconds % HOUR === 0 ? 'hours' : 'minutes')
const size = (unit: 'minutes' | 'hours') => (unit === 'hours' ? HOUR : MINUTE)
const choice = ref<number | typeof CUSTOM>(isPreset(model.value) ? model.value! : CUSTOM)
const unit = ref<'minutes' | 'hours'>(typeof model.value === 'number' ? unitOf(model.value) : 'minutes')
const amount = ref<number | null>(typeof model.value === 'number' ? Math.round(model.value / size(unit.value)) : null)

// Another router, or a reset: the field follows the model when it changes from outside.
watch(model, (seconds) => {
  if (seconds === customSeconds() && choice.value === CUSTOM) return
  if (isPreset(seconds)) {
    choice.value = seconds!
  } else if (typeof seconds === 'number') {
    choice.value = CUSTOM
    unit.value = unitOf(seconds)
    amount.value = Math.round(seconds / size(unit.value))
  }
})

function customSeconds(): number | undefined {
  return amount.value === null ? undefined : amount.value * size(unit.value)
}

const options = computed(() => [
  ...POLL_PRESETS.map((p) => ({ label: p.label, value: p.seconds })),
  { label: 'Custom…', value: CUSTOM },
])

function choose(value: number | typeof CUSTOM) {
  choice.value = value
  if (value === CUSTOM) {
    if (amount.value === null && typeof model.value === 'number') {
      unit.value = unitOf(model.value)
      amount.value = Math.round(model.value / size(unit.value))
    }
    model.value = customSeconds()
  } else {
    model.value = value
  }
}

function setAmount(value: number | null) {
  amount.value = value
  model.value = customSeconds()
}

function setUnit(value: 'minutes' | 'hours') {
  unit.value = value
  model.value = customSeconds()
}
</script>

<template>
  <div class="poll-every">
    <Select
      :model-value="choice"
      :options="options"
      option-label="label"
      option-value="value"
      :input-id="inputId"
      :invalid="invalid"
      aria-label="Poll every"
      @update:model-value="choose"
    />
    <template v-if="choice === CUSTOM">
      <InputNumber
        :model-value="amount"
        :min="1"
        :max="MAX_POLL / size(unit)"
        :use-grouping="false"
        :invalid="invalid"
        aria-label="Interval"
        class="amount"
        @update:model-value="setAmount"
      />
      <Select
        :model-value="unit"
        :options="[
          { label: 'minutes', value: 'minutes' },
          { label: 'hours', value: 'hours' },
        ]"
        option-label="label"
        option-value="value"
        aria-label="Unit"
        @update:model-value="setUnit"
      />
    </template>
  </div>
</template>

<style scoped>
.poll-every {
  display: flex;
  gap: 0.5rem;
  flex-wrap: wrap;
  align-items: center;
}
.amount :deep(input) {
  width: 6rem;
}
</style>
