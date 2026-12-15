<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { ApiError } from '@/api/client'
import { roadApi, roadKeys, type RoadConfig, type RoadElement } from '@/api/roadboard'
import ErrorState from '@/components/ErrorState.vue'
import MarkdownEditor from '@/components/markdown/MarkdownEditor.vue'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useNotify } from '@/composables/useNotify'
import { kindNames, kindOrder, type BoardMessageKind } from '@/shared/messageKinds'
import { severityOptions } from '@/shared/zabbix'
import { useSession } from '@/stores/session'
import RoadStatusPage from '@/roadboard/RoadStatusPage.vue'
import type { RoadElementData } from '@/roadboard/types'
import '@/roadboard/road.css'
import SectionActions from '@/views/admin/cookie/SectionActions.vue'
import RoadDevicesTab from './RoadDevicesTab.vue'
import RoadStatusLineTab from './RoadStatusLineTab.vue'

/**
 * Admin → Roadboard (docs/roadboard-plan.md §12.1): page 1's elements (on or off, in order, with their settings) beside a phone-sized
 * preview, page 2, the status line, everyone's devices, and the settings. The configuration is one document: its three tabs share one
 * draft, and each ends with Save and Undo changes, as Admin's other settings do (SectionActions). The server's messages show at their
 * fields.
 */
const route = useRoute()
const session = useSession()
const notify = useNotify()
const queryClient = useQueryClient()
const manage = computed(() => session.can('Roadboard', 'Manage'))
const tab = computed(() => (route.params.tab as string | undefined) || (manage.value ? 'status' : 'line'))
const to = (t: string) => ({ name: 'roadboard', params: { tab: t } })
const tabs = computed(() =>
  manage.value
    ? [
        { key: 'status', label: 'Status page', icon: 'pi pi-th-large', to: to('status') },
        { key: 'plan', label: 'Plan page', icon: 'pi pi-calendar', to: to('plan') },
        { key: 'line', label: 'Status line', icon: 'pi pi-megaphone', to: to('line') },
        { key: 'devices', label: 'Devices', icon: 'pi pi-mobile', to: to('devices') },
        { key: 'settings', label: 'Settings', icon: 'pi pi-cog', to: to('settings') },
      ]
    : [{ key: 'line', label: 'Status line', icon: 'pi pi-megaphone', to: to('line') }],
)
const detail = useQuery({ queryKey: roadKeys.config(), queryFn: roadApi.config, enabled: manage })

// The draft is a deep copy: Vue Query's data is read only, and an edit of it would vanish.
const copy = <T,>(value: T): T => JSON.parse(JSON.stringify(value)) as T
const draft = ref<RoadConfig | null>(null)
const base = ref<RoadConfig | null>(null)
const revision = ref(0)
const dirty = computed(
  () => !!draft.value && !!base.value && JSON.stringify(draft.value) !== JSON.stringify(base.value),
)
// A refetch replaces the draft only while it is unchanged.
watch(
  () => detail.data.value,
  (d) => {
    if (d && !dirty.value) {
      draft.value = copy(d.config)
      base.value = copy(d.config)
      revision.value = d.revision
    }
  },
  { immediate: true },
)
const configTab = computed(() => ['status', 'plan', 'settings'].includes(tab.value))
const catalog = computed(() => new Map((detail.data.value?.catalog ?? []).map((c) => [c.type, c])))

const busy = ref(false)
const errors = ref<Record<string, string[]>>({})
/** A field's message from the last save: the server names them config.refreshSeconds, config.elements[2].title … */
const err = (field: string) => errors.value[`config.${field}`]?.join(' ')
const placed = (f: string) =>
  /^config\.(refreshSeconds|linkMinutes|unusedDays|offlineDays|lock|people|plan\.|elements\[|boardMessages\.)/.test(f)

async function save() {
  if (!draft.value) return
  busy.value = true
  errors.value = {}
  try {
    const saved = await roadApi.save({ config: draft.value, revision: revision.value })
    queryClient.setQueryData(roadKeys.config(), saved)
    draft.value = copy(saved.config)
    base.value = copy(saved.config)
    revision.value = saved.revision
    notify.success('Saved')
  } catch (e) {
    if (e instanceof ApiError && Object.keys(e.errors).length) {
      errors.value = e.errors
    } else if (e instanceof ApiError && e.code === 'edit_conflict') {
      errors.value = { '': ['Someone saved the roadboard since you opened it. Undo your changes to load theirs.'] }
    } else {
      notify.error(e, 'Not saved')
    }
  } finally {
    busy.value = false
  }
}

function reset() {
  errors.value = {}
  if (detail.data.value) {
    draft.value = copy(detail.data.value.config)
    base.value = copy(detail.data.value.config)
    revision.value = detail.data.value.revision
  }
}

function move(i: number, by: number) {
  const list = draft.value!.elements
  const j = i + by
  if (j < 0 || j >= list.length) return
  const [item] = list.splice(i, 1)
  list.splice(j, 0, item!)
}

// The preview: the draft as the editor would see it on a phone, refreshed a moment after each change.
const preview = ref<RoadElementData[] | null>(null)
const previewError = ref<string | null>(null)
let previewTimer: ReturnType<typeof setTimeout> | null = null
watch(
  draft,
  (value) => {
    if (!value || !manage.value) return
    if (previewTimer) clearTimeout(previewTimer)
    previewTimer = setTimeout(async () => {
      try {
        preview.value = await roadApi.preview({ config: value })
        previewError.value = null
      } catch (e) {
        previewError.value = e instanceof Error ? e.message : String(e)
      }
    }, 400)
  },
  { deep: true, immediate: true },
)
const zone = Intl.DateTimeFormat().resolvedOptions().timeZone

// PrimeVue's Select shows nothing for a null value: "any importance" is '' here, null in the document.
const importance = [
  { value: '', label: 'Any importance' },
  { value: 'Normal', label: 'Normal and high' },
  { value: 'High', label: 'High only' },
]
const importanceOf = (e: RoadElement) => e.settings.importance ?? ''
const setImportance = (e: RoadElement, v: string) =>
  (e.settings.importance = v === '' ? null : (v as 'Normal' | 'High'))
const countBy = [
  { value: 'Sensors', label: 'Sensors' },
  { value: 'Hosts', label: 'Hosts with one' },
]
const tiles = [
  { value: 'Open', label: 'Open' },
  { value: 'Urgent', label: 'Urgent' },
  { value: 'Unassigned', label: 'Unassigned' },
  { value: 'Overdue', label: 'Overdue' },
  { value: 'ReceivedToday', label: 'Received today' },
  { value: 'SolvedToday', label: 'Solved today' },
] as const
function toggleTile(e: RoadElement, tile: (typeof tiles)[number]['value']) {
  const list = e.settings.redmineTiles ?? []
  e.settings.redmineTiles = list.includes(tile) ? list.filter((t) => t !== tile) : [...list, tile]
}
const groups = (e: RoadElement) => (e.settings.groups ?? []).join(', ')
function setGroups(e: RoadElement, text: string) {
  e.settings.groups = text
    .split(',')
    .map((g) => g.trim())
    .filter((g) => g.length > 0)
}
const people = [
  { value: 'Names', label: 'Names' },
  { value: 'Initials', label: 'Initials' },
]
const locks = [
  { value: 'Optional', label: 'Up to each device' },
  { value: 'Required', label: 'Required on every device' },
]
const open = ref<string | null>(null)
/** A text's name in the list: its title, else its first words. */
const label = (e: RoadElement) =>
  e.title ||
  (e.type === 'Text' && e.settings.text?.trim()
    ? `Text: ${e.settings.text
        .trim()
        .split('\n')[0]!
        .replace(/^[#>*\-\s]+/, '')
        .slice(0, 40)}`
    : catalog.value.get(e.type)?.label || e.type)

// Texts (§7.1): up to five, each with an id of its own, in Markdown with the knowledge base's editor.
const maxTexts = 5
const texts = computed(() => draft.value?.elements.filter((e) => e.type === 'Text').length ?? 0)
function addText() {
  const bytes = crypto.getRandomValues(new Uint8Array(3))
  const id = 'text-' + Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('')
  draft.value!.elements.unshift({
    id,
    type: 'Text',
    enabled: true,
    title: null,
    settings: { suppressed: false, warnings: true, messages: false, text: '' },
  })
  open.value = id
}
function removeText(i: number) {
  draft.value!.elements.splice(i, 1)
}

// Board messages from the roadboard (§8.4): which boards, which kinds, how long at most.
function toggleIn<T>(list: T[], value: T): T[] {
  return list.includes(value) ? list.filter((x) => x !== value) : [...list, value]
}
const messages = computed(() => draft.value?.boardMessages ?? null)
const boardName = computed(() => new Map((detail.data.value?.boards ?? []).map((b) => [b.id, b])))
/** Boards the document names that no longer exist: shown, so that unticking them is possible. */
const goneBoards = computed(() => (messages.value?.boardIds ?? []).filter((id) => !boardName.value.has(id)))
const toggleBoard = (id: string) => (messages.value!.boardIds = toggleIn(messages.value!.boardIds, id))
const toggleKind = (k: BoardMessageKind) => (messages.value!.kinds = toggleIn(messages.value!.kinds, k))
</script>

<template>
  <div class="page">
    <PageHeader title="Roadboard" :crumbs="[{ label: 'Admin' }]" />
    <TabNav :items="tabs" :active="tab" label="Roadboard" />

    <ErrorState
      v-if="manage && configTab && detail.isError.value && !draft"
      :error="detail.error.value"
      what="the roadboard"
      @retry="detail.refetch()"
    />
    <div v-else-if="manage && configTab && !draft" class="center">
      <ProgressSpinner style="width: 32px; height: 32px" />
    </div>

    <template v-else-if="configTab && draft && detail.data.value">
      <Message v-if="!detail.data.value.operatorEnabled" severity="warn" :closable="false">
        Roadboard__Enabled=false in PNMT's settings: all of /pnmt-road/ answers 404.
      </Message>
      <Message v-else-if="!base?.enabled" severity="info" :closable="false">
        The roadboard is off: no phone shows anything.
        <RouterLink v-if="tab !== 'settings'" :to="to('settings')">Switch it on under Settings.</RouterLink>
      </Message>

      <!-- Page 1 (§7): the elements and the preview. -->
      <div v-if="tab === 'status'" class="tab road-admin">
        <section class="panel" aria-labelledby="road-elements-title">
          <div id="road-elements-title" class="panel-header">Elements</div>
          <div class="panel-body form">
            <p class="muted small">
              Each element shows to a person only with its area's right (Errors, Warnings and Hosts with errors:
              Monitoring: View; Zabbix: Zabbix: View; Redmine: Redmine: View); Cookie and Seraph and texts show to
              everyone. The order here is the order on the phone; hosts with errors, Cookie and Seraph, and texts take
              the whole width.
            </p>
            <div class="road-admin-add">
              <Button
                label="Add a text"
                icon="pi pi-plus"
                size="small"
                severity="secondary"
                outlined
                :disabled="texts >= maxTexts"
                @click="addText"
              />
              <small class="field-hint">Markdown, as in the knowledge base; up to {{ maxTexts }}.</small>
            </div>
            <ul class="road-admin-list">
              <li v-for="(e, i) in draft.elements" :key="e.id" :data-test="`road-element-${e.type}`">
                <div class="road-admin-row">
                  <ToggleSwitch v-model="e.enabled" :input-id="`road-on-${e.id}`" :aria-label="`${label(e)} on`" />
                  <div class="road-admin-name">
                    <label :for="`road-on-${e.id}`">{{ label(e) }}</label>
                    <small class="field-hint">{{
                      catalog.get(e.type)?.available === false
                        ? catalog.get(e.type)?.reason
                        : catalog.get(e.type)?.description
                    }}</small>
                  </div>
                  <Button
                    v-if="e.type !== 'StatusLine'"
                    :icon="open === e.id ? 'pi pi-chevron-up' : 'pi pi-sliders-h'"
                    text
                    size="small"
                    severity="secondary"
                    :aria-label="`${label(e)}, settings`"
                    :aria-expanded="open === e.id"
                    @click="open = open === e.id ? null : e.id"
                  />
                  <Button
                    icon="pi pi-arrow-up"
                    text
                    size="small"
                    severity="secondary"
                    :aria-label="`Move ${label(e)} up`"
                    :disabled="i === 0"
                    @click="move(i, -1)"
                  />
                  <Button
                    icon="pi pi-arrow-down"
                    text
                    size="small"
                    severity="secondary"
                    :aria-label="`Move ${label(e)} down`"
                    :disabled="i === draft.elements.length - 1"
                    @click="move(i, 1)"
                  />
                  <Button
                    v-if="e.type === 'Text'"
                    icon="pi pi-trash"
                    text
                    size="small"
                    severity="danger"
                    :aria-label="`Remove ${label(e)}`"
                    @click="removeText(i)"
                  />
                </div>
                <small v-if="err(`elements[${i}].title`)" class="field-error">{{ err(`elements[${i}].title`) }}</small>
                <div v-if="open === e.id" class="form-grid road-admin-settings">
                  <div class="field">
                    <label :for="`road-title-${e.id}`">Title</label>
                    <InputText
                      :id="`road-title-${e.id}`"
                      v-model="e.title"
                      :placeholder="catalog.get(e.type)?.label"
                      maxlength="40"
                    />
                    <small class="field-hint">{{
                      e.type === 'Text' ? 'Empty: no heading.' : `Empty: ${catalog.get(e.type)?.label}.`
                    }}</small>
                  </div>
                  <div v-if="e.type === 'Text'" class="field road-admin-text">
                    <span class="label">Text</span>
                    <MarkdownEditor
                      :model-value="e.settings.text ?? ''"
                      mode="field"
                      layout="inline"
                      height="14rem"
                      :uploads="false"
                      placeholder="What people on the road should know: numbers to call, where the keys are…"
                      @update:model-value="e.settings.text = $event"
                    />
                    <small v-if="err(`elements[${i}].settings.text`)" class="field-error">{{
                      err(`elements[${i}].settings.text`)
                    }}</small>
                    <small v-else class="field-hint">Up to 8,000 characters. Pictures and files aren't possible.</small>
                  </div>
                  <template v-if="e.type === 'Problems'">
                    <div class="field">
                      <label :for="`road-rows-${e.id}`">Hosts at most</label>
                      <InputNumber
                        v-model="e.settings.rows"
                        :input-id="`road-rows-${e.id}`"
                        :min="1"
                        :max="50"
                        :invalid="!!err(`elements[${i}].settings.rows`)"
                      />
                      <small v-if="err(`elements[${i}].settings.rows`)" class="field-error">{{
                        err(`elements[${i}].settings.rows`)
                      }}</small>
                      <small v-else class="field-hint">1 to 50; the worst first, as on the dashboard.</small>
                    </div>
                    <div class="field">
                      <div class="switch-row">
                        <ToggleSwitch v-model="e.settings.warnings" :input-id="`road-pw-${e.id}`" />
                        <label :for="`road-pw-${e.id}`">Warnings too</label>
                      </div>
                      <small class="field-hint">Off: failing sensors only.</small>
                    </div>
                    <div class="field">
                      <div class="switch-row">
                        <ToggleSwitch v-model="e.settings.messages" :input-id="`road-pm-${e.id}`" />
                        <label :for="`road-pm-${e.id}`">The sensors' messages</label>
                      </div>
                      <small class="field-hint">Off: names and states only. Messages can hold details.</small>
                    </div>
                  </template>
                  <template v-if="e.type === 'Errors' || e.type === 'Warnings'">
                    <div class="field">
                      <label :for="`road-imp-${e.id}`">Sensors of</label>
                      <Select
                        :model-value="importanceOf(e)"
                        :input-id="`road-imp-${e.id}`"
                        :options="importance"
                        option-label="label"
                        option-value="value"
                        @update:model-value="(v: string) => setImportance(e, v)"
                      />
                    </div>
                    <div class="field">
                      <label :for="`road-count-${e.id}`">The large number counts</label>
                      <Select
                        v-model="e.settings.countBy"
                        :input-id="`road-count-${e.id}`"
                        :options="countBy"
                        option-label="label"
                        option-value="value"
                      />
                    </div>
                  </template>
                  <template v-if="e.type === 'Zabbix'">
                    <div class="field">
                      <label :for="`road-sev-${e.id}`">From severity</label>
                      <Select
                        v-model="e.settings.severity"
                        :input-id="`road-sev-${e.id}`"
                        :options="severityOptions"
                        option-label="label"
                        option-value="value"
                      />
                    </div>
                    <div class="field">
                      <label :for="`road-groups-${e.id}`">Host groups</label>
                      <InputText
                        :id="`road-groups-${e.id}`"
                        :model-value="groups(e)"
                        @update:model-value="setGroups(e, $event ?? '')"
                      />
                      <small class="field-hint">Comma-separated; empty: every group.</small>
                    </div>
                    <div class="field">
                      <div class="switch-row">
                        <ToggleSwitch v-model="e.settings.suppressed" :input-id="`road-supp-${e.id}`" />
                        <label :for="`road-supp-${e.id}`">Count suppressed problems</label>
                      </div>
                    </div>
                  </template>
                  <template v-if="e.type === 'Redmine'">
                    <div class="field">
                      <label :for="`road-project-${e.id}`">Project id</label>
                      <InputNumber
                        v-model="e.settings.projectId"
                        :input-id="`road-project-${e.id}`"
                        :use-grouping="false"
                      />
                      <small class="field-hint">Empty: every project PNMT reads.</small>
                    </div>
                    <div class="field">
                      <span class="label">Tiles</span>
                      <div class="road-admin-tiles">
                        <label v-for="t in tiles" :key="t.value" class="check">
                          <input
                            type="checkbox"
                            :checked="(e.settings.redmineTiles ?? []).includes(t.value)"
                            @change="toggleTile(e, t.value)"
                          />
                          {{ t.label }}
                        </label>
                      </div>
                    </div>
                  </template>
                </div>
              </li>
            </ul>
            <SectionActions :busy="busy" :dirty="dirty" :errors="errors" :placed="placed" @save="save" @reset="reset" />
          </div>
        </section>
        <section class="panel" aria-labelledby="road-preview-title">
          <div id="road-preview-title" class="panel-header">Preview</div>
          <div class="panel-body">
            <p class="muted small">
              As you would see it on a phone, with live data. The status line shows only while it is set.
            </p>
            <div class="road road-phone" data-test="road-preview">
              <RoadStatusPage v-if="preview" :elements="preview" :time-zone="zone" />
              <p v-else class="muted small">Loading…</p>
            </div>
            <small v-if="previewError" class="field-error">{{ previewError }}</small>
          </div>
        </section>
      </div>

      <!-- Page 2 (§9). -->
      <div v-else-if="tab === 'plan'" class="tab">
        <section class="panel" aria-labelledby="road-plan-title">
          <div id="road-plan-title" class="panel-header">Plan page</div>
          <div class="panel-body form">
            <p class="muted small">
              The availability plan on the phone: read-only, except one's own column (from today on) and one's own
              notes, for everyone in the plan.
            </p>
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="draft.plan.enabled" input-id="road-plan-on" />
                <label for="road-plan-on">Show the plan page</label>
              </div>
              <small class="field-hint">Off: phones have only the status page.</small>
            </div>
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="draft.plan.edit" input-id="road-plan-edit" :disabled="!draft.plan.enabled" />
                <label for="road-plan-edit">Own column and own notes editable</label>
              </div>
              <small class="field-hint"
                >Nothing else is ever editable on the phone: not others' columns, the past, the responsible.</small
              >
            </div>
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="draft.plan.team" input-id="road-plan-team" :disabled="!draft.plan.enabled" />
                <label for="road-plan-team">Team shows everyone in the plan</label>
              </div>
              <small class="field-hint"
                >Team is the admin's plan table: the responsible, the fallback, the comment, the notes, the counts and
                the people, one's own column first. Off: one's own column only, without the others' days.</small
              >
            </div>
            <div class="form-grid">
              <div class="field">
                <label for="road-plan-back">Days before today</label>
                <InputNumber
                  v-model="draft.plan.daysBack"
                  input-id="road-plan-back"
                  :min="0"
                  :max="31"
                  :invalid="!!err('plan.daysBack')"
                />
                <small v-if="err('plan.daysBack')" class="field-error">{{ err('plan.daysBack') }}</small>
                <small v-else class="field-hint">0 to 31.</small>
              </div>
              <div class="field">
                <label for="road-plan-ahead">Days after today</label>
                <InputNumber
                  v-model="draft.plan.daysAhead"
                  input-id="road-plan-ahead"
                  :min="7"
                  :max="120"
                  :invalid="!!err('plan.daysAhead')"
                />
                <small v-if="err('plan.daysAhead')" class="field-error">{{ err('plan.daysAhead') }}</small>
                <small v-else class="field-hint">7 to 120.</small>
              </div>
              <div class="field">
                <label for="road-plan-past">Own days editable back (days)</label>
                <InputNumber
                  v-model="draft.plan.pastDays"
                  input-id="road-plan-past"
                  :min="0"
                  :max="31"
                  :disabled="!draft.plan.edit"
                  :invalid="!!err('plan.pastDays')"
                />
                <small v-if="err('plan.pastDays')" class="field-error">{{ err('plan.pastDays') }}</small>
                <small v-else class="field-hint"
                  >0 to 31: the near past, for a day someone forgot. 0: from today on.</small
                >
              </div>
              <div class="field">
                <label for="road-people">People are named by</label>
                <Select
                  v-model="draft.people"
                  input-id="road-people"
                  :options="people"
                  option-label="label"
                  option-value="value"
                />
                <small class="field-hint">On the plan and in On duty today.</small>
              </div>
            </div>
            <SectionActions :busy="busy" :dirty="dirty" :errors="errors" :placed="placed" @save="save" @reset="reset" />
          </div>
        </section>
      </div>

      <!-- Settings (§6). -->
      <div v-else-if="tab === 'settings'" class="tab">
        <section class="panel" aria-labelledby="road-general-title">
          <div id="road-general-title" class="panel-header">The roadboard</div>
          <div class="panel-body form">
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="draft.enabled" input-id="road-on" />
                <label for="road-on">The roadboard is on</label>
              </div>
              <small class="field-hint">Off: phones show "switched off"; their devices stay connected.</small>
            </div>
            <div class="form-grid">
              <div class="field">
                <label for="road-refresh">Phones refresh every (seconds)</label>
                <InputNumber
                  v-model="draft.refreshSeconds"
                  input-id="road-refresh"
                  :min="30"
                  :max="600"
                  :invalid="!!err('refreshSeconds')"
                />
                <small v-if="err('refreshSeconds')" class="field-error">{{ err('refreshSeconds') }}</small>
                <small v-else class="field-hint">30 to 600, while the app is in front.</small>
              </div>
              <div class="field">
                <label for="road-offline">Data kept on a phone without a connection (days)</label>
                <InputNumber
                  v-model="draft.offlineDays"
                  input-id="road-offline"
                  :min="1"
                  :max="90"
                  :invalid="!!err('offlineDays')"
                />
                <small v-if="err('offlineDays')" class="field-error">{{ err('offlineDays') }}</small>
                <small v-else class="field-hint">1 to 90; older data is deleted when the app opens.</small>
              </div>
            </div>
          </div>
        </section>

        <section class="panel" aria-labelledby="road-devices-title">
          <div id="road-devices-title" class="panel-header">Devices and links</div>
          <div class="panel-body form">
            <div class="form-grid">
              <div class="field">
                <label for="road-link">Links are valid for (minutes)</label>
                <InputNumber
                  v-model="draft.linkMinutes"
                  input-id="road-link"
                  :min="15"
                  :max="10080"
                  :invalid="!!err('linkMinutes')"
                />
                <small v-if="err('linkMinutes')" class="field-error">{{ err('linkMinutes') }}</small>
                <small v-else class="field-hint">15 minutes to 7 days; a link works once.</small>
              </div>
              <div class="field">
                <label for="road-unused">Unused devices are removed after (days)</label>
                <InputNumber
                  v-model="draft.unusedDays"
                  input-id="road-unused"
                  :min="7"
                  :max="365"
                  :invalid="!!err('unusedDays')"
                />
                <small v-if="err('unusedDays')" class="field-error">{{ err('unusedDays') }}</small>
                <small v-else class="field-hint">7 to 365.</small>
              </div>
              <div class="field">
                <span class="label">Devices per person</span>
                <div>{{ detail.data.value.maxDevices }}</div>
                <small class="field-hint">Roadboard__MaxDevices in .env, 1 to 20.</small>
              </div>
            </div>
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="draft.devicesConnectDevices" input-id="road-ddd" />
                <label for="road-ddd">A connected device may connect further devices</label>
              </div>
              <small class="field-hint">
                On: someone on the road can set up a new phone without the admin UI; a stolen phone could too. Removing
                a device removes those it connected.
              </small>
            </div>
          </div>
        </section>

        <section class="panel" aria-labelledby="road-lock-title">
          <div id="road-lock-title" class="panel-header">App lock</div>
          <div class="panel-body form">
            <div class="field narrow">
              <label for="road-lock">A PIN or the phone's fingerprint or face</label>
              <Select
                v-model="draft.lock"
                input-id="road-lock"
                :options="locks"
                option-label="label"
                option-value="value"
              />
              <small class="field-hint"
                >Required: a device shows nothing until it has a PIN, and can't switch it off.</small
              >
            </div>
          </div>
        </section>

        <section v-if="messages" class="panel" aria-labelledby="road-messages-title">
          <div id="road-messages-title" class="panel-header">Board messages from the roadboard</div>
          <div class="panel-body form">
            <div class="field">
              <div class="switch-row">
                <ToggleSwitch v-model="messages.enabled" input-id="road-msg-on" />
                <label for="road-msg-on">People may send a message to a board from the roadboard</label>
              </div>
              <small class="field-hint"
                >Only those who may send board messages (Boards: Message) see it, and only to the boards below.</small
              >
            </div>
            <div class="field">
              <span class="label">Boards</span>
              <div class="road-admin-tiles" data-test="road-msg-boards">
                <label v-for="b in detail.data.value.boards" :key="b.id" class="check">
                  <input
                    type="checkbox"
                    :checked="messages.boardIds.includes(b.id)"
                    :disabled="!messages.enabled"
                    @change="toggleBoard(b.id)"
                  />
                  {{ b.name }}<span v-if="!b.usable" class="muted"> (off or without messages)</span>
                </label>
                <label v-for="id in goneBoards" :key="id" class="check">
                  <input type="checkbox" checked :disabled="!messages.enabled" @change="toggleBoard(id)" />
                  <span class="muted">A deleted board</span>
                </label>
              </div>
              <small v-if="err('boardMessages.boardIds')" class="field-error">{{
                err('boardMessages.boardIds')
              }}</small>
              <small v-else-if="!detail.data.value.boards.length" class="field-hint">No boards yet.</small>
            </div>
            <div class="field">
              <span class="label">Kinds</span>
              <div class="road-admin-tiles">
                <label v-for="k in kindOrder" :key="k" class="check">
                  <input
                    type="checkbox"
                    :checked="messages.kinds.includes(k)"
                    :disabled="!messages.enabled"
                    @change="toggleKind(k)"
                  />
                  {{ kindNames[k] }}
                </label>
              </div>
              <small v-if="err('boardMessages.kinds')" class="field-error">{{ err('boardMessages.kinds') }}</small>
            </div>
            <div class="field narrow">
              <label for="road-msg-minutes">Shown for at most (minutes)</label>
              <InputNumber
                v-model="messages.maxMinutes"
                input-id="road-msg-minutes"
                :min="1"
                :max="detail.data.value.messageMaxMinutes"
                :disabled="!messages.enabled"
                :invalid="!!err('boardMessages.maxMinutes')"
              />
              <small v-if="err('boardMessages.maxMinutes')" class="field-error">{{
                err('boardMessages.maxMinutes')
              }}</small>
              <small v-else class="field-hint"
                >1 to {{ detail.data.value.messageMaxMinutes }} (Boards__MessageMaxMinutes).</small
              >
            </div>
          </div>
        </section>

        <section class="panel" aria-labelledby="road-address-title">
          <div id="road-address-title" class="panel-header">Address</div>
          <div class="panel-body form">
            <p class="small">
              Phones use <code>{{ detail.data.value.url }}</code> (Roadboard__BaseUrl, else PublicBaseUrl). From
              outside, the reverse proxy needs to pass <code>/pnmt-road/</code> only.
            </p>
          </div>
        </section>

        <SectionActions :busy="busy" :dirty="dirty" :errors="errors" :placed="placed" @save="save" @reset="reset" />
      </div>
    </template>

    <RoadStatusLineTab v-else-if="tab === 'line'" />
    <RoadDevicesTab v-else-if="tab === 'devices'" />
  </div>
</template>

<style scoped>
.tab {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.tab > .panel,
.tab > .section-actions {
  max-width: 960px;
}

.road-admin {
  display: grid;
  grid-template-columns: minmax(0, 1fr) 420px;
  align-items: start;
}

.road-admin > .panel {
  max-width: none;
}

@media (max-width: 1100px) {
  .road-admin {
    grid-template-columns: 1fr;
  }
}

.road-admin-list {
  list-style: none;
  padding: 0;
  margin: 0;
}

.road-admin-list li {
  border-bottom: 1px solid var(--p-content-border-color);
  padding: var(--pnmt-space-2) 0;
}

.road-admin-row {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.road-admin-name {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.road-admin-name label {
  font-weight: 500;
}

.road-admin-settings {
  padding: var(--pnmt-space-2) 0 var(--pnmt-space-1) 3.2rem;
}

.road-admin-add {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  margin: var(--pnmt-space-2) 0;
}

.road-admin-text {
  grid-column: 1 / -1;
}

.road-admin-tiles {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1) var(--pnmt-space-3);
}

.switch-row {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.switch-row label {
  font-weight: 500;
}

.road-phone {
  width: 360px;
  max-width: 100%;
  min-height: 300px;
  padding: 0.75rem;
  border-radius: 24px;
  border: 6px solid #1f2533;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-4);
}

.small {
  margin: 0;
  font-size: 0.857rem;
}
</style>
