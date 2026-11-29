<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Dialog from 'primevue/dialog'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { ApiError } from '@/api/client'
import {
  checklistScheduleApi,
  checklistScheduleKeys,
  type ChecklistAlertLevel,
  type ChecklistAssignee,
  type ChecklistAssignment,
  type ChecklistAssignmentRequest,
  type ChecklistScheduleKind,
  type DayOfWeek,
} from '@/api/checklistSchedule'
import { useNotify } from '@/composables/useNotify'
import { alertLevels, assigneeKinds, defaultSchedule, scheduleKinds, scheduleText, week } from './schedule'

/**
 * A checklist's assignment, new or changed (docs/checklists-plan.md §6): who (the day's responsible, a responsibility, a person, a group,
 * anyone) with a stand-in; when (the start or end of the working day with an offset, a time on weekdays, weekly, monthly, when needed);
 * the deadline, the reminder and the escalation (the settings' defaults for a new one); also on closed days; the assignment it
 * continues from (§8.3); the sensor's level and host (§7.2). A preset fills the request's case: Morning and Evening.
 */
const props = defineProps<{
  visible: boolean
  checklistId: string
  assignment: ChecklistAssignment | null
  preset?: 'morning' | 'evening' | null
}>()
const emit = defineEmits<{ 'update:visible': [boolean]; saved: [ChecklistAssignment] }>()
const notify = useNotify()

interface Draft {
  name: string
  enabled: boolean
  assignee: ChecklistAssignee
  assigneeId: string | null
  standIn: 'none' | 'user' | 'group'
  standInUserId: string | null
  standInGroupId: string | null
  kind: ChecklistScheduleKind
  offsetMinutes: number
  time: string
  weekdays: DayOfWeek[]
  weekday: DayOfWeek
  dayOfMonth: number
  due: number | null
  dayEnd: boolean
  remind: number | null
  noReminder: boolean
  escalate: number | null
  noEscalation: boolean
  alsoOnClosedDays: boolean
  continuesFromId: string | null
  alertLevel: ChecklistAlertLevel
  sensorHostId: string | null
}

const options = useQuery({
  queryKey: checklistScheduleKeys.options,
  queryFn: checklistScheduleApi.options,
  staleTime: 60_000,
})
const draft = ref<Draft | null>(null)
const errors = ref<Record<string, string[]>>({})
const busy = ref(false)

function fresh(): Draft {
  const d = options.data.value?.defaults
  const evening = props.preset === 'evening'
  const kind: ChecklistScheduleKind = evening ? 'WorkdayEnd' : 'WorkdayStart'
  const s = defaultSchedule(kind)
  return {
    name: props.preset === 'morning' ? 'Morning' : evening ? 'Evening' : '',
    enabled: true,
    assignee: 'DayResponsible',
    assigneeId: null,
    standIn: 'none',
    standInUserId: null,
    standInGroupId: null,
    kind,
    offsetMinutes: s.offsetMinutes,
    time: '09:00',
    weekdays: ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'],
    weekday: 'Monday',
    dayOfMonth: 0,
    due: d?.dueAfterMinutes ?? 60,
    dayEnd: evening || d?.dueAfterMinutes == null,
    remind: d?.remindBeforeMinutes ?? 15,
    noReminder: d ? d.remindBeforeMinutes == null : false,
    escalate: d?.escalateAfterMinutes ?? 30,
    noEscalation: d ? d.escalateAfterMinutes == null : false,
    alsoOnClosedDays: false,
    continuesFromId: null,
    alertLevel: d?.alertLevel && d.alertLevel !== 'Off' ? d.alertLevel : 'Warning',
    sensorHostId: null,
  }
}

function from(a: ChecklistAssignment): Draft {
  const s = a.schedule
  return {
    name: a.name,
    enabled: a.enabled,
    assignee: a.assignee.kind,
    assigneeId: a.assignee.id,
    standIn: a.standIn?.userId ? 'user' : a.standIn?.groupId ? 'group' : 'none',
    standInUserId: a.standIn?.userId ?? null,
    standInGroupId: a.standIn?.groupId ?? null,
    kind: s.kind,
    offsetMinutes: s.offsetMinutes,
    time: s.time ?? '09:00',
    weekdays: [...(s.weekdays ?? ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday'])],
    weekday: s.weekdays?.[0] ?? 'Monday',
    dayOfMonth: s.dayOfMonth ?? 0,
    due: a.dueAfterMinutes ?? 60,
    dayEnd: a.dueAfterMinutes == null,
    remind: a.remindBeforeMinutes ?? 15,
    noReminder: a.remindBeforeMinutes == null,
    escalate: a.escalateAfterMinutes ?? 30,
    noEscalation: a.escalateAfterMinutes == null,
    alsoOnClosedDays: a.alsoOnClosedDays,
    continuesFromId: a.continuesFrom?.id ?? null,
    alertLevel: a.alertLevel,
    sensorHostId: a.sensorHostId,
  }
}

watch(
  () => [props.visible, props.assignment, options.data.value] as const,
  ([visible], before) => {
    if (visible && (!before?.[0] || !draft.value)) {
      draft.value = props.assignment ? from(props.assignment) : fresh()
      errors.value = {}
    }
  },
  { immediate: true },
)

const people = computed(() => (options.data.value?.people ?? []).map((p) => ({ label: p.name, value: p.id })))
const groups = computed(() => (options.data.value?.groups ?? []).map((g) => ({ label: g.name, value: g.id })))
const responsibilities = computed(() =>
  (options.data.value?.responsibilities ?? []).map((r) => ({ label: r.name, value: r.id })),
)
const hosts = computed(() => [
  {
    label: `The settings' host (${options.data.value?.defaultHostName ?? 'PNMT'} by default)`,
    value: null as string | null,
  },
  ...(options.data.value?.hosts ?? []).map((h) => ({ label: h.name, value: h.id as string | null })),
])
const continuations = computed(() => [
  { label: 'The default: the day before, for the day’s responsible', value: null as string | null },
  ...(options.data.value?.assignments ?? [])
    .filter((a) => a.id !== props.assignment?.id)
    .map((a) => ({ label: a.name, value: a.id as string | null })),
])
const weekdayOptions = week.map((d) => ({ label: d.slice(0, 3), value: d }))
const dayOfMonthOptions = [
  { label: 'The first working day', value: 0 },
  ...Array.from({ length: 28 }, (_, i) => ({ label: `The ${i + 1}.`, value: i + 1 })),
  { label: 'The last day', value: -1 },
]
const standIns = [
  { label: 'None', value: 'none' },
  { label: 'A person', value: 'user' },
  { label: 'A group', value: 'group' },
]
const needsId = computed(() => draft.value && ['Responsibility', 'Person', 'Group'].includes(draft.value.assignee))
const idOptions = computed(() =>
  draft.value?.assignee === 'Responsibility'
    ? responsibilities.value
    : draft.value?.assignee === 'Group'
      ? groups.value
      : people.value,
)
const scheduled = computed(() => draft.value?.kind !== 'WhenNeeded')

function schedule(d: Draft) {
  switch (d.kind) {
    case 'WorkdayStart':
    case 'WorkdayEnd':
      return { kind: d.kind, offsetMinutes: d.offsetMinutes ?? 0 }
    case 'AtTime':
      return { kind: d.kind, offsetMinutes: 0, time: d.time, weekdays: week.filter((w) => d.weekdays.includes(w)) }
    case 'Weekly':
      return { kind: d.kind, offsetMinutes: 0, time: d.time, weekdays: [d.weekday] }
    case 'Monthly':
      return { kind: d.kind, offsetMinutes: 0, time: d.time, dayOfMonth: d.dayOfMonth }
    default:
      return { kind: d.kind, offsetMinutes: 0 }
  }
}
const preview = computed(() => (draft.value ? scheduleText(schedule(draft.value)) : ''))
function onKind(kind: ChecklistScheduleKind) {
  if (!draft.value) return
  draft.value.kind = kind
  draft.value.offsetMinutes = defaultSchedule(kind).offsetMinutes
  if (kind === 'WorkdayEnd') draft.value.dayEnd = true
  if (kind === 'WhenNeeded') draft.value.alertLevel = 'Off'
  else if (draft.value.alertLevel === 'Off') draft.value.alertLevel = 'Warning'
}

function request(d: Draft): ChecklistAssignmentRequest {
  return {
    name: d.name.trim(),
    enabled: d.enabled,
    assignee: d.assignee,
    assigneeId: needsId.value ? d.assigneeId : null,
    schedule: schedule(d),
    standInUserId: d.assignee !== 'Anyone' && d.standIn === 'user' ? d.standInUserId : null,
    standInGroupId: d.assignee !== 'Anyone' && d.standIn === 'group' ? d.standInGroupId : null,
    dueAfterMinutes: d.dayEnd ? null : d.due,
    dueAtDayEnd: d.dayEnd,
    remindBeforeMinutes: d.noReminder ? null : d.remind,
    noReminder: d.noReminder,
    escalateAfterMinutes: d.noEscalation ? null : d.escalate,
    noEscalation: d.noEscalation,
    alsoOnClosedDays: d.alsoOnClosedDays,
    continuesFromId: d.continuesFromId,
    alertLevel: d.alertLevel,
    sensorHostId: d.sensorHostId,
  }
}

const error = (field: string) => (errors.value[field] ?? []).join(' ')

async function save() {
  const d = draft.value
  if (!d) return
  busy.value = true
  errors.value = {}
  try {
    const saved = props.assignment
      ? await checklistScheduleApi.updateAssignment(props.checklistId, props.assignment.id, request(d))
      : await checklistScheduleApi.createAssignment(props.checklistId, request(d))
    notify.success(`${saved.name} saved`, saved.next ? `Next: ${saved.scheduleText}.` : undefined)
    emit('saved', saved)
    emit('update:visible', false)
  } catch (e) {
    if (e instanceof ApiError && e.code === 'validation_failed') errors.value = e.errors
    notify.error(e, 'The assignment could not be saved')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Dialog
    :visible="visible"
    modal
    :header="assignment ? `Assignment ${assignment.name}` : 'New assignment'"
    :style="{ width: '44rem' }"
    :breakpoints="{ '640px': '96vw' }"
    @update:visible="(v: boolean) => emit('update:visible', v)"
  >
    <form v-if="draft" class="form" novalidate aria-label="Assignment" @submit.prevent="save">
      <div class="form-grid">
        <div class="field">
          <label for="as-name">Name</label>
          <InputText
            id="as-name"
            v-model="draft.name"
            maxlength="60"
            placeholder="Morning"
            autofocus
            :invalid="!!error('name')"
          />
          <small v-if="error('name')" class="field-error">{{ error('name') }}</small>
        </div>
        <div class="field">
          <label for="as-enabled">On</label>
          <ToggleSwitch v-model="draft.enabled" input-id="as-enabled" />
        </div>

        <div class="field">
          <label for="as-who">Who fills it</label>
          <Select
            v-model="draft.assignee"
            input-id="as-who"
            aria-label="Who fills it"
            :options="assigneeKinds"
            option-label="label"
            option-value="value"
          />
        </div>
        <div v-if="needsId" class="field">
          <label for="as-who-id">{{
            draft.assignee === 'Responsibility' ? 'Responsibility' : draft.assignee === 'Group' ? 'Group' : 'Person'
          }}</label>
          <Select
            v-model="draft.assigneeId"
            input-id="as-who-id"
            :aria-label="
              draft.assignee === 'Responsibility' ? 'Responsibility' : draft.assignee === 'Group' ? 'Group' : 'Person'
            "
            :options="idOptions"
            option-label="label"
            option-value="value"
            filter
            :invalid="!!error('assigneeId')"
          />
          <small v-if="error('assigneeId')" class="field-error">{{ error('assigneeId') }}</small>
        </div>
        <div v-if="draft.assignee !== 'Anyone'" class="field wide">
          <span class="label">Stand-in, when the chain has nobody</span>
          <div class="inline">
            <SelectButton
              v-model="draft.standIn"
              :options="standIns"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              size="small"
              aria-label="Stand-in"
            />
            <Select
              v-if="draft.standIn === 'user'"
              v-model="draft.standInUserId"
              :options="people"
              option-label="label"
              option-value="value"
              filter
              size="small"
              aria-label="Stand-in person"
            />
            <Select
              v-if="draft.standIn === 'group'"
              v-model="draft.standInGroupId"
              :options="groups"
              option-label="label"
              option-value="value"
              filter
              size="small"
              aria-label="Stand-in group"
            />
          </div>
          <small v-if="error('standIn')" class="field-error">{{ error('standIn') }}</small>
        </div>

        <div class="field">
          <label for="as-when">When</label>
          <Select
            :model-value="draft.kind"
            input-id="as-when"
            aria-label="When"
            :options="scheduleKinds"
            option-label="label"
            option-value="value"
            @update:model-value="onKind"
          />
          <small class="field-hint">{{ preview }}</small>
        </div>
        <div v-if="draft.kind === 'WorkdayStart' || draft.kind === 'WorkdayEnd'" class="field">
          <label for="as-offset">{{
            draft.kind === 'WorkdayStart' ? 'Minutes after the start' : 'Minutes before the end'
          }}</label>
          <InputNumber v-model="draft.offsetMinutes" input-id="as-offset" :min="0" :max="720" suffix=" min" />
        </div>
        <div v-if="['AtTime', 'Weekly', 'Monthly'].includes(draft.kind)" class="field">
          <label for="as-time">Time</label>
          <InputText id="as-time" v-model="draft.time" type="time" :invalid="!!error('schedule.time')" />
          <small v-if="error('schedule.time')" class="field-error">{{ error('schedule.time') }}</small>
        </div>
        <div v-if="draft.kind === 'AtTime'" class="field wide">
          <span class="label">Weekdays</span>
          <SelectButton
            v-model="draft.weekdays"
            :options="weekdayOptions"
            option-label="label"
            option-value="value"
            multiple
            size="small"
            aria-label="Weekdays"
          />
          <small v-if="error('schedule.weekdays')" class="field-error">{{ error('schedule.weekdays') }}</small>
        </div>
        <div v-if="draft.kind === 'Weekly'" class="field">
          <label for="as-weekday">Weekday</label>
          <Select
            v-model="draft.weekday"
            input-id="as-weekday"
            aria-label="Weekday"
            :options="weekdayOptions"
            option-label="label"
            option-value="value"
          />
        </div>
        <div v-if="draft.kind === 'Monthly'" class="field">
          <label for="as-dom">Day of the month</label>
          <Select
            v-model="draft.dayOfMonth"
            input-id="as-dom"
            aria-label="Day of the month"
            :options="dayOfMonthOptions"
            option-label="label"
            option-value="value"
          />
        </div>

        <template v-if="scheduled">
          <div class="field">
            <label for="as-due">Deadline</label>
            <div class="inline">
              <InputNumber
                v-model="draft.due"
                input-id="as-due"
                :min="1"
                :max="1440"
                suffix=" min"
                :disabled="draft.dayEnd"
              />
              <span class="check">
                <Checkbox v-model="draft.dayEnd" input-id="as-day-end" binary />
                <label for="as-day-end">End of the working day</label>
              </span>
            </div>
            <small v-if="error('dueAfterMinutes')" class="field-error">{{ error('dueAfterMinutes') }}</small>
          </div>
          <div class="field">
            <span class="label">Closed days</span>
            <span class="check">
              <Checkbox v-model="draft.alsoOnClosedDays" input-id="as-closed" binary />
              <label for="as-closed">Also on closed days</label>
            </span>
            <small class="field-hint"
              >A weekend check by whoever is on call; the working day's start and end have none.</small
            >
          </div>
          <div class="field">
            <label for="as-remind">Reminder before the deadline</label>
            <div class="inline">
              <InputNumber
                v-model="draft.remind"
                input-id="as-remind"
                :min="1"
                :max="720"
                suffix=" min"
                :disabled="draft.noReminder"
              />
              <span class="check">
                <Checkbox v-model="draft.noReminder" input-id="as-no-remind" binary />
                <label for="as-no-remind">None</label>
              </span>
            </div>
          </div>
          <div class="field">
            <label for="as-escalate">Next in the chain after</label>
            <div class="inline">
              <InputNumber
                v-model="draft.escalate"
                input-id="as-escalate"
                :min="1"
                :max="720"
                suffix=" min"
                :disabled="draft.noEscalation"
              />
              <span class="check">
                <Checkbox v-model="draft.noEscalation" input-id="as-no-escalate" binary />
                <label for="as-no-escalate">None</label>
              </span>
            </div>
          </div>
          <div class="field">
            <label for="as-level">Sensor</label>
            <Select
              v-model="draft.alertLevel"
              input-id="as-level"
              aria-label="Sensor"
              :options="alertLevels"
              option-label="label"
              option-value="value"
            />
          </div>
          <div class="field">
            <label for="as-host">The sensor's host</label>
            <Select
              v-model="draft.sensorHostId"
              input-id="as-host"
              aria-label="The sensor's host"
              :options="hosts"
              option-label="label"
              option-value="value"
              filter
              :disabled="draft.alertLevel === 'Off'"
            />
          </div>
        </template>
        <div class="field wide">
          <label for="as-continues">Its handover comes from</label>
          <Select
            v-model="draft.continuesFromId"
            input-id="as-continues"
            aria-label="Its handover comes from"
            :options="continuations"
            option-label="label"
            option-value="value"
            filter
          />
        </div>
      </div>
      <small v-if="error('schedule')" class="field-error">{{ error('schedule') }}</small>
      <div class="form-actions end">
        <Button label="Cancel" text severity="secondary" type="button" @click="emit('update:visible', false)" />
        <Button type="submit" label="Save" :loading="busy" />
      </div>
    </form>
  </Dialog>
</template>

<style scoped>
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

.label {
  font-weight: 500;
}

.end {
  justify-content: flex-end;
}
</style>
