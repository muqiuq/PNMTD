<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { logicApi, logicKeys, type LogicRunItem, type LogicStepPreview, type LogicTestResult } from '@/api/logic'
import type { S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import { formatAbsolute } from '@/format'
import { toDefinition, type LogicDraft } from './draft'
import { useEditor } from './editorContext'
import { actionLabels, runStateLabels, runStateSeverity } from './labels'
import RunSteps from './RunSteps.vue'
import SensorPicker from './SensorPicker.vue'

/**
 * The test (docs/logic-plan.md §8.3), on the draft as it is, saved or not: an event of the trigger's sensors of the last 7 days, or a
 * sample (a sensor, a code, a message). The dry run sends nothing and shows each check with ✓ or ✗ and why, and each action as it would
 * happen now: the rendered texts, who and why, the boards. Send for real… (Logic: Edit, after a confirmation) runs the actions with
 * "[Test] " before every title, a board message for at most 60 s; it shows the run it made.
 */
const props = defineProps<{ draft: LogicDraft; logicId: string | null }>()
const { canEdit, remember, nameOf } = useEditor()
const queryClient = useQueryClient()
const { ask, notify } = useActions()

const source = ref<'event' | 'sample'>('event')
const sources = [
  { value: 'event', label: 'An event' },
  { value: 'sample', label: 'A sample' },
]
const scope = computed(() => toDefinition(props.draft).trigger!.scope!)
const scopeKey = computed(() => JSON.stringify(scope.value))
const hasScope = computed(() => {
  const s = scope.value
  return !!s.everything || !!s.sensorIds?.length || !!s.hostIds?.length
})
const events = useQuery({
  queryKey: computed(() => logicKeys.testEvents(scopeKey.value)),
  queryFn: () => logicApi.testEvents(scope.value),
  enabled: computed(() => source.value === 'event' && hasScope.value),
  staleTime: 30_000,
  retry: false,
})
const eventId = ref<string | null>(null)
const eventOptions = computed(() =>
  (events.data.value ?? []).map((e) => ({
    value: e.eventId,
    label: `${formatAbsolute(e.created)} · ${e.hostName} / ${e.sensorName} · ${e.code}${e.message ? ` · ${e.message}` : ''}`,
  })),
)

const sampleSensor = ref<string[]>([])
const sampleCode = ref<number | null>(null)
const sampleMessage = ref('')
const pickedSensor = (s: S['SearchSensor']) => remember('Sensor', s.id, s.name, s.hostName)

const ready = computed(() =>
  source.value === 'event' ? !!eventId.value : sampleSensor.value.length === 1 && sampleCode.value !== null,
)
const result = ref<LogicTestResult | null>(null)
const run = ref<LogicRunItem | null>(null)
const busy = ref(false)

function body(send: boolean) {
  return {
    name: props.draft.name.trim() || null,
    mode: props.draft.mode,
    definition: toDefinition(props.draft),
    logicId: props.logicId,
    eventId: source.value === 'event' ? eventId.value : null,
    sample:
      source.value === 'sample' && sampleSensor.value[0] && sampleCode.value !== null
        ? { sensorId: sampleSensor.value[0], code: sampleCode.value, message: sampleMessage.value.trim() || null }
        : null,
    send,
  }
}

async function test(send: boolean) {
  if (
    send &&
    !(await ask(
      'Send this test for real?',
      'Its actions run now, with "[Test] " before every title: board messages for at most 60 s, pushes and e-mails to the people shown. While it lasts doesn\'t open, and an event it writes passes nothing on.',
      'Send for real',
    ))
  )
    return
  busy.value = true
  run.value = null
  try {
    result.value = await logicApi.test(body(send))
    if (send && result.value.runId) {
      notify.success('Test sent')
      run.value = await logicApi.run(result.value.runId)
      await queryClient.invalidateQueries({ queryKey: logicKeys.runs })
    }
  } catch (e) {
    notify.error(e, send ? 'Not sent' : 'The dry run failed')
  } finally {
    busy.value = false
  }
}

const who = (p: LogicStepPreview) =>
  p.deliveries.map((d) => `${d.person}${d.as ? ` (${d.as})` : ''}${d.ok ? '' : ' ✗'}`).join(', ')
</script>

<template>
  <section class="panel" aria-labelledby="logic-test-title" data-test="logic-test">
    <div id="logic-test-title" class="panel-header"><i class="pi pi-play muted" aria-hidden="true" /> Test</div>
    <div class="panel-body form">
      <SelectButton
        v-model="source"
        :options="sources"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
        aria-label="Test with"
      />
      <div v-if="source === 'event'" class="field">
        <label for="logic-test-event">Event</label>
        <Select
          v-model="eventId"
          input-id="logic-test-event"
          :options="eventOptions"
          option-label="label"
          option-value="value"
          filter
          :loading="events.isFetching.value"
          :placeholder="hasScope ? 'An event of the last 7 days' : 'Choose the sensors under When first'"
          :disabled="!hasScope"
          data-test="test-event"
        />
        <small v-if="events.data.value && !events.data.value.length" class="field-hint"
          >These sensors wrote no event in the last 7 days: try a sample.</small
        >
      </div>
      <template v-else>
        <div class="field">
          <label for="logic-test-sensor">Sensor</label>
          <SensorPicker
            v-model="sampleSensor"
            input-id="logic-test-sensor"
            single
            label="Sample sensor"
            :label-of="(id) => nameOf('Sensor', id)"
            @picked="pickedSensor"
          />
        </div>
        <div class="pair">
          <div class="field">
            <label for="logic-test-code">Code</label>
            <InputNumber v-model="sampleCode" input-id="logic-test-code" :min="0" :max="999" :use-grouping="false" />
          </div>
          <div class="field">
            <label for="logic-test-message">Message</label>
            <InputText id="logic-test-message" v-model="sampleMessage" />
          </div>
        </div>
      </template>
      <div class="form-actions">
        <Button
          label="Dry run"
          icon="pi pi-play"
          size="small"
          :disabled="!ready || busy"
          :loading="busy"
          data-test="test-dry-run"
          @click="test(false)"
        />
        <Button
          v-if="canEdit"
          label="Send for real…"
          icon="pi pi-send"
          size="small"
          severity="danger"
          outlined
          :disabled="!ready || busy"
          data-test="test-send"
          @click="test(true)"
        />
      </div>

      <div v-if="result" class="result" data-test="test-result" aria-live="polite">
        <p class="verdict">
          <Tag
            :value="result.matches ? 'It would act' : 'It would not act'"
            :severity="result.matches ? 'success' : 'secondary'"
          />
        </p>
        <ul class="checks">
          <li v-for="(c, i) in result.checks" :key="i" :class="c.ok ? 'ok' : 'fail'">
            <span class="mark" :aria-label="c.ok ? 'holds' : 'does not hold'">{{ c.ok ? '✓' : '✗' }}</span>
            <span class="part">{{ c.part }}</span>
            <span class="muted">{{ c.detail }}</span>
          </li>
        </ul>
        <template v-for="(list, end) in [result.actions, result.endActions]" :key="end">
          <h4 v-if="list.length" class="heading">{{ end ? "When it's over" : 'Then' }}</h4>
          <ol v-if="list.length" class="previews">
            <li v-for="p in list" :key="`${end}-${p.index}`" :class="{ impossible: !p.possible }">
              <div>
                <strong>{{ actionLabels[p.kind] }}</strong>
                <span :class="p.possible ? 'muted' : 'fail-text'"> · {{ p.summary }}</span>
              </div>
              <div v-if="p.title" class="rendered"><span class="muted">Title:</span> {{ p.title }}</div>
              <div v-if="p.text" class="rendered text"><span class="muted">Text:</span> {{ p.text }}</div>
              <div v-if="p.deliveries.length" class="rendered"><span class="muted">Who:</span> {{ who(p) }}</div>
              <div v-if="p.boards.length" class="rendered">
                <span class="muted">Boards:</span> {{ p.boards.join(', ') }}
              </div>
            </li>
          </ol>
        </template>
      </div>
      <div v-if="run" class="run" data-test="test-run">
        <p>
          The run it made: <Tag :value="runStateLabels[run.state]" :severity="runStateSeverity(run.state)" />
          <span class="muted"> {{ formatAbsolute(run.startedAt) }} · {{ run.hostName }} / {{ run.sensorName }}</span>
        </p>
        <RunSteps :steps="run.steps" :end-steps="run.endSteps" />
      </div>
    </div>
  </section>
</template>

<style scoped>
.pair {
  display: grid;
  grid-template-columns: 1fr 2fr;
  gap: var(--pnmt-space-3);
}

.result,
.run {
  border-top: 1px solid var(--pnmt-border);
  padding-top: var(--pnmt-space-3);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.verdict {
  margin: 0;
}

.checks,
.previews {
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.checks {
  list-style: none;
}

.previews {
  padding-left: 1.4em;
}

.checks li {
  display: flex;
  gap: var(--pnmt-space-2);
  align-items: baseline;
}

.mark {
  font-weight: 700;
  width: 1em;
}

.ok .mark {
  color: var(--pnmt-ok);
}

.fail .mark,
.fail-text {
  color: var(--pnmt-fail);
}

.part {
  font-weight: 500;
}

.heading {
  margin: var(--pnmt-space-2) 0 0;
  font-size: 0.93rem;
}

.rendered {
  font-size: 0.9286rem;
}

.text {
  white-space: pre-wrap;
}

.impossible {
  opacity: 0.85;
}

@media (max-width: 599px) {
  .pair {
    grid-template-columns: 1fr;
  }
}
</style>
