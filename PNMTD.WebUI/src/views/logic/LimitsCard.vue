<script setup lang="ts">
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed } from 'vue'
import { canEscalate, type LogicDraft } from './draft'
import { useEditor } from './editorContext'
import { actionLabels } from './labels'

/**
 * Limits (docs/logic-plan.md §4.4, §4.5): the mode, while it lasts (default, D6) or each time; the wait before acting (while it
 * lasts, 1 to 240 minutes); the cooldown (each time, 0 to 10,080 minutes per sensor); escalation of one Pushover or e-mail action (while
 * it lasts: the next step of its chain every N minutes until acknowledged); and also during rollouts.
 */
const draft = defineModel<LogicDraft>({ required: true })
const { canEdit, errors } = useEditor()

const modes = [
  { value: 'WhileItLasts', label: 'While it lasts' },
  { value: 'EachTime', label: 'Each time' },
]
const waits = computed({
  get: () => draft.value.waitMinutes !== null,
  set: (on: boolean) => (draft.value.waitMinutes = on ? (draft.value.waitMinutes ?? 5) : null),
})

/** The Pushover and e-mail actions that may escalate; one of them does. */
const escalatable = computed(() =>
  draft.value.actions
    .map((a, i) => ({ a, i }))
    .filter(({ a }) => canEscalate(a.kind))
    .map(({ a, i }) => ({ value: a.uid, label: `${i + 1}. ${actionLabels[a.kind]}` })),
)
const escalating = computed({
  get: () => draft.value.actions.find((a) => canEscalate(a.kind) && a.escalateEveryMinutes)?.uid ?? null,
  set: (uid: string | null) => {
    const minutes = draft.value.actions.find((a) => a.escalateEveryMinutes)?.escalateEveryMinutes ?? 15
    for (const a of draft.value.actions) a.escalateEveryMinutes = a.uid === uid ? minutes : null
  },
})
const escalationMinutes = computed({
  get: () => draft.value.actions.find((a) => a.uid === escalating.value)?.escalateEveryMinutes ?? 15,
  set: (m: number | null) => {
    const a = draft.value.actions.find((x) => x.uid === escalating.value)
    if (a) a.escalateEveryMinutes = m ?? 15
  },
})
const err = (k: string) => errors.value.limits[k]
</script>

<template>
  <section class="panel" aria-labelledby="logic-limits-title" data-test="logic-limits">
    <div id="logic-limits-title" class="panel-header">
      <i class="pi pi-sliders-v muted" aria-hidden="true" /> Limits
    </div>
    <div class="panel-body form">
      <div class="field">
        <label>Mode</label>
        <SelectButton
          v-model="draft.mode"
          :options="modes"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!canEdit"
          aria-label="Mode"
          data-test="logic-mode"
        />
        <small class="field-hint">{{
          draft.mode === 'WhileItLasts'
            ? "Per sensor: the first match opens it and acts; matches while it's open only count; the next event that no longer matches closes it and runs When it's over."
            : 'Every match acts, at most once per cooldown per sensor.'
        }}</small>
        <small v-if="err('mode')" class="field-error">{{ err('mode') }}</small>
      </div>

      <template v-if="draft.mode === 'WhileItLasts'">
        <div class="field">
          <label class="check">
            <Checkbox v-model="waits" binary :disabled="!canEdit" input-id="logic-waits" data-test="logic-waits" />
            <span>Only if it lasts</span>
            <InputNumber
              v-if="waits"
              v-model="draft.waitMinutes"
              :min="1"
              :max="240"
              suffix=" min"
              size="small"
              :invalid="!!err('waitMinutes')"
              :disabled="!canEdit"
              aria-label="Wait minutes"
              data-test="logic-wait"
            />
          </label>
          <small v-if="err('waitMinutes')" class="field-error">{{ err('waitMinutes') }}</small>
          <small v-else class="field-hint"
            >Waits that long, checks the conditions again, then acts; over before that, nothing is sent.</small
          >
        </div>
        <div class="field">
          <label for="logic-escalate">Escalate while it lasts</label>
          <div class="row">
            <Select
              v-model="escalating"
              input-id="logic-escalate"
              :options="escalatable"
              option-label="label"
              option-value="value"
              show-clear
              :placeholder="escalatable.length ? 'No escalation' : 'Needs a Pushover or e-mail action'"
              :disabled="!canEdit || !escalatable.length"
              data-test="logic-escalate"
            />
            <template v-if="escalating">
              <span class="muted">every</span>
              <InputNumber
                v-model="escalationMinutes"
                :min="1"
                :max="1440"
                suffix=" min"
                size="small"
                :disabled="!canEdit"
                aria-label="Escalate every minutes"
              />
            </template>
          </div>
          <small class="field-hint"
            >Still open after that long: the next step of its chain is told, then the next. Acknowledging the sensor
            closes the run.</small
          >
        </div>
      </template>
      <div v-else class="field">
        <label for="logic-cooldown">Cooldown</label>
        <div class="row">
          <span class="muted">At most once every</span>
          <InputNumber
            v-model="draft.cooldownMinutes"
            input-id="logic-cooldown"
            :min="0"
            :max="10080"
            suffix=" min"
            size="small"
            :invalid="!!err('cooldownMinutes')"
            :disabled="!canEdit"
            data-test="logic-cooldown"
          />
          <span class="muted">per sensor</span>
        </div>
        <small v-if="err('cooldownMinutes')" class="field-error">{{ err('cooldownMinutes') }}</small>
      </div>

      <label class="check">
        <ToggleSwitch v-model="draft.duringRollouts" :disabled="!canEdit" input-id="logic-rollouts" />
        <span>Also during rollouts</span>
      </label>
      <small class="field-hint"
        >Off: a sensor a rollout keeps quiet doesn't trigger it, as for notification rules.</small
      >
    </div>
  </section>
</template>

<style scoped>
.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  font-weight: 500;
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
  align-items: center;
}
</style>
