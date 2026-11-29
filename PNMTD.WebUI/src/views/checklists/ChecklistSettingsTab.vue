<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import { computed, ref, watch } from 'vue'
import { ApiError } from '@/api/client'
import {
  checklistScheduleApi,
  checklistScheduleKeys,
  type ChecklistAlertLevel,
  type ChecklistSettings,
} from '@/api/checklistSchedule'
import ErrorState from '@/components/ErrorState.vue'
import { useNotify } from '@/composables/useNotify'
import { useSession } from '@/stores/session'
import { alertLevels, minutesText } from './schedule'

/**
 * Operations → Checklists → Settings (docs/checklists-plan.md §8.1, §10.3): the defaults of new assignments (deadline, reminder,
 * escalation, the sensor's level and host), changed with Checklists: Manage and read with View; how long runs are kept, which
 * Checklists__KeepRunsYears sets (0 for good).
 */
interface Draft {
  due: number | null
  dayEnd: boolean
  remind: number | null
  noReminder: boolean
  escalate: number | null
  noEscalation: boolean
  alertLevel: ChecklistAlertLevel
  sensorHostId: string | null
}

const session = useSession()
const notify = useNotify()
const queryClient = useQueryClient()
const manage = computed(() => session.can('Checklists', 'Manage'))
const settings = useQuery({ queryKey: checklistScheduleKeys.settings, queryFn: checklistScheduleApi.settings })
const options = useQuery({
  queryKey: checklistScheduleKeys.options,
  queryFn: checklistScheduleApi.options,
  enabled: manage,
  staleTime: 60_000,
})
const draft = ref<Draft | null>(null)
const base = ref('')
const busy = ref(false)
const errors = ref<Record<string, string[]>>({})

function load(s: ChecklistSettings) {
  draft.value = {
    due: s.dueAfterMinutes ?? 60,
    dayEnd: s.dueAfterMinutes == null,
    remind: s.remindBeforeMinutes ?? 15,
    noReminder: s.remindBeforeMinutes == null,
    escalate: s.escalateAfterMinutes ?? 30,
    noEscalation: s.escalateAfterMinutes == null,
    alertLevel: s.alertLevel ?? 'Warning',
    sensorHostId: s.sensorHostId ?? null,
  }
  base.value = JSON.stringify(draft.value)
}
watch(
  () => settings.data.value,
  (item) => {
    if (item && (!draft.value || JSON.stringify(draft.value) === base.value)) load(item.settings)
  },
  { immediate: true },
)
const dirty = computed(() => !!draft.value && JSON.stringify(draft.value) !== base.value)
const defaultHost = computed(() => settings.data.value?.defaultHostName ?? 'PNMT')
const hostOptions = computed(() => [
  { label: `${defaultHost.value} (PNMT's system sensors)`, value: null as string | null },
  ...(options.data.value?.hosts ?? []).map((h) => ({ label: h.name, value: h.id as string | null })),
])
const s = computed(() => settings.data.value?.settings)
const keep = computed(() => {
  const years = settings.data.value?.keepRunsYears ?? 0
  return years > 0
    ? `${years} ${years === 1 ? 'year' : 'years'}, then deleted with their files every night`
    : 'For good'
})

async function save() {
  const d = draft.value
  if (!d) return
  busy.value = true
  errors.value = {}
  try {
    const saved = await checklistScheduleApi.saveSettings({
      dueAfterMinutes: d.dayEnd ? null : d.due,
      remindBeforeMinutes: d.noReminder ? null : d.remind,
      escalateAfterMinutes: d.noEscalation ? null : d.escalate,
      alertLevel: d.alertLevel,
      sensorHostId: d.sensorHostId,
    })
    queryClient.setQueryData(checklistScheduleKeys.settings, saved)
    load(saved.settings)
    notify.success('Settings saved', 'New assignments start from these.')
  } catch (e) {
    if (e instanceof ApiError && e.code === 'validation_failed') errors.value = e.errors
    notify.error(e, 'The settings could not be saved')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <ErrorState
    v-if="settings.isError.value"
    :error="settings.error.value"
    what="the settings"
    @retry="settings.refetch()"
  />
  <div v-else-if="!draft || !s" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
  <section v-else class="panel" aria-labelledby="checklist-settings">
    <header id="checklist-settings" class="panel-header">Defaults of new assignments</header>
    <form v-if="manage" class="panel-body form" novalidate @submit.prevent="save">
      <div class="form-grid">
        <div class="field">
          <label for="cs-due">Deadline</label>
          <div class="inline">
            <InputNumber
              v-model="draft.due"
              input-id="cs-due"
              :min="1"
              :max="1440"
              suffix=" min"
              :disabled="draft.dayEnd"
              size="small"
            />
            <span class="check">
              <Checkbox v-model="draft.dayEnd" input-id="cs-day-end" binary />
              <label for="cs-day-end">At the end of the working day</label>
            </span>
          </div>
          <small class="field-hint">After a run opens.</small>
          <small v-if="errors.dueAfterMinutes" class="field-error">{{ errors.dueAfterMinutes.join(' ') }}</small>
        </div>
        <div class="field">
          <label for="cs-remind">Reminder</label>
          <div class="inline">
            <InputNumber
              v-model="draft.remind"
              input-id="cs-remind"
              :min="1"
              :max="720"
              suffix=" min"
              :disabled="draft.noReminder"
              size="small"
            />
            <span class="check">
              <Checkbox v-model="draft.noReminder" input-id="cs-no-remind" binary />
              <label for="cs-no-remind">None</label>
            </span>
          </div>
          <small class="field-hint">Before the deadline, to whoever it is for.</small>
          <small v-if="errors.remindBeforeMinutes" class="field-error">{{
            errors.remindBeforeMinutes.join(' ')
          }}</small>
        </div>
        <div class="field">
          <label for="cs-escalate">Escalation</label>
          <div class="inline">
            <InputNumber
              v-model="draft.escalate"
              input-id="cs-escalate"
              :min="1"
              :max="720"
              suffix=" min"
              :disabled="draft.noEscalation"
              size="small"
            />
            <span class="check">
              <Checkbox v-model="draft.noEscalation" input-id="cs-no-escalate" binary />
              <label for="cs-no-escalate">None</label>
            </span>
          </div>
          <small class="field-hint">After the deadline, to the next one in the chain, one step at a time.</small>
          <small v-if="errors.escalateAfterMinutes" class="field-error">{{
            errors.escalateAfterMinutes.join(' ')
          }}</small>
        </div>
        <div class="field">
          <label for="cs-level">Sensor</label>
          <Select
            v-model="draft.alertLevel"
            input-id="cs-level"
            aria-label="Sensor"
            :options="alertLevels"
            option-label="label"
            option-value="value"
            size="small"
          />
          <small class="field-hint"
            >Overdue, missed and problems as warnings (9xx) or failures (4xx); off: no sensor.</small
          >
        </div>
        <div class="field wide">
          <label for="cs-host">The sensors' host</label>
          <Select
            v-model="draft.sensorHostId"
            input-id="cs-host"
            aria-label="The sensors' host"
            :options="hostOptions"
            option-label="label"
            option-value="value"
            filter
            size="small"
            :loading="options.isLoading.value"
          />
          <small class="field-hint">For assignments that don't choose one; they move with it.</small>
          <small v-if="errors.sensorHostId" class="field-error">{{ errors.sensorHostId.join(' ') }}</small>
        </div>
      </div>
      <p class="muted small">Runs are kept: {{ keep }} (Checklists__KeepRunsYears).</p>
      <div class="form-actions">
        <Button type="submit" label="Save" :disabled="!dirty" :loading="busy" />
      </div>
    </form>
    <dl v-else class="panel-body facts">
      <dt>Deadline</dt>
      <dd>{{ minutesText(s.dueAfterMinutes, 'At the end of the working day') }}</dd>
      <dt>Reminder</dt>
      <dd>{{ minutesText(s.remindBeforeMinutes, 'None') }}</dd>
      <dt>Escalation</dt>
      <dd>{{ minutesText(s.escalateAfterMinutes, 'None') }}</dd>
      <dt>Sensor</dt>
      <dd>{{ s.alertLevel }}</dd>
      <dt>The sensors' host</dt>
      <dd>{{ settings.data.value?.sensorHostName ?? defaultHost }}</dd>
      <dt>Runs are kept</dt>
      <dd>{{ keep }}</dd>
    </dl>
  </section>
</template>

<style scoped>
.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}

.inline {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-3);
  flex-wrap: wrap;
}

.check {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}
</style>
