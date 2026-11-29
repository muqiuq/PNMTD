<script setup lang="ts">
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Menu from 'primevue/menu'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import { ref } from 'vue'
import type { DayOfWeek, LogicConditionKind, LogicSensorState, LogicTimeWhen } from '@/api/logic'
import type { S } from '@/api/resources'
import { newCondition, type DraftCondition } from './draft'
import { useEditor } from './editorContext'
import { restOf } from './errors'
import { conditionLabels, sensorStateLabels, timeLabels } from './labels'
import SensorPicker from './SensorPicker.vue'

/**
 * Only if (docs/logic-plan.md §4.2): all must hold. Time (working hours and closed days by the availability plan, or weekdays and
 * from–to in PNMT's time zone), another sensor's state, how often the trigger matched, how many of its sensors are not OK now.
 */
const conditions = defineModel<DraftCondition[]>({ required: true })
const { canEdit, nameOf, remember, errors } = useEditor()

const menu = ref<InstanceType<typeof Menu> | null>(null)
const kinds: LogicConditionKind[] = ['Time', 'Sensor', 'HowOften', 'HowMany']
const addItems = kinds.map((k) => ({ label: conditionLabels[k], command: () => add(k) }))
function add(kind: LogicConditionKind) {
  conditions.value = [...conditions.value, newCondition(kind)]
}
const remove = (c: DraftCondition) => (conditions.value = conditions.value.filter((x) => x.uid !== c.uid))

const times = (Object.keys(timeLabels) as LogicTimeWhen[]).map((value) => ({ value, label: timeLabels[value] }))
const days: { value: DayOfWeek; label: string }[] = [
  { value: 'Monday', label: 'Mon' },
  { value: 'Tuesday', label: 'Tue' },
  { value: 'Wednesday', label: 'Wed' },
  { value: 'Thursday', label: 'Thu' },
  { value: 'Friday', label: 'Fri' },
  { value: 'Saturday', label: 'Sat' },
  { value: 'Sunday', label: 'Sun' },
]
const states = (Object.keys(sensorStateLabels) as LogicSensorState[]).map((value) => ({
  value,
  label: sensorStateLabels[value],
}))
const isOptions = [
  { value: true, label: 'is' },
  { value: false, label: "isn't" },
]
const perOptions = [
  { value: true, label: 'for this sensor' },
  { value: false, label: 'for any of its sensors' },
]
const manyStates = [
  { value: 'NotOk', label: 'not OK' },
  { value: 'Failure', label: 'failing' },
]
const err = (c: DraftCondition, field: string) => errors.value.conditions[c.uid]?.[field]
const pickSensor = (c: DraftCondition, ids: string[]) => (c.sensorId = ids[0] ?? null)
const picked = (s: S['SearchSensor']) => remember('Sensor', s.id, s.name, s.hostName)
</script>

<template>
  <section class="panel" aria-labelledby="logic-if-title" data-test="logic-if">
    <div id="logic-if-title" class="panel-header">
      <i class="pi pi-filter muted" aria-hidden="true" /> Only if
      <span class="muted small">all must hold</span>
    </div>
    <div class="panel-body list">
      <p v-if="!conditions.length" class="muted small">No condition: every match acts.</p>
      <div
        v-for="(c, i) in conditions"
        :key="c.uid"
        class="condition"
        :data-test="`condition-${i}`"
        :aria-label="`Condition ${i + 1}: ${conditionLabels[c.kind]}`"
        role="group"
      >
        <span class="kind">{{ conditionLabels[c.kind] }}</span>
        <div class="fields">
          <template v-if="c.kind === 'Time'">
            <Select
              v-model="c.when"
              :options="times"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
              :aria-label="`Condition ${i + 1}: when`"
              size="small"
            />
            <template v-if="c.when === 'Window'">
              <MultiSelect
                v-model="c.weekdays"
                :options="days"
                option-label="label"
                option-value="value"
                placeholder="Every day"
                display="chip"
                :disabled="!canEdit"
                :aria-label="`Condition ${i + 1}: weekdays`"
                size="small"
              />
              <InputText
                v-model="c.from"
                type="time"
                size="small"
                :disabled="!canEdit"
                :invalid="!!err(c, 'from')"
                :aria-label="`Condition ${i + 1}: from`"
              />
              <span class="muted">to</span>
              <InputText
                v-model="c.to"
                type="time"
                size="small"
                :disabled="!canEdit"
                :invalid="!!err(c, 'to')"
                :aria-label="`Condition ${i + 1}: to`"
              />
            </template>
          </template>
          <template v-else-if="c.kind === 'Sensor'">
            <SensorPicker
              :model-value="c.sensorId ? [c.sensorId] : []"
              single
              :label="`Condition ${i + 1}: sensor`"
              :label-of="(id) => nameOf('Sensor', id)"
              :disabled="!canEdit"
              :invalid="!!err(c, 'sensorId')"
              @update:model-value="(ids) => pickSensor(c, ids)"
              @picked="picked"
            />
            <SelectButton
              v-model="c.is"
              :options="isOptions"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              :disabled="!canEdit"
              size="small"
              :aria-label="`Condition ${i + 1}: is or isn't`"
            />
            <Select
              v-model="c.state"
              :options="states"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
              size="small"
              :aria-label="`Condition ${i + 1}: state`"
            />
            <small class="field-hint wide">By its last event.</small>
          </template>
          <template v-else-if="c.kind === 'HowOften'">
            <InputNumber
              v-model="c.count"
              :min="1"
              :max="1000"
              size="small"
              suffix=" times"
              :disabled="!canEdit"
              :invalid="!!err(c, 'count')"
              :aria-label="`Condition ${i + 1}: how many times`"
            />
            <span class="muted">within</span>
            <InputNumber
              v-model="c.withinMinutes"
              :min="1"
              :max="43200"
              size="small"
              suffix=" min"
              :disabled="!canEdit"
              :invalid="!!err(c, 'withinMinutes')"
              :aria-label="`Condition ${i + 1}: within minutes`"
            />
            <Select
              v-model="c.perSensor"
              :options="perOptions"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
              size="small"
              :aria-label="`Condition ${i + 1}: counted for`"
            />
            <small class="field-hint wide">Runs are counted: a repeat the event writer folded doesn't count.</small>
          </template>
          <template v-else>
            <span class="muted">at least</span>
            <InputNumber
              v-model="c.atLeast"
              :min="1"
              :max="1000"
              size="small"
              :disabled="!canEdit"
              :invalid="!!err(c, 'atLeast')"
              :aria-label="`Condition ${i + 1}: at least`"
            />
            <span class="muted">of the trigger's sensors are</span>
            <Select
              v-model="c.state"
              :options="manyStates"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
              size="small"
              :aria-label="`Condition ${i + 1}: state`"
            />
            <span class="muted">now</span>
          </template>
        </div>
        <Button
          v-if="canEdit"
          icon="pi pi-trash"
          text
          rounded
          size="small"
          severity="danger"
          :aria-label="`Remove condition ${i + 1}`"
          @click="remove(c)"
        />
        <!-- The server's messages for this condition, its fields marked above. -->
        <small v-for="m in restOf(errors.conditions[c.uid], [])" :key="m" class="field-error wide-error">{{ m }}</small>
      </div>
      <div v-if="canEdit">
        <Button
          label="Add condition"
          icon="pi pi-plus"
          size="small"
          severity="secondary"
          aria-haspopup="true"
          aria-controls="logic-add-condition"
          data-test="add-condition"
          @click="(e: Event) => menu?.toggle(e)"
        />
        <Menu id="logic-add-condition" ref="menu" :model="addItems" popup />
      </div>
    </div>
  </section>
</template>

<style scoped>
.list {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.condition {
  display: grid;
  grid-template-columns: 8.5rem minmax(0, 1fr) auto;
  gap: var(--pnmt-space-2);
  align-items: start;
  padding: var(--pnmt-space-2);
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
}

.kind {
  font-weight: 500;
  padding-top: 6px;
}

.fields {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
  align-items: center;
}

.wide {
  flex-basis: 100%;
}

.wide-error {
  grid-column: 1 / -1;
}

.small {
  font-size: 0.857rem;
  font-weight: 400;
}

@media (max-width: 599px) {
  .condition {
    grid-template-columns: minmax(0, 1fr) auto;
  }

  .fields {
    grid-column: 1 / -1;
  }
}
</style>
