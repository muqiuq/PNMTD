<script setup lang="ts">
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Textarea from 'primevue/textarea'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref } from 'vue'
import type { BoardMessageKind, LogicBrief, LogicPushoverPriority } from '@/api/logic'
import type { S } from '@/api/resources'
import MessageIcon from '@/boards/MessageIcon.vue'
import { kindNames, kindOrder } from '@/boards/messages'
import BoardMessagePreview from './BoardMessagePreview.vue'
import { hasText, hasTitle, hasWho, type DraftAction } from './draft'
import { useEditor } from './editorContext'
import { restOf } from './errors'
import { actionIcons, actionLabels, actionRights, priorityLabels } from './labels'
import LoungeNoticePreview from './LoungeNoticePreview.vue'
import SensorPicker from './SensorPicker.vue'
import {
  defaultText,
  defaultTitle,
  placeholders,
  sampleFill,
  textLabels,
  textLimits,
  unknownPlaceholders,
} from './texts'
import WhoPicker from './WhoPicker.vue'

/**
 * One action of Then or of When it's over (docs/logic-plan.md §4.3, §4.4): its kind's fields, the texts with their defaults as
 * placeholders and the placeholders listed (§4.6), a board message's box and a lounge notice's card live, an event's pass through
 * and the logics that react to it (§7.4). The server's errors at their fields; moved by dragging its handle or by the arrows.
 */
const action = defineModel<DraftAction>({ required: true })
const props = defineProps<{
  index: number
  count: number
  end?: boolean
  /** The logics that react to this one's events (LogicDetail.reactedBy), when saved. */
  reactedBy?: LogicBrief[] | null
  sample: { host: string; sensor: string; code: number }
}>()
const emit = defineEmits<{ remove: []; move: [by: -1 | 1]; dragstart: [event: DragEvent]; dragend: [] }>()
const { canEdit, errors, pickers, remember, nameOf, mode, logicName } = useEditor()

const id = computed(() => `logic-${props.end ? 'end' : 'action'}-${action.value.uid}`)
const what = computed(() => `${props.end ? 'End action' : 'Action'} ${props.index + 1}`)
const fieldErrors = computed(() => (props.end ? errors.value.endActions : errors.value.actions)[action.value.uid])
const err = (field: string) => fieldErrors.value?.[field]
const shownFields = [
  'title',
  'text',
  'boardIds',
  'allBoards',
  'boardKind',
  'seconds',
  'address',
  'sensorId',
  'code',
  'checklistId',
  'dueMinutes',
  'projectId',
  'trackerId',
  'priority',
  'who.id',
]
const rest = computed(() => restOf(fieldErrors.value, shownFields))

const labels = computed(() => textLabels(action.value.kind))
const limits = computed(() => textLimits(action.value.kind))
const titleDefault = computed(() => defaultTitle(action.value.kind, !!props.end))
const textDefault = computed(() => defaultText(action.value.kind, !!props.end))
const unknown = computed(() => [...unknownPlaceholders(action.value.title), ...unknownPlaceholders(action.value.text)])
const unknownText = computed(() => unknown.value.map((p) => `{${p}}`).join(', '))
const braced = (name: string) => `{${name}}`
const showPlaceholders = ref(false)

const kinds = kindOrder.map((k) => ({ value: k, label: kindNames[k] }))
const priorities = (Object.keys(priorityLabels) as LogicPushoverPriority[]).map((value) => ({
  value,
  label: priorityLabels[value],
}))
const voices = [
  { value: false, label: 'Leave it' },
  { value: true, label: 'May take it up' },
]

// --- a board message ----------------------------------------------------------------------------------------------------
const boardOptions = computed(() => pickers.boards.value)
const projects = computed(() => pickers.projects.value)
const trackers = computed(() => pickers.trackers.value)
const timeZone = computed(() => pickers.timeZone.value)
function pickBoards(ids: string[]) {
  action.value.boardIds = ids
  for (const b of ids) {
    const o = boardOptions.value.find((x) => x.value === b)
    if (o) remember('Board', b, o.label)
  }
}
const firstBoard = computed(() => {
  const items = pickers.boardItems.value
  const id = action.value.allBoards ? items.find((b) => b.enabled && b.showsMessages)?.id : action.value.boardIds[0]
  return items.find((b) => b.id === id) ?? null
})
const values = computed(() => ({ ...props.sample, logic: logicName.value || 'This logic' }))
const previewTitle = computed(() => sampleFill(action.value.title, titleDefault.value, values.value, true))
const previewText = computed(() =>
  hasText(action.value.kind) ? sampleFill(action.value.text, textDefault.value, values.value, true) : '',
)

// --- an event on a sensor, a checklist, Redmine ---------------------------------------------------------------------------
const pickedSensor = (s: S['SearchSensor']) => remember('Sensor', s.id, s.name, s.hostName)
function pickChecklist(id: string | null) {
  action.value.checklistId = id
  const o = pickers.checklists.value.find((c) => c.value === id)
  if (id && o) remember('Checklist', id, o.label)
}
</script>

<template>
  <article class="action" :aria-labelledby="`${id}-title`" :data-test="`${end ? 'end-action' : 'action'}-${index}`">
    <header class="head">
      <span
        v-if="canEdit"
        class="handle"
        draggable="true"
        title="Drag to move the action"
        aria-hidden="true"
        @dragstart="emit('dragstart', $event)"
        @dragend="emit('dragend')"
        ><i class="pi pi-bars"
      /></span>
      <i :class="actionIcons[action.kind]" class="muted" aria-hidden="true" />
      <h3 :id="`${id}-title`" class="title">
        <span class="muted">{{ index + 1 }}.</span> {{ actionLabels[action.kind] }}
      </h3>
      <span class="muted small needs" :title="'Saving this action needs ' + actionRights[action.kind]">{{
        actionRights[action.kind]
      }}</span>
      <template v-if="canEdit">
        <Button
          icon="pi pi-arrow-up"
          text
          size="small"
          severity="secondary"
          :disabled="index === 0"
          :aria-label="`Move ${what.toLowerCase()} up`"
          @click="emit('move', -1)"
        />
        <Button
          icon="pi pi-arrow-down"
          text
          size="small"
          severity="secondary"
          :disabled="index === count - 1"
          :aria-label="`Move ${what.toLowerCase()} down`"
          @click="emit('move', 1)"
        />
        <Button
          icon="pi pi-trash"
          text
          size="small"
          severity="danger"
          :aria-label="`Remove ${what.toLowerCase()}: ${actionLabels[action.kind]}`"
          @click="emit('remove')"
        />
      </template>
    </header>
    <small v-for="m in rest" :key="m" class="field-error">{{ m }}</small>

    <div class="body form">
      <!-- A board message (§4.3) -->
      <template v-if="action.kind === 'BoardMessage'">
        <div class="field">
          <label :for="`${id}-boards`">Boards</label>
          <MultiSelect
            :model-value="action.boardIds"
            :input-id="`${id}-boards`"
            :options="boardOptions"
            option-label="label"
            option-value="value"
            display="chip"
            filter
            placeholder="Choose boards"
            :disabled="!canEdit || action.allBoards"
            :invalid="!!err('boardIds')"
            data-test="action-boards"
            @update:model-value="pickBoards"
          >
            <template #option="{ option }">
              <span>{{ option.label }}</span>
              <span v-if="option.hint" class="muted small hint">{{ option.hint }}</span>
            </template>
          </MultiSelect>
          <label class="check">
            <Checkbox v-model="action.allBoards" binary :input-id="`${id}-all`" :disabled="!canEdit" />
            <span>All boards that show messages</span>
          </label>
          <small v-if="err('boardIds')" class="field-error">{{ err('boardIds') }}</small>
          <small v-else class="field-hint"
            >A board that is off, has messages off or 10 open fails for itself; the others still get it.</small
          >
        </div>
        <div class="pair">
          <div class="field">
            <label :for="`${id}-kind`">Kind</label>
            <Select
              v-model="action.boardKind"
              :input-id="`${id}-kind`"
              :options="kinds"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
            >
              <template #value="{ value }">
                <span class="kind"
                  ><MessageIcon :kind="value" class="kind-icon" :data-kind="value" />
                  {{ kindNames[value as BoardMessageKind] }}</span
                >
              </template>
              <template #option="{ option }">
                <span class="kind"
                  ><MessageIcon :kind="option.value" class="kind-icon" :data-kind="option.value" />
                  {{ option.label }}</span
                >
              </template>
            </Select>
          </div>
          <div class="field">
            <label :for="`${id}-seconds`">Show for (seconds)</label>
            <InputNumber
              v-model="action.seconds"
              :input-id="`${id}-seconds`"
              :min="10"
              :max="pickers.messageMaxSeconds.value ?? undefined"
              show-buttons
              :invalid="!!err('seconds')"
              :disabled="!canEdit"
            />
            <small v-if="err('seconds')" class="field-error">{{ err('seconds') }}</small>
          </div>
        </div>
        <label v-if="mode === 'WhileItLasts'" class="switch">
          <ToggleSwitch v-model="action.withdrawWhenOver" :disabled="!canEdit" data-test="action-withdraw" />
          <span>Withdraw when it's over</span>
        </label>
      </template>

      <!-- A lounge message (§4.7) -->
      <template v-else-if="action.kind === 'LoungeMessage'">
        <div class="pair">
          <div class="field">
            <label :for="`${id}-kind`">Kind</label>
            <Select
              v-model="action.boardKind"
              :input-id="`${id}-kind`"
              :options="kinds"
              option-label="label"
              option-value="value"
              :disabled="!canEdit"
            />
          </div>
          <div class="field">
            <label>The voices</label>
            <SelectButton
              v-model="action.forVoices"
              :options="voices"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              :disabled="!canEdit"
              size="small"
              aria-label="The voices"
            />
          </div>
        </div>
        <small class="field-hint">{{
          action.forVoices
            ? "Given to a voice once, at its next turn, after Jev's screening; it counts against the lounge's budget."
            : "Leave it: the voices never get it, like the room's own lines. It needs no AI."
        }}</small>
      </template>

      <!-- Pushover, e-mail, a checklist run: who (§5) -->
      <template v-if="action.kind === 'Pushover'">
        <div class="field">
          <label :for="`${id}-priority`">Priority</label>
          <Select
            v-model="action.priority"
            :input-id="`${id}-priority`"
            :options="priorities"
            option-label="label"
            option-value="value"
            :disabled="!canEdit"
          />
        </div>
      </template>
      <template v-if="action.kind === 'ChecklistRun'">
        <div class="pair">
          <div class="field">
            <label :for="`${id}-checklist`">Checklist</label>
            <Select
              :model-value="action.checklistId"
              :input-id="`${id}-checklist`"
              :options="pickers.checklists.value"
              option-label="label"
              option-value="value"
              filter
              placeholder="Choose a checklist"
              :invalid="!!err('checklistId')"
              :disabled="!canEdit"
              @update:model-value="pickChecklist"
            />
            <small v-if="err('checklistId')" class="field-error">{{ err('checklistId') }}</small>
          </div>
          <div class="field">
            <label :for="`${id}-due`">Due in (minutes)</label>
            <InputNumber
              v-model="action.dueMinutes"
              :input-id="`${id}-due`"
              :min="1"
              :max="10080"
              :invalid="!!err('dueMinutes')"
              :disabled="!canEdit"
            />
          </div>
        </div>
      </template>
      <WhoPicker
        v-if="hasWho(action.kind)"
        :id="`${id}-who`"
        v-model="action.who"
        :channel="action.kind"
        :end="end"
        :errors="fieldErrors"
      />

      <!-- An address -->
      <div v-if="action.kind === 'Address'" class="field">
        <label :for="`${id}-address`">Address</label>
        <InputText
          :id="`${id}-address`"
          v-model="action.address"
          class="mono"
          placeholder="pushover://…, ops@example.org, https://chat.example/hooks/…"
          :invalid="!!err('address')"
          :disabled="!canEdit"
        />
        <small v-if="err('address')" class="field-error">{{ err('address') }}</small>
        <small v-else class="field-hint"
          >A notification address as rules have one: Pushover, an e-mail address, a webhook.</small
        >
      </div>

      <!-- An event on a sensor (§4.3, §7.4) -->
      <template v-if="action.kind === 'SensorEvent'">
        <div class="pair">
          <div class="field">
            <label :for="`${id}-sensor`">Sensor (Simple)</label>
            <SensorPicker
              :model-value="action.sensorId ? [action.sensorId] : []"
              :input-id="`${id}-sensor`"
              single
              :only="['SIMPLE']"
              label="Sensor"
              :label-of="(sid) => nameOf('Sensor', sid)"
              :invalid="!!err('sensorId')"
              :disabled="!canEdit"
              @update:model-value="(ids) => (action.sensorId = ids[0] ?? null)"
              @picked="pickedSensor"
            />
            <small v-if="err('sensorId')" class="field-error">{{ err('sensorId') }}</small>
          </div>
          <div class="field">
            <label :for="`${id}-code`">Code</label>
            <InputNumber
              v-model="action.code"
              :input-id="`${id}-code`"
              :min="100"
              :max="999"
              :use-grouping="false"
              :invalid="!!err('code')"
              :disabled="!canEdit"
            />
            <small v-if="err('code')" class="field-error">{{ err('code') }}</small>
          </div>
        </div>
        <template v-if="!end">
          <label class="switch">
            <ToggleSwitch v-model="action.passThrough" :disabled="!canEdit" data-test="action-pass-through" />
            <span>Pass through to logic</span>
          </label>
          <small class="field-hint">{{
            action.passThrough
              ? 'Other logics may react to the event. A circle is refused when saving.'
              : 'Off: rules, boards and the dashboard see the event; no logic reacts to it.'
          }}</small>
          <p v-if="action.passThrough && reactedBy" class="then small" data-test="action-reacted-by">
            <template v-if="reactedBy.length">
              Then:
              <template v-for="(l, i) in reactedBy" :key="l.id"
                >{{ i ? ', ' : ''
                }}<RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }">{{ l.name }}</RouterLink
                ><span v-if="!l.enabled" class="muted"> (off)</span></template
              >
            </template>
            <span v-else class="muted">Then: no logic reacts to it yet.</span>
          </p>
          <p v-else-if="action.passThrough" class="muted small">
            Once saved, the logics that react to it are listed here.
          </p>
        </template>
      </template>

      <!-- A Redmine ticket -->
      <div v-if="action.kind === 'RedmineTicket'" class="pair">
        <div class="field">
          <label :for="`${id}-project`">Project</label>
          <Select
            v-model="action.projectId"
            :input-id="`${id}-project`"
            :options="projects"
            option-label="label"
            option-value="value"
            filter
            :placeholder="
              projects.length ? 'Choose a project' : action.projectId ? `#${action.projectId}` : 'No project'
            "
            :invalid="!!err('projectId')"
            :disabled="!canEdit"
          />
          <small v-if="err('projectId')" class="field-error">{{ err('projectId') }}</small>
        </div>
        <div class="field">
          <label :for="`${id}-tracker`">Tracker</label>
          <Select
            v-model="action.trackerId"
            :input-id="`${id}-tracker`"
            :options="trackers"
            option-label="label"
            option-value="value"
            show-clear
            :placeholder="
              trackers.length ? 'The project’s default' : action.trackerId ? `#${action.trackerId}` : 'Default'
            "
            :invalid="!!err('trackerId')"
            :disabled="!canEdit"
          />
        </div>
      </div>

      <!-- The texts (§4.6) -->
      <div v-if="hasTitle(action.kind)" class="field">
        <label :for="`${id}-title-text`"
          >{{ labels.title }}
          <span v-if="limits.title" class="muted small">{{ action.title.length }} / {{ limits.title }}</span></label
        >
        <InputText
          :id="`${id}-title-text`"
          v-model="action.title"
          :placeholder="titleDefault"
          :maxlength="limits.title ?? undefined"
          :invalid="!!err('title')"
          :disabled="!canEdit"
        />
        <small v-if="err('title')" class="field-error">{{ err('title') }}</small>
      </div>
      <div v-if="hasText(action.kind)" class="field">
        <label :for="`${id}-text`"
          >{{ labels.text }}
          <span v-if="limits.text" class="muted small">{{ action.text.length }} / {{ limits.text }}</span></label
        >
        <Textarea
          :id="`${id}-text`"
          v-model="action.text"
          rows="2"
          auto-resize
          :placeholder="textDefault"
          :maxlength="limits.text ?? undefined"
          :invalid="!!err('text')"
          :disabled="!canEdit"
        />
        <small v-if="err('text')" class="field-error">{{ err('text') }}</small>
        <small v-else-if="unknown.length" class="field-error">Unknown: {{ unknownText }}</small>
        <small class="field-hint">
          Left empty, the text above is used.
          <button
            type="button"
            class="link-button"
            :aria-expanded="showPlaceholders"
            @click="showPlaceholders = !showPlaceholders"
          >
            Placeholders
          </button>
        </small>
        <dl v-if="showPlaceholders" class="placeholders small" data-test="action-placeholders">
          <template v-for="p in placeholders" :key="p.name">
            <dt class="mono">{{ braced(p.name) }}</dt>
            <dd>{{ p.is }}</dd>
          </template>
        </dl>
      </div>

      <!-- The previews (§8.2) -->
      <div v-if="action.kind === 'BoardMessage'" class="field">
        <label
          >Preview<template v-if="firstBoard">, in {{ firstBoard.name }}'s theme</template></label
        >
        <BoardMessagePreview
          :kind="action.boardKind"
          :title="previewTitle"
          :text="previewText"
          :seconds="action.seconds ?? 60"
          :from="`Logic: ${logicName || 'this logic'}`"
          :board="firstBoard"
          :time-zone="timeZone"
        />
      </div>
      <div v-if="action.kind === 'LoungeMessage'" class="field">
        <label>Preview</label>
        <LoungeNoticePreview
          :kind="action.boardKind"
          :title="previewTitle"
          :text="previewText"
          :logic="logicName"
          :for-voices="action.forVoices"
        />
      </div>
    </div>
  </article>
</template>

<style scoped>
.action {
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  background: var(--pnmt-panel);
  padding: var(--pnmt-space-2) var(--pnmt-space-3) var(--pnmt-space-3);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.head {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.title {
  margin: 0;
  font-size: 1rem;
  font-weight: 600;
  flex: 1 1 auto;
}

.needs {
  white-space: nowrap;
}

.handle {
  cursor: grab;
  color: var(--pnmt-muted);
  padding: 4px;
}

.pair {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: var(--pnmt-space-3);
}

.check,
.switch {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.kind {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}

.kind-icon {
  width: 1.1em;
  height: 1.1em;
  flex: 0 0 auto;
  color: #0d6efd;
}

.kind-icon[data-kind='Alert'] {
  color: #dc3545;
}

.kind-icon[data-kind='Warning'] {
  color: #e0a800;
}

.kind-icon[data-kind='Maintenance'] {
  color: #6f42c1;
}

.kind-icon[data-kind='Success'] {
  color: #198754;
}

.hint {
  margin-left: var(--pnmt-space-2);
}

.then {
  margin: 0;
}

.placeholders {
  display: grid;
  grid-template-columns: max-content minmax(0, 1fr);
  gap: 2px var(--pnmt-space-3);
  margin: 0;
  padding: var(--pnmt-space-2);
  background: var(--pnmt-bg);
  border-radius: var(--p-border-radius-md);
}

.placeholders dd {
  margin: 0;
}

.link-button {
  background: none;
  border: 0;
  padding: 0;
  color: var(--p-primary-color);
  cursor: pointer;
  font: inherit;
}

.small {
  font-size: 0.857rem;
}

@media (max-width: 599px) {
  .pair {
    grid-template-columns: 1fr;
  }
}
</style>
