<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import Drawer from 'primevue/drawer'
import InputText from 'primevue/inputtext'
import Menu from 'primevue/menu'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed, nextTick, ref } from 'vue'
import { useRouter } from 'vue-router'
import {
  checklistKeys,
  checklistsApi,
  uploadRunFile,
  type ChecklistRun,
  type ChecklistRunItemRequest,
} from '@/api/checklists'
import { kbApi, kbKeys } from '@/api/kb'
import ErrorState from '@/components/ErrorState.vue'
import MarkdownView from '@/components/markdown/MarkdownView.vue'
import { useActions } from '@/composables/useActions'
import { useNow } from '@/composables/useNow'
import { formatAbsolute } from '@/format'
import { useSession } from '@/stores/session'
import ChecklistPrint from './ChecklistPrint.vue'
import CompleteRunDialog from './CompleteRunDialog.vue'
import RunHandover from './RunHandover.vue'
import RunItem from './RunItem.vue'
import { progressShare, progressText, runSubtitle, sectionProgress, stateSeverity, stateText } from './checklists'
import { isPhoto, preparePhoto } from './runPhoto'

/**
 * A run (docs/checklists-plan.md §5.2), phone first: the checklist, the assignment and occurrence, who it is for and the progress;
 * the handover from the run before; the sections, each foldable with its progress; the items. Every change is saved at once, one
 * after the other, and the page follows the others filling the same run. A sticky bar keeps the progress and *Complete…* in reach.
 * Its assignee fills it without any right; View alone reads it (§10.1).
 */
const props = defineProps<{ runId: string }>()
const router = useRouter()
const queryClient = useQueryClient()
const session = useSession()
const now = useNow()
const { run: act, done, ask, notify } = useActions()

const key = computed(() => checklistKeys.run(props.runId))
const query = useQuery({
  queryKey: key,
  queryFn: () => checklistsApi.run(props.runId),
  // Others may fill the same run (§5.2): their ticks show within seconds while it is open.
  refetchInterval: (q) => (q.state.data?.may.fill ? 10_000 : false),
})
const r = computed(() => query.data.value)
const canFill = computed(() => !!r.value?.may.fill)
const canOpenChecklist = computed(() => session.can('Checklists', 'View'))
const canReadPages = computed(() => session.can('KnowledgeBase', 'View'))
const overdue = computed(
  () => !!r.value?.dueAt && !r.value.completedAt && new Date(r.value.dueAt).getTime() < now.value,
)
const set = (run: ChecklistRun) => queryClient.setQueryData(key.value, run)
// Who filled it, when that isn't only whom it is for.
const filledBy = computed(() => {
  const people = r.value?.people ?? []
  return people.length === 1 && people[0] === r.value?.assigneeName ? [] : people
})

// --- saving, one change after the other, so an older answer never overwrites a newer one --------------------------------
const saving = ref<Record<string, boolean>>({})
let chain: Promise<unknown> = Promise.resolve()
function queue<T>(work: () => Promise<T>): Promise<T | undefined> {
  const next = chain.then(work, work)
  chain = next.catch(() => undefined)
  return next.catch((e) => {
    notify.error(e, 'Not saved')
    void query.refetch()
    return undefined
  })
}
async function change(itemKey: string, request: ChecklistRunItemRequest) {
  saving.value[itemKey] = true
  const result = await queue(() => checklistsApi.setItem(props.runId, itemKey, request))
  saving.value[itemKey] = false
  if (result) set(result)
}
async function photo(itemKey: string | undefined, file: File) {
  // A phone's photo made to fit first (§5.4): at most 2,048 px, a JPEG; files that aren't images go as they are.
  let upload: { blob: Blob; name: string } = { blob: file, name: file.name || 'photo.jpg' }
  if (itemKey !== undefined || isPhoto(file)) {
    try {
      upload = await preparePhoto(file)
    } catch (e) {
      notify.error(e, itemKey ? 'Photo not added' : `${upload.name} not added`)
      return
    }
  }
  const result = await queue(() => uploadRunFile(props.runId, upload.blob, upload.name, itemKey))
  if (result) {
    set(result)
    notify.success(itemKey ? 'Photo added' : `${file.name} added`)
  }
}
async function removeFile(fileId: string) {
  const result = await queue(() => checklistsApi.removeFile(props.runId, fileId))
  if (result) set(result)
}
function pickFile(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (file) void photo(undefined, file)
  input.value = ''
}
const runFiles = computed(() => r.value?.files.filter((f) => !f.itemKey) ?? [])

// --- sections ----------------------------------------------------------------------------------------------------------
const folded = ref<Record<string, boolean>>({})
async function go(itemKey: string) {
  const section = r.value?.sections.find((s) => s.items.some((i) => i.key === itemKey))
  if (section) folded.value[section.key] = false
  await nextTick()
  document.querySelector(`[data-test="run-item-${itemKey}"]`)?.scrollIntoView({ behavior: 'smooth', block: 'center' })
}

// --- the help page beside the run --------------------------------------------------------------------------------------
const helpNumber = ref<number | null>(null)
const helpPage = useQuery({
  queryKey: computed(() => kbKeys.page(helpNumber.value ?? 0)),
  queryFn: () => kbApi.get(helpNumber.value!),
  enabled: computed(() => helpNumber.value !== null),
})
const helpOpen = computed({ get: () => helpNumber.value !== null, set: (open) => !open && (helpNumber.value = null) })

// --- complete, cancel, reopen, delete ------------------------------------------------------------------------------------
const completing = ref(false)
const reasonFor = ref<'cancel' | 'reopen' | null>(null)
const reason = ref('')
function askReason(kind: 'cancel' | 'reopen') {
  reason.value = ''
  reasonFor.value = kind
}
async function submitReason() {
  const kind = reasonFor.value
  if (!kind || !reason.value.trim()) return
  const result = await act(
    () =>
      kind === 'cancel'
        ? checklistsApi.cancel(props.runId, reason.value.trim())
        : checklistsApi.reopen(props.runId, reason.value.trim()),
    {
      success: kind === 'cancel' ? 'Run cancelled' : 'Run reopened',
      failure: kind === 'cancel' ? 'Not cancelled' : 'Not reopened',
      invalidate: [checklistKeys.all],
    },
  )
  if (result) {
    set(result)
    reasonFor.value = null
  }
}
async function remove() {
  const value = r.value!
  if (
    !(await ask(
      'Delete this run?',
      'With its ticks, photos and files. The audit log keeps that it was deleted.',
      'Delete run',
    ))
  )
    return
  if (await done(() => checklistsApi.removeRun(value.id), { success: 'Run deleted', invalidate: [checklistKeys.all] }))
    await router.push(
      canOpenChecklist.value
        ? { name: 'checklist', params: { id: value.checklist.id }, query: { tab: 'runs' } }
        : { name: 'checklists' },
    )
}
async function completed(run: ChecklistRun) {
  set(run)
  await queryClient.invalidateQueries({ queryKey: checklistKeys.all })
}
const more = ref<InstanceType<typeof Menu> | null>(null)
const menu = computed(() => [
  ...(canOpenChecklist.value && r.value
    ? [
        {
          label: 'The checklist',
          icon: 'pi pi-check-square',
          command: () => router.push({ name: 'checklist', params: { id: r.value!.checklist.id } }),
        },
      ]
    : []),
  { label: 'Print', icon: 'pi pi-print', command: () => window.print() },
  ...(r.value?.may.cancel ? [{ label: 'Cancel run…', icon: 'pi pi-ban', command: () => askReason('cancel') }] : []),
  ...(r.value?.may.reopen ? [{ label: 'Reopen…', icon: 'pi pi-replay', command: () => askReason('reopen') }] : []),
  ...(r.value?.may.delete ? [{ label: 'Delete run…', icon: 'pi pi-trash', command: remove }] : []),
])
</script>

<template>
  <div class="page run-page">
    <ErrorState v-if="query.isError.value && !r" :error="query.error.value" what="the run" @retry="query.refetch()" />
    <div v-else-if="!r" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <div class="checklist-screen">
        <header class="run-header">
          <nav class="crumbs muted" aria-label="Breadcrumb">
            <span>Operations</span> ›
            <RouterLink :to="{ name: 'checklists' }">Checklists</RouterLink>
            <template v-if="canOpenChecklist">
              ›
              <RouterLink :to="{ name: 'checklist', params: { id: r.checklist.id } }">{{
                r.checklist.name
              }}</RouterLink></template
            >
          </nav>
          <div class="title-row">
            <h1 data-test="run-title">{{ r.checklist.name }}</h1>
            <Button
              icon="pi pi-ellipsis-v"
              text
              rounded
              severity="secondary"
              aria-label="More"
              aria-haspopup="true"
              class="menu-button"
              data-test="run-more"
              @click="(e) => more?.toggle(e)"
            />
            <Menu ref="more" :model="menu" popup />
          </div>
          <p class="subtitle">{{ runSubtitle(r) }}</p>
          <p class="facts">
            <Tag :value="stateText(r.state, r.late)" :severity="stateSeverity(r.state, r.late)" data-test="run-state" />
            <Tag v-if="overdue && !r.late" value="Overdue" severity="danger" />
            <span v-if="r.assigneeName" class="muted">For {{ r.assigneeName }}</span>
            <span v-if="r.host" class="muted">
              · <RouterLink :to="{ name: 'host', params: { id: r.host.id } }">{{ r.host.name }}</RouterLink></span
            >
            <span v-if="r.location" class="muted">
              ·
              <RouterLink :to="{ name: 'location', params: { id: r.location.id } }">{{
                r.location.name
              }}</RouterLink></span
            >
            <span v-if="filledBy.length" class="muted">· by {{ filledBy.join(', ') }}</span>
          </p>
        </header>

        <RunHandover :run-id="runId" />

        <Message v-if="r.revisionNumber < r.currentRevisionNumber" severity="secondary" size="small" class="note">
          This run asks revision {{ r.revisionNumber }}, as it was when it started; the checklist has changed since.
        </Message>
        <Message
          v-if="r.completedAt"
          :severity="r.state === 'DoneWithProblems' || r.late ? 'warn' : 'success'"
          class="note"
          data-test="run-completed"
        >
          {{ stateText(r.state, r.late) }}: completed {{ formatAbsolute(r.completedAt) }} by {{ r.completedByName }}.
          <span v-if="r.handoverNote" class="handover"><strong>Handover:</strong> {{ r.handoverNote }}</span>
          <span v-if="r.note" class="handover"><strong>Note:</strong> {{ r.note }}</span>
        </Message>
        <Message v-if="r.state === 'Cancelled' || r.state === 'Skipped'" severity="secondary" class="note">
          {{ r.state }}<template v-if="r.reason">: {{ r.reason }}</template>
        </Message>
        <Message v-if="r.reopenedAt" severity="secondary" size="small" class="note">
          Reopened {{ formatAbsolute(r.reopenedAt) }} by {{ r.reopenedByName }}: {{ r.reopenReason }}
        </Message>
        <Message v-if="r.state === 'Waiting'" severity="info" class="note"
          >It opens {{ r.opensAt ? formatAbsolute(r.opensAt) : 'later' }}.</Message
        >

        <section v-for="s in r.sections" :key="s.key" class="panel section" :data-test="`run-section-${s.key}`">
          <button
            type="button"
            class="section-head"
            :aria-expanded="!folded[s.key]"
            :aria-controls="`run-section-body-${s.key}`"
            @click="folded[s.key] = !folded[s.key]"
          >
            <i :class="folded[s.key] ? 'pi pi-chevron-right' : 'pi pi-chevron-down'" aria-hidden="true" />
            <span class="section-title">{{ s.title }}</span>
            <span
              class="section-progress"
              :class="{ complete: sectionProgress(s.items).filled === sectionProgress(s.items).total }"
              >{{ sectionProgress(s.items).filled }}/{{ sectionProgress(s.items).total }}</span
            >
          </button>
          <div v-show="!folded[s.key]" :id="`run-section-body-${s.key}`" class="section-body">
            <p v-if="s.help" class="muted section-help">{{ s.help }}</p>
            <ul class="items">
              <RunItem
                v-for="i in s.items"
                :key="i.key"
                :item="i"
                :can-fill="canFill"
                :saving="!!saving[i.key]"
                :can-read-pages="canReadPages"
                @change="(req) => change(i.key, req)"
                @photo="(file) => photo(i.key, file)"
                @remove-photo="removeFile"
                @help-page="(n) => (helpNumber = n)"
              />
            </ul>
          </div>
        </section>

        <section v-if="canFill || runFiles.length" class="panel files" aria-labelledby="run-files-title">
          <div id="run-files-title" class="panel-header">Photos and files</div>
          <div class="panel-body">
            <ul v-if="runFiles.length" class="file-list">
              <li v-for="f in runFiles" :key="f.file.id">
                <a :href="f.file.url" target="_blank" rel="noopener">
                  <img
                    v-if="f.file.kind === 'Image'"
                    :src="f.file.url"
                    :alt="f.file.name"
                    class="thumb"
                    loading="lazy"
                  />
                  <span v-else><i class="pi pi-paperclip" aria-hidden="true" /> {{ f.file.name }}</span>
                </a>
                <span class="muted small">{{ f.addedByName }}</span>
                <Button
                  v-if="canFill"
                  icon="pi pi-times"
                  text
                  size="small"
                  severity="secondary"
                  :aria-label="`Remove ${f.file.name}`"
                  @click="removeFile(f.file.id)"
                />
              </li>
            </ul>
            <label v-if="canFill" class="p-button p-button-sm p-button-secondary p-button-outlined add-file">
              <i class="pi pi-paperclip" aria-hidden="true" />
              <span>Add a photo or file</span>
              <input type="file" class="sr-only" data-test="run-file" @change="pickFile" />
            </label>
          </div>
        </section>

        <div class="bar" data-test="run-bar">
          <div class="bar-progress">
            <span class="bar-text" data-test="run-progress">{{ progressText(r.progress) }}</span>
            <span
              class="track"
              role="progressbar"
              :aria-valuenow="progressShare(r.progress)"
              aria-valuemin="0"
              aria-valuemax="100"
              aria-label="Progress"
            >
              <span class="fill" :style="{ width: `${progressShare(r.progress)}%` }" />
            </span>
            <span v-if="r.progress.problems" class="warn small">{{ r.progress.problems }} ⚠</span>
          </div>
          <Button
            v-if="canFill"
            label="Complete…"
            icon="pi pi-check"
            class="complete"
            data-test="run-complete"
            @click="completing = true"
          />
          <Button
            v-else-if="r.may.reopen"
            label="Reopen…"
            icon="pi pi-replay"
            severity="secondary"
            class="complete"
            data-test="run-reopen"
            @click="askReason('reopen')"
          />
        </div>
      </div>

      <ChecklistPrint :name="r.checklist.name" :revision="r.revisionNumber" :sections="r.sections" :run="r" />
      <CompleteRunDialog v-model:visible="completing" :run="r" @completed="completed" @go="go" />
      <Dialog
        :visible="reasonFor !== null"
        :header="reasonFor === 'cancel' ? 'Cancel the run' : 'Reopen the run'"
        modal
        :style="{ width: '28rem' }"
        :breakpoints="{ '640px': '95vw' }"
        @update:visible="(v) => !v && (reasonFor = null)"
      >
        <form id="run-reason" class="form" @submit.prevent="submitReason">
          <p class="muted">
            {{
              reasonFor === 'cancel'
                ? 'A run when needed, given up. Its ticks stay.'
                : 'For a mistaken tick, not for a second fill-out. The audit log records it.'
            }}
          </p>
          <div class="field">
            <label for="run-reason-text">Why</label>
            <InputText id="run-reason-text" v-model="reason" maxlength="500" autofocus fluid data-test="run-reason" />
          </div>
        </form>
        <template #footer>
          <Button label="Back" severity="secondary" text @click="reasonFor = null" />
          <Button
            type="submit"
            form="run-reason"
            :label="reasonFor === 'cancel' ? 'Cancel run' : 'Reopen'"
            :severity="reasonFor === 'cancel' ? 'danger' : undefined"
            :disabled="!reason.trim()"
            data-test="run-reason-submit"
          />
        </template>
      </Dialog>
      <Drawer
        v-model:visible="helpOpen"
        position="right"
        :header="helpPage.data.value?.title ?? 'Help'"
        class="help-drawer"
      >
        <ProgressSpinner v-if="helpPage.isLoading.value" style="width: 24px; height: 24px" />
        <ErrorState v-else-if="helpPage.isError.value" :error="helpPage.error.value" what="the page" />
        <template v-else-if="helpPage.data.value">
          <MarkdownView :source="helpPage.data.value.content" :files="helpPage.data.value.files" />
          <RouterLink :to="{ name: 'kb-page', params: { number: helpPage.data.value.number } }" class="open-page"
            >Open the page ›</RouterLink
          >
        </template>
      </Drawer>
    </template>
  </div>
</template>

<style scoped>
.run-page {
  max-width: 52rem;
  overflow-wrap: anywhere;
}

.run-header {
  margin-bottom: var(--pnmt-space-3);
}

.crumbs {
  font-size: 0.857rem;
}

.title-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--pnmt-space-2);
}

h1 {
  margin: var(--pnmt-space-1) 0 0;
  font-size: 1.4rem;
}

.menu-button {
  flex: none;
  width: 2.75rem;
  height: 2.75rem;
}

.subtitle {
  margin: var(--pnmt-space-1) 0;
}

.facts {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
  margin: 0;
  font-size: 0.929rem;
}

.note {
  margin-bottom: var(--pnmt-space-3);
}

.handover {
  display: block;
  margin-top: var(--pnmt-space-1);
  white-space: pre-wrap;
}

.section {
  margin-bottom: var(--pnmt-space-3);
}

.section-head {
  width: 100%;
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-height: 3rem;
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  background: none;
  border: 0;
  font: inherit;
  color: inherit;
  text-align: left;
  cursor: pointer;
}

.section-title {
  flex: 1;
  font-weight: 600;
}

.section-progress {
  font-variant-numeric: tabular-nums;
  color: var(--pnmt-muted);
}

.section-progress.complete {
  color: var(--pnmt-ok);
}

.section-body {
  padding: 0 var(--pnmt-space-3) var(--pnmt-space-2);
}

.section-help {
  margin: 0;
  white-space: pre-wrap;
}

.items {
  margin: 0;
  padding: 0;
}

.file-list {
  list-style: none;
  margin: 0 0 var(--pnmt-space-2);
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-3);
}

.file-list li {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.thumb {
  display: block;
  width: 4.5rem;
  height: 4.5rem;
  object-fit: cover;
  border-radius: 6px;
  border: 1px solid var(--pnmt-border);
}

.add-file {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-height: 2.75rem;
  cursor: pointer;
}

/* The sticky bar (§13): the progress and Complete… in reach on a phone. */
.bar {
  position: sticky;
  bottom: 0;
  z-index: 2;
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-3);
  margin: var(--pnmt-space-3) calc(-1 * var(--pnmt-space-2)) 0;
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  background: var(--pnmt-panel);
  border: 1px solid var(--pnmt-border);
  border-radius: 8px 8px 0 0;
  box-shadow: 0 -2px 8px rgb(0 0 0 / 8%);
}

.bar-progress {
  flex: 1;
  min-width: 0;
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.bar-text {
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.track {
  flex: 1;
  min-width: 3rem;
  height: 0.5rem;
  border-radius: 999px;
  background: var(--pnmt-border);
  overflow: hidden;
}

.fill {
  display: block;
  height: 100%;
  background: var(--pnmt-ok);
  transition: width 0.2s;
}

.complete {
  flex: none;
  min-height: 2.75rem;
}

.warn {
  color: var(--pnmt-warn);
}

.small {
  font-size: 0.857rem;
}

.open-page {
  display: inline-block;
  margin-top: var(--pnmt-space-3);
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6, 2rem);
}
</style>
