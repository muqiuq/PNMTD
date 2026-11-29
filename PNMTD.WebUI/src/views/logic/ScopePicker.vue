<script setup lang="ts">
import Checkbox from 'primevue/checkbox'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import { computed } from 'vue'
import type { S } from '@/api/resources'
import { importanceOptions } from '@/views/notifications/importance'
import type { DraftScope } from './draft'
import { useEditor } from './editorContext'
import SensorPicker from './SensorPicker.vue'

/**
 * The sensors a trigger covers (docs/logic-plan.md §4.1): specific sensors, every sensor of hosts, or everything (from an importance up),
 * minus sensors taken out. The notification rules' scopes in the words of their scope picker (RuleScopes.vue), plus direct sensors; that
 * one saves itself to a rule, so the editor has this one, which edits the draft.
 */
const scope = defineModel<DraftScope>({ required: true })
defineProps<{ error?: string }>()
const { canEdit, nameOf, remember, pickers } = useEditor()

const importance = computed({
  get: () => scope.value.importanceAtLeast ?? 'Low',
  set: (v) => (scope.value.importanceAtLeast = v === 'Low' ? null : v),
})
const everythingOptions = [
  { label: 'Every sensor, of any importance', value: 'Low' as const },
  ...importanceOptions
    .filter((o) => o.value !== 'Low')
    .map((o) => ({ label: `Every sensor of importance ${o.label} or higher`, value: o.value })),
]
const sensorLabel = (id: string) => {
  const n = nameOf('Sensor', id)
  return n || '?'
}
const picked = (s: S['SearchSensor']) => remember('Sensor', s.id, s.name, s.hostName)
function pickHosts(ids: string[]) {
  scope.value.hostIds = ids
  for (const id of ids) {
    const o = pickers.hosts.value.find((h) => h.value === id)
    if (o) remember('Host', id, o.label)
  }
}
const covers = computed(() => {
  const s = scope.value
  if (s.everything) return true
  return s.sensorIds.length > 0 || s.hostIds.length > 0
})
</script>

<template>
  <div class="scope" data-test="logic-scope">
    <div class="field">
      <label for="logic-scope-sensors">Sensors</label>
      <SensorPicker
        v-model="scope.sensorIds"
        input-id="logic-scope-sensors"
        label="Sensors"
        :label-of="sensorLabel"
        :disabled="!canEdit || scope.everything"
        :invalid="!!error"
        @picked="picked"
      />
    </div>
    <div class="field">
      <label for="logic-scope-hosts">Every sensor of these hosts</label>
      <MultiSelect
        :model-value="scope.hostIds"
        input-id="logic-scope-hosts"
        :options="pickers.hosts.value"
        option-label="label"
        option-value="value"
        display="chip"
        filter
        placeholder="No host"
        :disabled="!canEdit || scope.everything"
        aria-label="Hosts"
        @update:model-value="pickHosts"
      />
    </div>
    <label class="check">
      <Checkbox v-model="scope.everything" binary input-id="logic-scope-everything" :disabled="!canEdit" />
      <span>Everything</span>
    </label>
    <div v-if="scope.everything" class="field">
      <Select
        v-model="importance"
        :options="everythingOptions"
        option-label="label"
        option-value="value"
        :disabled="!canEdit"
        aria-label="From an importance up"
      />
      <small class="field-hint">A sensor's importance is its own, or else its host's.</small>
    </div>
    <div v-if="covers" class="field">
      <label for="logic-scope-exclude">Except these sensors</label>
      <SensorPicker
        v-model="scope.excludeSensorIds"
        input-id="logic-scope-exclude"
        label="Excluded sensors"
        placeholder="Take a sensor out…"
        :label-of="sensorLabel"
        :disabled="!canEdit"
        @picked="picked"
      />
    </div>
    <small v-if="error" class="field-error">{{ error }}</small>
  </div>
</template>

<style scoped>
.scope {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}
</style>
