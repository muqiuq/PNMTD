<script setup lang="ts">
import InputText from 'primevue/inputtext'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import { computed, ref, watch } from 'vue'
import CodeTag from '@/components/CodeTag.vue'
import { useStatusCodes } from '@/composables/useLookups'
import type { LogicCodeKind, LogicNotified } from '@/api/logic'
import { codesValid, type DraftTrigger } from './draft'
import { useEditor } from './editorContext'
import { codeKindLabels, notifiedLabels } from './labels'
import ScopePicker from './ScopePicker.vue'

/**
 * When (docs/logic-plan.md §4.1): the sensors, the codes as a list (each a chip with its name) or a kind, the change (when it starts or
 * every event), the message (contains or matches, 250 ms), and what the notification rules did.
 */
const trigger = defineModel<DraftTrigger>({ required: true })
const { canEdit, errors } = useEditor()
const codes = useStatusCodes()

const byCodes = ref(!!trigger.value.codes.trim())
watch(byCodes, (on) => {
  if (!on) trigger.value.codes = ''
})
const codeModes = [
  { value: true, label: 'These codes' },
  { value: false, label: 'Or a kind' },
]
const kinds = (Object.keys(codeKindLabels) as LogicCodeKind[]).map((value) => ({ value, label: codeKindLabels[value] }))
const changes = [
  { value: 'Starts', label: 'When it starts' },
  { value: 'EveryEvent', label: 'Every event' },
]
const messageModes = [
  { value: 'Any', label: 'Any message' },
  { value: 'Contains', label: 'Contains' },
  { value: 'Matches', label: 'Matches' },
]
const notified = (Object.keys(notifiedLabels) as LogicNotified[]).map((value) => ({
  value,
  label: notifiedLabels[value],
}))

/** The codes as chips: a code with its name, a range as it is. */
const chips = computed(() =>
  trigger.value.codes
    .split(',')
    .map((p) => p.trim())
    .filter((p) => p)
    .map((p) => ({ text: p, code: /^\d{3}$/.test(p) ? Number(p) : null })),
)
const codesProblem = computed(() =>
  trigger.value.codes.trim() && !codesValid(trigger.value.codes) ? 'Codes are numbers or ranges: 471, 473-479.' : null,
)
const err = (key: string) => errors.value.trigger[key]
const scopeError = computed(
  () =>
    Object.entries(errors.value.trigger)
      .filter(([k]) => k === '' || k.startsWith('scope'))
      .map(([, v]) => v)
      .join(' ') || undefined,
)
</script>

<template>
  <section class="panel" aria-labelledby="logic-when-title" data-test="logic-when">
    <div id="logic-when-title" class="panel-header"><i class="pi pi-sign-in muted" aria-hidden="true" /> When</div>
    <div class="panel-body form">
      <ScopePicker v-model="trigger.scope" :error="scopeError" />

      <div class="field">
        <label>Codes</label>
        <SelectButton
          v-model="byCodes"
          :options="codeModes"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!canEdit"
          size="small"
          aria-label="Codes or a kind"
        />
        <template v-if="byCodes">
          <InputText
            v-model="trigger.codes"
            placeholder="471, 473-479"
            :invalid="!!codesProblem || !!err('codes')"
            :disabled="!canEdit"
            aria-label="Codes"
            data-test="logic-codes"
          />
          <ul v-if="chips.length" class="chips" aria-label="The codes">
            <li v-for="c in chips" :key="c.text">
              <CodeTag v-if="c.code !== null" :code="c.code" :name="codes.nameOf(c.code)" />
              <span v-else class="range mono">{{ c.text }}</span>
            </li>
          </ul>
          <small v-if="codesProblem" class="field-error">{{ codesProblem }}</small>
          <small v-else class="field-hint"
            >Codes and ranges, by commas. A device's or a mail rule's code, as the event has it.</small
          >
        </template>
        <Select
          v-else
          v-model="trigger.codeKind"
          :options="kinds"
          option-label="label"
          option-value="value"
          :disabled="!canEdit"
          aria-label="Kind of code"
          data-test="logic-code-kind"
        />
        <small v-if="err('codes') || err('codeKind')" class="field-error">{{ err('codes') ?? err('codeKind') }}</small>
      </div>

      <div class="field">
        <label>Change</label>
        <SelectButton
          v-model="trigger.change"
          :options="changes"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!canEdit"
          size="small"
          aria-label="Change"
        />
        <small class="field-hint">{{
          trigger.change === 'Starts'
            ? "When it starts: the sensor's event before this one didn't match."
            : 'Every event that matches; a repeat the event writer folded is no new event.'
        }}</small>
      </div>

      <div class="field">
        <label>Message</label>
        <div class="row">
          <SelectButton
            v-model="trigger.messageMode"
            :options="messageModes"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            :disabled="!canEdit"
            size="small"
            aria-label="Message"
          />
          <InputText
            v-if="trigger.messageMode !== 'Any'"
            v-model="trigger.messageText"
            class="grow"
            :class="{ mono: trigger.messageMode === 'Matches' }"
            :placeholder="trigger.messageMode === 'Matches' ? 'A regular expression' : 'A text, any case'"
            :invalid="!!err('message') || !!err('message.text')"
            :disabled="!canEdit"
            aria-label="Message text"
          />
        </div>
        <small v-if="err('message') || err('message.text')" class="field-error">{{
          err('message') ?? err('message.text')
        }}</small>
      </div>

      <div class="field">
        <label for="logic-notified">Notification rules</label>
        <Select
          v-model="trigger.notified"
          input-id="logic-notified"
          :options="notified"
          option-label="label"
          option-value="value"
          :disabled="!canEdit"
        />
        <small class="field-hint">What the rules did for the event: logic runs after them, so it knows.</small>
      </div>
    </div>
  </section>
</template>

<style scoped>
.chips {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1);
}

.range {
  padding: 0 6px;
  border: 1px solid var(--pnmt-border);
  border-radius: 4px;
}

.row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
  align-items: center;
}

.grow {
  flex: 1 1 14rem;
}
</style>
