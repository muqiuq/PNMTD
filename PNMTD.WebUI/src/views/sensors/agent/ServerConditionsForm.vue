<script setup lang="ts">
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import Select from 'primevue/select'
import { computed, ref, watch } from 'vue'
import type { S } from '@/api/resources'
import CodeTag from '@/components/CodeTag.vue'
import { useStatusCodes } from '@/composables/useLookups'
import {
  codeOf,
  conditionRows,
  fullSettings,
  levelOptions,
  sameSettings,
  type AlarmSettings,
  type ConditionRow,
} from './serverSettings'

/**
 * A server's conditions (docs/fix-run1-plan.md §5.3, §5.5 panel 1), on its Settings tab and in Admin → Servers → Defaults (§5.7):
 * one row per condition with Off, Warning or Failure, its number (the threshold, the days), how it ends as a fixed text, and its
 * codes. The OS update rows (466, 467) show their switches, which the OS updates panel sets (Servers: Manage); the agent's own
 * problems always count. Saving emits the whole settings, the logins as they were.
 */
const props = defineProps<{
  platform: S['AgentPlatform']
  settings: AlarmSettings
  readonly: boolean
  busy?: boolean
  /** The OS update switches, for the 466 and 467 rows; null where they aren't known. */
  os?: { enabled: boolean; highRiskEvents: boolean; updateFailedEvents: boolean } | null
  title?: string
}>()
const emit = defineEmits<{ save: [settings: AlarmSettings] }>()
const codes = useStatusCodes()

const draft = ref<AlarmSettings>(fullSettings(props.settings))
// By value: the server's detail is refetched every 15 s with new objects, and an edit in progress must stay.
watch(
  () => props.settings,
  (s, before) => {
    if (!before || !sameSettings(s, before)) draft.value = fullSettings(s)
  },
)
const dirty = computed(() => !sameSettings(draft.value, props.settings))
const rows = computed(() => conditionRows(props.platform))
const withWarning = levelOptions(true)
const adminOptions = [
  { value: true, label: 'On' },
  { value: false, label: 'Off' },
]
const osState = (row: ConditionRow) => {
  if (!props.os) return '–'
  const on = props.os.enabled && (row.key === 'highRisk' ? props.os.highRiskEvents : props.os.updateFailedEvents)
  return on ? 'Failure' : 'Off'
}
/** The code the row's level writes now, for the tag's emphasis. */
const active = (row: ConditionRow) => {
  const d = draft.value
  const level =
    row.key === 'failedLogins' ||
    row.key === 'criticalEntries' ||
    row.key === 'keyAdded' ||
    row.key === 'securityUpdates'
      ? d[row.key]
      : null
  return level ? codeOf(row.codes, level) : null
}
const save = () => emit('save', { ...fullSettings(draft.value), logins: fullSettings(props.settings).logins })
</script>

<template>
  <section class="panel" :aria-labelledby="`conditions-${platform}-title`">
    <div :id="`conditions-${platform}-title`" class="panel-header">{{ title ?? 'Conditions' }}</div>
    <form class="panel-body form" @submit.prevent="save">
      <div class="table-wrap">
        <table class="conditions">
          <thead>
            <tr>
              <th scope="col">Condition</th>
              <th scope="col">Raises</th>
              <th scope="col">Ends</th>
              <th scope="col">Codes</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in rows" :key="row.key">
              <th scope="row">
                <span class="label">{{ row.label }}</span>
                <small v-if="row.hint" class="muted">{{ row.hint }}</small>
              </th>
              <td>
                <div class="raises">
                  <template v-if="row.key === 'failedLogins'">
                    <Select
                      v-model="draft.failedLogins"
                      :options="withWarning"
                      option-label="label"
                      option-value="value"
                      size="small"
                      :disabled="readonly"
                      :aria-label="row.label"
                    />
                    <span class="number"
                      >from
                      <InputNumber
                        v-model="draft.failedLoginThreshold"
                        :min="2"
                        :max="1000"
                        size="small"
                        :disabled="readonly || draft.failedLogins === 'Off'"
                        input-class="threshold"
                        aria-label="Failed logins in 10 minutes"
                      />
                      in 10 min</span
                    >
                  </template>
                  <Select
                    v-else-if="row.key === 'criticalEntries' || row.key === 'keyAdded'"
                    v-model="draft[row.key]"
                    :options="withWarning"
                    option-label="label"
                    option-value="value"
                    size="small"
                    :disabled="readonly"
                    :aria-label="row.label"
                  />
                  <template v-else-if="row.key === 'securityUpdates'">
                    <Select
                      v-model="draft.securityUpdates"
                      :options="withWarning"
                      option-label="label"
                      option-value="value"
                      size="small"
                      :disabled="readonly"
                      :aria-label="row.label"
                    />
                    <span class="number"
                      >for more than
                      <InputNumber
                        v-model="draft.securityUpdateDays"
                        :min="1"
                        :max="365"
                        size="small"
                        :disabled="readonly || draft.securityUpdates === 'Off'"
                        input-class="threshold"
                        aria-label="Days pending"
                      />
                      days</span
                    >
                  </template>
                  <Select
                    v-else-if="row.key === 'adminLogins'"
                    v-model="draft.adminLogins"
                    :options="adminOptions"
                    option-label="label"
                    option-value="value"
                    size="small"
                    :disabled="readonly"
                    :aria-label="row.label"
                  />
                  <span v-else-if="row.key === 'agent'">Always</span>
                  <span v-else :class="{ muted: osState(row) === 'Off' }">{{ osState(row) }}</span>
                </div>
              </td>
              <td class="ends">{{ row.ends }}</td>
              <td class="codes">
                <span v-for="c in row.codes" :key="c" :class="{ dim: active(row) !== null && active(row) !== c }">
                  <CodeTag :code="c" :name="codes.nameOf(c)" compact />
                </span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <small class="field-hint"
        >A warning writes the condition's 9xx code. Nothing is sent without a notification rule, and a rule sends
        warnings only when it includes them.</small
      >
      <div v-if="!readonly" class="form-actions">
        <Button type="submit" label="Save" size="small" :disabled="!dirty" :loading="busy" />
      </div>
    </form>
  </section>
</template>

<style scoped>
.table-wrap {
  overflow-x: auto;
}

.conditions {
  width: 100%;
  border-collapse: collapse;
}

.conditions th,
.conditions td {
  text-align: left;
  vertical-align: top;
  padding: var(--pnmt-space-2);
  border-bottom: 1px solid var(--pnmt-border);
}

.conditions thead th {
  font-size: 0.786rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--pnmt-muted);
}

.conditions tbody th {
  font-weight: 500;
}

.conditions tbody th small {
  display: block;
  font-weight: 400;
  font-size: 0.857rem;
}

.raises {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.number {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.number :deep(.threshold) {
  width: 4.5rem;
}

.ends {
  font-size: 0.857rem;
  color: var(--pnmt-muted);
}

.codes {
  white-space: nowrap;
}

.codes > span + span {
  margin-left: var(--pnmt-space-1);
}

.dim {
  opacity: 0.45;
}
</style>
