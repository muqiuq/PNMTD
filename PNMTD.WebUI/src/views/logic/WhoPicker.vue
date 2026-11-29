<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { logicApi, logicKeys, type LogicActionKind, type LogicIfNobody, type LogicWhoKind } from '@/api/logic'
import type { LogicReferenceKind } from '@/api/logic'
import type { DraftWho } from './draft'
import { useEditor } from './editorContext'
import { ifNobodyLabels, whoLabels } from './labels'

/**
 * Who (docs/logic-plan.md §5): the day's responsible, a responsibility, a person or a group, or in an end action the same people; the
 * fallbacks (on by default: the chain's first available step, then the stand-in; off: the first only, D3); working hours only; a
 * stand-in; what the Logic sensor does when nobody is available. Below, today: who it reaches now and who if not, resolved by the
 * server as the action would be (POST /logic/who), a moment after the last change.
 */
const who = defineModel<DraftWho>({ required: true })
const props = defineProps<{ channel: LogicActionKind; end?: boolean; id: string; errors?: Record<string, string> }>()
const { canEdit, pickers, remember } = useEditor()

const kinds = computed(() =>
  (Object.keys(whoLabels) as LogicWhoKind[])
    .filter((k) => props.end || k !== 'Same')
    .map((value) => ({ value, label: whoLabels[value] })),
)
const targets = computed(() =>
  who.value.kind === 'Responsibility'
    ? pickers.responsibilities.value
    : who.value.kind === 'Person'
      ? pickers.users.value
      : who.value.kind === 'Group'
        ? pickers.groups.value
        : [],
)
const targetKind = computed<LogicReferenceKind | null>(() =>
  who.value.kind === 'Responsibility'
    ? 'Responsibility'
    : who.value.kind === 'Person'
      ? 'User'
      : who.value.kind === 'Group'
        ? 'Group'
        : null,
)
function pickTarget(id: string | null) {
  who.value.id = id
  const option = targets.value.find((o) => o.value === id)
  if (id && option && targetKind.value) remember(targetKind.value, id, option.label)
}
function pickKind(kind: LogicWhoKind) {
  who.value.kind = kind
  who.value.id = null
}

const standIns = computed(() => [
  ...pickers.users.value.map((u) => ({ ...u, value: `user:${u.value}`, group: 'Person' })),
  ...pickers.groups.value.map((g) => ({ ...g, value: `group:${g.value}`, group: 'Group' })),
])
const standIn = computed({
  get: () =>
    who.value.standInUserId
      ? `user:${who.value.standInUserId}`
      : who.value.standInGroupId
        ? `group:${who.value.standInGroupId}`
        : null,
  set: (v: string | null) => {
    const [kind, id] = v ? v.split(':') : [null, null]
    who.value.standInUserId = kind === 'user' ? id! : null
    who.value.standInGroupId = kind === 'group' ? id! : null
    const option = standIns.value.find((o) => o.value === v)
    if (option && id) remember(kind === 'user' ? 'User' : 'Group', id, option.label)
  },
})
const hours = [
  { value: 'Always', label: 'Any time' },
  { value: 'WorkingHours', label: 'Working hours only' },
]
const ifNobody = (Object.keys(ifNobodyLabels) as LogicIfNobody[]).map((value) => ({
  value,
  label: ifNobodyLabels[value],
}))
const needsTarget = computed(
  () => who.value.kind === 'Responsibility' || who.value.kind === 'Person' || who.value.kind === 'Group',
)
const err = (field: string) => props.errors?.[`who.${field.toLowerCase()}`] ?? props.errors?.[`who.${field}`]

// --- today (§8.2) ---------------------------------------------------------------------------------------------------------
const body = computed(() => JSON.stringify({ who: who.value, channel: props.channel }))
const settled = ref(body.value)
let timer: ReturnType<typeof setTimeout> | undefined
watch(body, (value) => {
  clearTimeout(timer)
  timer = setTimeout(() => (settled.value = value), 400)
})
onBeforeUnmount(() => clearTimeout(timer))
const ready = computed(() => who.value.kind !== 'Same' && (!needsTarget.value || !!who.value.id))
const preview = useQuery({
  queryKey: computed(() => logicKeys.who(settled.value)),
  queryFn: () => {
    const { who: w, channel } = JSON.parse(settled.value) as { who: DraftWho; channel: LogicActionKind }
    return logicApi.who(
      {
        kind: w.kind,
        id: w.kind === 'DayResponsible' ? null : w.id,
        fallbacks: w.fallbacks,
        hours: w.hours,
        standInUserId: w.fallbacks ? w.standInUserId : null,
        standInGroupId: w.fallbacks ? w.standInGroupId : null,
        ifNobody: w.ifNobody,
      },
      channel,
    )
  },
  enabled: ready,
  placeholderData: keepPreviousData,
  staleTime: 30_000,
  retry: false,
})
</script>

<template>
  <div class="who" role="group" :aria-label="end ? 'Who, when it\'s over' : 'Who'">
    <div class="row">
      <div class="field">
        <label :for="`${id}-kind`">Who</label>
        <Select
          :model-value="who.kind"
          :input-id="`${id}-kind`"
          :options="kinds"
          option-label="label"
          option-value="value"
          :disabled="!canEdit"
          data-test="who-kind"
          @update:model-value="pickKind"
        />
      </div>
      <div v-if="needsTarget" class="field grow">
        <label :for="`${id}-target`">{{
          whoLabels[who.kind].replace(/^An? /, '').replace(/^./, (c) => c.toUpperCase())
        }}</label>
        <Select
          :model-value="who.id"
          :input-id="`${id}-target`"
          :options="targets"
          option-label="label"
          option-value="value"
          filter
          placeholder="Choose…"
          :invalid="!!err('id')"
          :disabled="!canEdit"
          data-test="who-target"
          @update:model-value="pickTarget"
        >
          <template #option="{ option }">
            <span>{{ option.label }}</span>
            <span v-if="option.hint" class="muted small hint">{{ option.hint }}</span>
          </template>
        </Select>
        <small v-if="err('id')" class="field-error">{{ err('id') }}</small>
      </div>
    </div>
    <p v-if="who.kind === 'Same'" class="muted small">
      Whoever this run reached: the run's deliveries, not resolved again, so whoever was woken at night hears that it's
      over.
    </p>
    <template v-else>
      <div class="row">
        <label class="switch">
          <ToggleSwitch
            v-model="who.fallbacks"
            :disabled="!canEdit"
            :input-id="`${id}-fallbacks`"
            data-test="who-fallbacks"
          />
          <span>Fallbacks</span>
        </label>
        <SelectButton
          v-model="who.hours"
          :options="hours"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!canEdit"
          size="small"
          aria-label="Hours"
        />
      </div>
      <small class="field-hint">{{
        who.fallbacks
          ? 'On: the first available step of the chain, then the stand-in.'
          : "Off: the first step only. If they aren't available, nobody is reached, and the run says why."
      }}</small>
      <div class="row">
        <div v-if="who.fallbacks" class="field grow">
          <label :for="`${id}-standin`">Stand-in</label>
          <Select
            v-model="standIn"
            :input-id="`${id}-standin`"
            :options="standIns"
            option-label="label"
            option-value="value"
            filter
            show-clear
            placeholder="None"
            :disabled="!canEdit"
          />
          <small class="field-hint">Reached when the chain gives nobody, whether or not they work that day.</small>
        </div>
        <div class="field grow">
          <label :for="`${id}-nobody`">If nobody is available</label>
          <Select
            v-model="who.ifNobody"
            :input-id="`${id}-nobody`"
            :options="ifNobody"
            option-label="label"
            option-value="value"
            :disabled="!canEdit"
          />
        </div>
      </div>
      <div class="today" data-test="who-today" aria-live="polite">
        <i class="pi pi-calendar muted" aria-hidden="true" />
        <template v-if="!ready"><span class="muted">Choose whom, to see who it reaches today.</span></template>
        <template v-else-if="preview.isError.value"><span class="muted">Today's chain can't be shown.</span></template>
        <template v-else-if="preview.data.value">
          <div>
            <div>
              Now: <strong>{{ preview.data.value.now }}</strong>
            </div>
            <div v-if="preview.data.value.ifNot" class="muted">If not: {{ preview.data.value.ifNot }}</div>
            <ol v-if="preview.data.value.steps.length > 1" class="steps small">
              <li v-for="(s, i) in preview.data.value.steps" :key="i" :class="{ reached: s.reached }">
                <span class="as">{{ s.as }}:</span>
                <span v-for="(p, j) in s.people" :key="p.id" class="person"
                  >{{ j ? ', ' : '' }}{{ p.name
                  }}<i
                    :class="p.available ? 'pi pi-check ok' : 'pi pi-times fail'"
                    :aria-label="p.available ? 'available' : `not available: ${p.why ?? ''}`"
                  /><span v-if="!p.available && p.why" class="muted"> ({{ p.why }})</span></span
                >
              </li>
            </ol>
          </div>
        </template>
        <span v-else class="muted">Looking…</span>
      </div>
    </template>
  </div>
</template>

<style scoped>
.who {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-3);
  align-items: flex-end;
}

.grow {
  flex: 1 1 12rem;
}

.switch {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.hint {
  margin-left: var(--pnmt-space-2);
}

.today {
  display: flex;
  gap: var(--pnmt-space-2);
  align-items: flex-start;
  padding: var(--pnmt-space-2);
  background: var(--pnmt-bg);
  border-radius: var(--p-border-radius-md);
}

.steps {
  margin: 4px 0 0;
  padding-left: 1.2em;
}

.steps .reached {
  font-weight: 600;
}

.as {
  margin-right: 4px;
}

.ok {
  color: var(--pnmt-ok);
  margin-left: 3px;
  font-size: 0.8em;
}

.fail {
  color: var(--pnmt-fail);
  margin-left: 3px;
  font-size: 0.8em;
}

.small {
  font-size: 0.857rem;
}
</style>
