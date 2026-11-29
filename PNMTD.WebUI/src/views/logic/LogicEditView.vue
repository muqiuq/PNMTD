<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Textarea from 'primevue/textarea'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import { logicApi, logicKeys, type LogicDetail, type LogicRefName } from '@/api/logic'
import ErrorState from '@/components/ErrorState.vue'
import MoreMenu from '@/components/MoreMenu.vue'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useActions } from '@/composables/useActions'
import { formatAbsolute } from '@/format'
import { useSession } from '@/stores/session'
import ActionsCard from './ActionsCard.vue'
import ConditionsCard from './ConditionsCard.vue'
import {
  copy,
  draftProblems,
  newDraft,
  snapshot,
  toDefinition,
  toDraft,
  toRequest,
  withoutBlanks,
  type LogicDraft,
} from './draft'
import { namesOf, provideEditor } from './editorContext'
import { cycleText, mapSaveError, noErrors } from './errors'
import LimitsCard from './LimitsCard.vue'
import RunsTable from './RunsTable.vue'
import { sentence } from './sentence'
import SentenceText from './SentenceText.vue'
import TestPanel from './TestPanel.vue'
import TriggerCard from './TriggerCard.vue'
import { useLogicActions } from './useLogicActions'
import { useLogicPickers } from './useLogicPickers'

/**
 * A logic (docs/logic-plan.md §8.2): its name, on or off, and four cards, When, Only if, Then and When it's over, then the Limits; the
 * sentence on top follows every change, the test at the side runs the draft as it is (§8.3), and a tab has its runs (§8.4). The draft
 * is a deep copy of the query's data, loaded once, so a refetch never resets an edit. Saving shows the server's refusals at their
 * fields; without Logic: Edit the page reads only. Without an id, a new logic, empty or from a template (?template=).
 */
const props = defineProps<{ id?: string }>()
const route = useRoute()
const router = useRouter()
const queryClient = useQueryClient()
const session = useSession()
const { ask, notify } = useActions()
const logicActions = useLogicActions()
const canEdit = computed(() => session.can('Logic', 'Edit'))
const tab = computed(() => (props.id && route.params.tab === 'runs' ? 'runs' : 'edit'))
const templateKey = computed(() =>
  !props.id && typeof route.query.template === 'string' ? route.query.template : null,
)

const existing = useQuery({
  queryKey: computed(() => logicKeys.one(props.id ?? 'new')),
  queryFn: () => logicApi.get(props.id!),
  enabled: computed(() => !!props.id),
})
const templates = useQuery({
  queryKey: logicKeys.templates,
  queryFn: logicApi.templates,
  enabled: computed(() => !!templateKey.value),
  staleTime: 300_000,
})

const draft = ref<LogicDraft>(newDraft())
const names = ref<LogicRefName[]>([])
const updatedAt = ref<string | null>(null)
const loaded = ref(!props.id && !templateKey.value)
const saved = ref(snapshot(draft.value))
const detail = ref<LogicDetail | null>(null)
const errors = ref(noErrors())
const problems = ref<string[]>([])

function load(d: LogicDetail) {
  draft.value = toDraft(d)
  names.value = copy(d.names)
  updatedAt.value = d.updatedAt
  detail.value = copy(d)
  loaded.value = true
  saved.value = snapshot(draft.value)
}
watch(
  () => existing.data.value,
  (d) => {
    if (d && d.id === props.id && (!loaded.value || detail.value?.id !== d.id)) load(d)
  },
  { immediate: true },
)
// Another logic in the same page (a duplicate opened from here, a link in "Then:"): its own draft, once its data is there.
watch(
  () => props.id,
  (id) => {
    if (!id || detail.value?.id === id) return
    loaded.value = false
    detail.value = null
    errors.value = noErrors()
    problems.value = []
    const d = existing.data.value
    if (d && d.id === id) load(d)
  },
)
watch(
  () => templates.data.value,
  (list) => {
    if (!list || loaded.value || !templateKey.value) return
    const t = list.find((x) => x.key === templateKey.value)
    if (t) {
      draft.value = toDraft({
        name: t.name,
        description: t.description,
        mode: t.mode,
        definition: withoutBlanks(t.definition),
      })
      saved.value = snapshot(newDraft())
    }
    loaded.value = true
  },
  { immediate: true },
)
const dirty = computed(() => loaded.value && snapshot(draft.value) !== saved.value)

const saving = ref(false)
const { remember, nameOf } = namesOf(names)
const pickers = useLogicPickers(
  names,
  computed(() => loaded.value),
)
provideEditor({
  names,
  remember,
  nameOf,
  canEdit,
  mode: computed(() => draft.value.mode),
  errors,
  logicName: computed(() => draft.value.name.trim()),
  pickers,
})

const segments = computed(() =>
  sentence(toDefinition(draft.value), draft.value.mode, { names: names.value, projects: pickers.projectNames.value }),
)
/** The previews' sample: the first sensor the trigger names, and a code it takes. */
const sample = computed(() => {
  const t = draft.value.trigger
  const sensor = names.value.find((n) => n.kind === 'Sensor' && t.scope.sensorIds.includes(n.id))
  const host = names.value.find((n) => n.kind === 'Host' && t.scope.hostIds.includes(n.id))
  const first = Number(/\d{3}/.exec(t.codes)?.[0])
  const byKind = { Any: 400, Ok: 200, Warning: 900, Failure: 400, NotOk: 400 }[t.codeKind]
  return {
    host: sensor?.detail ?? host?.name ?? 'Host',
    sensor: sensor?.name ?? 'Sensor',
    code: Number.isFinite(first) ? first : byKind,
  }
})

async function save(base = updatedAt.value) {
  problems.value = draftProblems(draft.value)
  errors.value = noErrors()
  if (problems.value.length) return
  saving.value = true
  try {
    const body = toRequest(draft.value, props.id ? base : null)
    const result = props.id ? await logicApi.update(props.id, body) : await logicApi.create(body)
    notify.success(`${result.name} saved`)
    queryClient.setQueryData(logicKeys.one(result.id), result)
    await queryClient.invalidateQueries({ queryKey: logicKeys.list })
    await queryClient.invalidateQueries({ queryKey: ['logic', 'used-by'] })
    load(result)
    if (!props.id) await router.replace({ name: 'logic-edit', params: { id: result.id } })
  } catch (e) {
    const mapped = mapSaveError(e, draft.value)
    if (mapped) errors.value = mapped
    else notify.error(e, 'Not saved')
  } finally {
    saving.value = false
  }
}

async function loadTheirs() {
  const d = await queryClient.fetchQuery({
    queryKey: logicKeys.one(props.id!),
    queryFn: () => logicApi.get(props.id!),
    staleTime: 0,
  })
  load(d)
  errors.value = noErrors()
}
async function saveAnyway() {
  try {
    const d = await logicApi.get(props.id!)
    await save(d.updatedAt)
  } catch (e) {
    notify.error(e, 'Not saved')
  }
}

const back = () => router.push({ name: 'logic' })
async function leave(to: { name?: unknown; params: Record<string, unknown> }) {
  // The tabs of the same logic keep the draft.
  if (to.name === 'logic-edit' && to.params.id === props.id) return true
  return dirty.value && !saving.value ? await ask('Leave without saving?', 'Your changes are lost.', 'Leave') : true
}
onBeforeRouteLeave(leave)
onBeforeRouteUpdate(leave)

const tabs = computed(() =>
  props.id
    ? [
        { key: 'edit', label: 'Logic', to: { name: 'logic-edit', params: { id: props.id, tab: '' } } },
        { key: 'runs', label: 'Runs', to: { name: 'logic-edit', params: { id: props.id, tab: 'runs' } } },
      ]
    : [],
)
const more = computed(() => {
  const d = detail.value
  if (!d || !canEdit.value) return []
  return [
    { label: 'Duplicate', icon: 'pi pi-clone', command: () => logicActions.duplicate(d) },
    {
      label: 'Delete…',
      icon: 'pi pi-trash',
      command: async () => {
        if (await logicActions.remove(d)) {
          saved.value = snapshot(draft.value)
          await router.replace({ name: 'logic' })
        }
      },
    },
  ]
})
const title = computed(() =>
  props.id
    ? (detail.value?.name ?? 'Logic')
    : templateKey.value
      ? `New logic: ${draft.value.name || 'from a template'}`
      : 'New logic',
)
const hasErrors = computed(
  () =>
    !!errors.value.right ||
    !!errors.value.cycle ||
    errors.value.general.length > 0 ||
    Object.keys(errors.value.actions).length > 0 ||
    Object.keys(errors.value.endActions).length > 0 ||
    Object.keys(errors.value.conditions).length > 0 ||
    Object.keys(errors.value.trigger).length > 0 ||
    Object.keys(errors.value.limits).length > 0 ||
    !!errors.value.name ||
    !!errors.value.description,
)
</script>

<template>
  <div class="page">
    <ErrorState
      v-if="existing.isError.value"
      :error="existing.error.value"
      what="the logic"
      @retry="existing.refetch()"
    />
    <div v-else-if="!loaded" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <PageHeader :title="title" :crumbs="[{ label: 'Alerts' }, { label: 'Logic', to: { name: 'logic' } }]">
        <template #actions>
          <template v-if="tab === 'edit'">
            <Button label="Cancel" size="small" severity="secondary" text @click="back" />
            <Button
              v-if="canEdit"
              label="Save"
              icon="pi pi-check"
              size="small"
              :loading="saving"
              data-test="save-logic"
              @click="save()"
            />
          </template>
          <MoreMenu v-if="more.length" :items="more" label="More actions for this logic" />
        </template>
      </PageHeader>
      <TabNav v-if="tabs.length" :items="tabs" :active="tab" label="Logic" />

      <RunsTable v-if="tab === 'runs' && id" :logic-id="id" />
      <template v-else>
        <p class="sentence-line panel" data-test="logic-sentence" aria-live="polite">
          <i class="pi pi-bolt muted" aria-hidden="true" />
          <SentenceText :segments="segments" />
        </p>
        <Message v-if="!canEdit" severity="secondary" :closable="false" size="small" data-test="logic-read-only">
          Read only: changing logics needs Logic: Edit.
        </Message>
        <Message v-if="errors.conflict" severity="warn" :closable="false" data-test="logic-conflict">
          {{ errors.conflict.by ?? 'Someone' }} saved this logic in the meantime<template v-if="errors.conflict.at">
            ({{ formatAbsolute(errors.conflict.at) }})</template
          >.
          <span class="conflict-actions">
            <Button label="Load theirs" size="small" text @click="loadTheirs" />
            <Button label="Save mine anyway" size="small" severity="danger" text @click="saveAnyway" />
          </span>
        </Message>
        <Message v-if="errors.cycle" severity="error" :closable="false" data-test="logic-cycle">
          {{ cycleText(errors.cycle) }}. A narrower scope or another code breaks the circle, or pass through off.
        </Message>
        <Message v-if="errors.right" severity="error" :closable="false" data-test="logic-right">
          Not saved: {{ errors.right }}
        </Message>
        <Message
          v-if="
            problems.length ||
            errors.general.length ||
            (hasErrors && !errors.right && !errors.cycle && !errors.conflict)
          "
          severity="error"
          :closable="false"
          data-test="logic-problems"
        >
          <template v-if="problems.length || errors.general.length">
            <ul class="problems">
              <li v-for="p in [...problems, ...errors.general]" :key="p">{{ p }}</li>
            </ul>
          </template>
          <template v-else>Not saved: see the marked fields.</template>
        </Message>

        <div class="columns">
          <div class="main">
            <section class="panel" aria-labelledby="logic-fields-title">
              <div id="logic-fields-title" class="panel-header">Logic</div>
              <div class="panel-body form">
                <div class="name-row">
                  <div class="field grow">
                    <label for="logic-name">Name</label>
                    <InputText
                      id="logic-name"
                      v-model="draft.name"
                      maxlength="100"
                      placeholder="UPS on battery"
                      :invalid="!!errors.name"
                      :disabled="!canEdit"
                      data-test="logic-name"
                    />
                    <small v-if="errors.name" class="field-error">{{ errors.name }}</small>
                  </div>
                  <label class="switch">
                    <ToggleSwitch v-model="draft.enabled" :disabled="!canEdit" input-id="logic-enabled" />
                    <span>{{ draft.enabled ? 'On' : 'Off' }}</span>
                  </label>
                </div>
                <div class="field">
                  <label for="logic-description">Description</label>
                  <Textarea
                    id="logic-description"
                    v-model="draft.description"
                    rows="2"
                    auto-resize
                    maxlength="1000"
                    placeholder="What it is for (optional)"
                    :invalid="!!errors.description"
                    :disabled="!canEdit"
                  />
                  <small v-if="errors.description" class="field-error">{{ errors.description }}</small>
                </div>
                <p v-if="detail" class="muted small saved-by">
                  Saved {{ formatAbsolute(detail.updatedAt)
                  }}<template v-if="detail.updatedByName"> by {{ detail.updatedByName }}</template
                  >: the actions' rights were checked then.
                  <template v-if="detail.reactsTo.length">
                    Reacts to the events of
                    <template v-for="(l, i) in detail.reactsTo" :key="l.id"
                      >{{ i ? ', ' : ''
                      }}<RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }">{{
                        l.name
                      }}</RouterLink></template
                    >.
                  </template>
                </p>
                <ul v-if="detail?.problems.length" class="problems warn small">
                  <li v-for="p in detail.problems" :key="p"><i class="pi pi-exclamation-triangle" /> {{ p }}</li>
                </ul>
              </div>
            </section>

            <TriggerCard v-model="draft.trigger" />
            <ConditionsCard v-model="draft.conditions" />
            <ActionsCard v-model="draft.actions" :reacted-by="detail?.reactedBy ?? null" :sample="sample" />
            <ActionsCard
              v-if="draft.mode === 'WhileItLasts'"
              v-model="draft.endActions"
              v-model:boards="draft.actions"
              end
              :sample="sample"
            />
            <LimitsCard v-model="draft" />
          </div>
          <aside class="side">
            <TestPanel :draft="draft" :logic-id="id ?? null" />
          </aside>
        </div>
      </template>
    </template>
  </div>
</template>

<style scoped>
.sentence-line {
  display: flex;
  gap: var(--pnmt-space-2);
  align-items: baseline;
  margin: 0;
  padding: var(--pnmt-space-3);
  line-height: 1.5;
  position: sticky;
  top: var(--pnmt-header-height, 48px);
  z-index: 2;
}

.columns {
  display: grid;
  grid-template-columns: minmax(0, 3fr) minmax(18rem, 2fr);
  gap: var(--pnmt-space-4);
  align-items: start;
}

.main {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-4);
  min-width: 0;
}

.side {
  position: sticky;
  top: calc(var(--pnmt-header-height, 48px) + 5rem);
  max-height: calc(100vh - var(--pnmt-header-height, 48px) - 6rem);
  overflow: auto;
}

.name-row {
  display: flex;
  gap: var(--pnmt-space-3);
  align-items: flex-end;
}

.grow {
  flex: 1 1 auto;
}

.switch {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  padding-bottom: 6px;
}

.problems {
  margin: 0;
  padding-left: 1.2em;
}

.warn {
  color: var(--pnmt-warn);
  list-style: none;
  padding-left: 0;
}

.saved-by {
  margin: 0;
}

.conflict-actions {
  margin-left: var(--pnmt-space-2);
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}

.small {
  font-size: 0.857rem;
}

@media (max-width: 899px) {
  .columns {
    grid-template-columns: 1fr;
  }

  .side {
    position: static;
    max-height: none;
  }
}
</style>
