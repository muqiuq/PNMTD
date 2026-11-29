<script setup lang="ts">
import AutoComplete from 'primevue/autocomplete'
import Button from 'primevue/button'
import { ref } from 'vue'
import { api, type S } from '@/api/resources'

/**
 * Sensors by name (docs/logic-plan.md §8.2): the chosen ones as chips, a search to add one ("Host / Sensor"). Single: one, replaced by
 * the next pick. The search is the global one (Monitoring: View); what is chosen shows by the name the editor knows.
 */
const model = defineModel<string[]>({ required: true })
const props = withDefaults(
  defineProps<{
    labelOf: (id: string) => string
    inputId?: string
    label: string
    placeholder?: string
    disabled?: boolean
    single?: boolean
    /** Only some sensors: an event on a sensor writes to Simple sensors only (§4.3). */
    only?: S['SensorType'][]
    invalid?: boolean
  }>(),
  {
    inputId: undefined,
    placeholder: 'Type a sensor’s name…',
    disabled: false,
    single: false,
    only: undefined,
    invalid: false,
  },
)
const emit = defineEmits<{ picked: [sensor: S['SearchSensor']] }>()

const query = ref<string | S['SearchSensor'] | null>(null)
const found = ref<S['SearchSensor'][]>([])
async function search(event: { query: string }) {
  try {
    const sensors = (await api.search(event.query, 15)).sensors
    found.value = sensors
      .filter((s) => !props.only || props.only.includes(s.type))
      .filter((s) => !model.value.includes(s.id))
  } catch {
    found.value = []
  }
}
function pick(event: { value: S['SearchSensor'] }) {
  const s = event.value
  emit('picked', s)
  model.value = props.single ? [s.id] : [...model.value, s.id]
  query.value = null
}
const remove = (id: string) => (model.value = model.value.filter((x) => x !== id))
const optionLabel = (s: S['SearchSensor'] | string | null) =>
  !s || typeof s === 'string' ? (s ?? '') : `${s.hostName} / ${s.name}`
</script>

<template>
  <div class="sensor-picker">
    <ul v-if="model.length" class="chips" :aria-label="label">
      <li v-for="id in model" :key="id" class="chip">
        <i class="pi pi-gauge muted" aria-hidden="true" />
        <RouterLink :to="{ name: 'sensor', params: { id } }">{{ labelOf(id) }}</RouterLink>
        <Button
          v-if="!disabled"
          icon="pi pi-times"
          text
          rounded
          size="small"
          severity="secondary"
          :aria-label="`Remove ${labelOf(id)}`"
          @click="remove(id)"
        />
      </li>
    </ul>
    <AutoComplete
      v-if="!disabled && (!single || !model.length)"
      v-model="query"
      :input-id="inputId"
      :suggestions="found"
      :option-label="optionLabel"
      :placeholder="placeholder"
      :aria-label="label"
      :invalid="invalid"
      :delay="200"
      fluid
      @complete="search"
      @option-select="pick"
    />
    <Button v-else-if="!disabled && single && model.length" label="Change" size="small" text @click="model = []" />
  </div>
</template>

<style scoped>
.sensor-picker {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.chips {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1);
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 0 4px 0 8px;
  border: 1px solid var(--pnmt-border);
  border-radius: 999px;
  min-height: 28px;
}
</style>
