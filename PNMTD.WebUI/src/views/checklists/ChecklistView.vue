<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Menu from 'primevue/menu'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { checklistKeys, checklistsApi } from '@/api/checklists'
import ColourDot from '@/components/ColourDot.vue'
import ErrorState from '@/components/ErrorState.vue'
import MarkdownView from '@/components/markdown/MarkdownView.vue'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useActions } from '@/composables/useActions'
import { formatAbsolute } from '@/format'
import { useSession } from '@/stores/session'
import ChecklistAssignments from './ChecklistAssignments.vue'
import ChecklistHistory from './ChecklistHistory.vue'
import ChecklistLinks from './ChecklistLinks.vue'
import ChecklistPreview from './ChecklistPreview.vue'
import ChecklistPrint from './ChecklistPrint.vue'
import ChecklistCalendar from './insights/ChecklistCalendar.vue'
import ItemHistoryList from './insights/ItemHistoryList.vue'
import RunsTable from './RunsTable.vue'
import { stateSeverity, stateText } from './checklists'

/**
 * A checklist's page (docs/checklists-plan.md §8.2). Overview: its sections and items read only, the description, its links and
 * assignments, and Start, Edit, Duplicate, Print. Runs: the calendar of its occurrences, its runs as the Runs tab lists them, and each
 * item's history. History: its revisions and the audit log. With View only, the same without the buttons; Manage archives and deletes
 * (§10.1).
 */
const props = defineProps<{ id: string }>()
const route = useRoute()
const router = useRouter()
const session = useSession()
const { run, done, ask, busy } = useActions()
const canRun = computed(() => session.can('Checklists', 'Run'))
const edit = computed(() => session.can('Checklists', 'Edit'))
const manage = computed(() => session.can('Checklists', 'Manage'))

const query = useQuery({
  queryKey: computed(() => checklistKeys.one(props.id)),
  queryFn: () => checklistsApi.get(props.id),
})
const c = computed(() => query.data.value)

const tabItem = (key: string, label: string) => ({
  key,
  label,
  to: { name: 'checklist', params: { id: props.id }, query: key === 'overview' ? {} : { tab: key } },
})
const tabs = [tabItem('overview', 'Overview'), tabItem('runs', 'Runs'), tabItem('history', 'History')]
const tab = computed(() => (route.query.tab === 'runs' || route.query.tab === 'history' ? route.query.tab : 'overview'))

async function start() {
  const value = c.value!
  const started = await run(() => checklistsApi.start(value.id), {
    failure: `${value.name} not started`,
    invalidate: [checklistKeys.all],
  })
  if (started) await router.push({ name: 'checklist-run', params: { runId: started.id } })
}
async function duplicate() {
  const value = c.value!
  const copy = await run(() => checklistsApi.duplicate(value.id), {
    success: `${value.name} duplicated`,
    failure: 'Not duplicated',
    invalidate: [checklistKeys.all],
  })
  if (copy) await router.push({ name: 'checklist', params: { id: copy.id } })
}
async function archive(archived: boolean) {
  const value = c.value!
  if (
    archived &&
    !(await ask(
      `Archive ${value.name}?`,
      'It can no longer be started and its assignments stop. Its runs stay.',
      'Archive',
    ))
  )
    return
  await run(() => checklistsApi.archive(value.id, archived), {
    success: archived ? `${value.name} archived` : `${value.name} restored`,
    failure: archived ? 'Not archived' : 'Not restored',
    invalidate: [checklistKeys.all],
  })
}
async function remove() {
  const value = c.value!
  if (
    !(await ask(
      `Delete ${value.name}?`,
      'With its revisions, links and assignments. The audit log keeps what it was.',
      'Delete checklist',
    ))
  )
    return
  if (
    await done(() => checklistsApi.remove(value.id), {
      success: `${value.name} deleted`,
      invalidate: [checklistKeys.all],
    })
  )
    await router.push({ name: 'checklists', params: { tab: 'checklists' } })
}
const print = () => window.print()

const more = ref<InstanceType<typeof Menu> | null>(null)
const menu = computed(() => [
  ...(manage.value && c.value
    ? [
        c.value.archivedAt
          ? { label: 'Restore', icon: 'pi pi-replay', command: () => archive(false) }
          : { label: 'Archive…', icon: 'pi pi-inbox', command: () => archive(true) },
        ...(c.value.runs === 0 ? [{ label: 'Delete…', icon: 'pi pi-trash', command: remove }] : []),
      ]
    : []),
])
const itemCount = computed(() => c.value?.sections.reduce((n, s) => n + s.items.length, 0) ?? 0)
</script>

<template>
  <div class="page">
    <ErrorState v-if="query.isError.value" :error="query.error.value" what="the checklist" @retry="query.refetch()" />
    <div v-else-if="!c" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <div class="checklist-screen">
        <PageHeader
          :title="c.name"
          :crumbs="[
            { label: 'Operations' },
            { label: 'Checklists', to: { name: 'checklists', params: { tab: 'checklists' } } },
          ]"
        >
          <template #status>
            <ColourDot v-if="c.color" :colour="c.color" size="0.9rem" />
            <Tag v-if="c.archivedAt" value="Archived" severity="secondary" />
          </template>
          <template #actions>
            <Button
              v-if="canRun && !c.archivedAt && itemCount"
              label="Start"
              icon="pi pi-play"
              size="small"
              :loading="busy"
              data-test="start-run"
              @click="start"
            />
            <Button
              v-if="edit"
              as="router-link"
              :to="{ name: 'checklist-edit', params: { id } }"
              label="Edit"
              icon="pi pi-pencil"
              size="small"
              severity="secondary"
              data-test="edit-checklist"
            />
            <Button
              v-if="edit"
              label="Duplicate"
              icon="pi pi-clone"
              size="small"
              severity="secondary"
              text
              data-test="duplicate-checklist"
              @click="duplicate"
            />
            <Button
              label="Print"
              icon="pi pi-print"
              size="small"
              severity="secondary"
              text
              data-test="print-checklist"
              @click="print"
            />
            <Button
              v-if="menu.length"
              icon="pi pi-ellipsis-v"
              size="small"
              severity="secondary"
              text
              aria-label="More"
              aria-haspopup="true"
              data-test="checklist-more"
              @click="(e) => more?.toggle(e)"
            />
            <Menu ref="more" :model="menu" popup />
          </template>
        </PageHeader>
        <p v-if="c.summary" class="summary">{{ c.summary }}</p>
        <TabNav :items="tabs" :active="tab" label="Checklist" />

        <div v-if="tab === 'overview'" class="columns">
          <div class="main">
            <section class="panel" aria-labelledby="items-title">
              <div class="panel-header with-action">
                <span id="items-title">{{ c.sections.length }} sections, {{ itemCount }} items</span>
                <span class="muted small">Revision {{ c.revisionNumber }}</span>
              </div>
              <div class="panel-body">
                <ChecklistPreview :sections="c.sections" />
              </div>
            </section>
            <section v-if="c.description.trim()" class="panel" aria-labelledby="description-title">
              <div id="description-title" class="panel-header">Description</div>
              <div class="panel-body"><MarkdownView :source="c.description" /></div>
            </section>
          </div>
          <div class="side">
            <section class="panel" aria-labelledby="details-title">
              <div id="details-title" class="panel-header">Details</div>
              <div class="panel-body">
                <dl class="facts">
                  <dt>Owner</dt>
                  <dd :class="{ muted: !c.owner?.active }">{{ c.owner?.name ?? 'Nobody' }}</dd>
                  <dt>Runs</dt>
                  <dd>
                    <RouterLink :to="{ name: 'checklist', params: { id }, query: { tab: 'runs' } }">{{
                      c.runs
                    }}</RouterLink>
                    <span v-if="c.openRuns" class="muted"> · {{ c.openRuns }} open</span>
                  </dd>
                  <template v-if="c.lastRun">
                    <dt>Last run</dt>
                    <dd>
                      <RouterLink :to="{ name: 'checklist-run', params: { runId: c.lastRun.id } }">
                        <Tag
                          :value="stateText(c.lastRun.state, c.lastRun.late)"
                          :severity="stateSeverity(c.lastRun.state, c.lastRun.late)"
                        />
                      </RouterLink>
                      <span class="muted small"> {{ formatAbsolute(c.lastRun.at) }}</span>
                    </dd>
                  </template>
                  <dt>Changed</dt>
                  <dd class="muted small">
                    {{ formatAbsolute(c.updatedAt)
                    }}<template v-if="c.updatedByName"> by {{ c.updatedByName }}</template>
                  </dd>
                </dl>
              </div>
            </section>
            <ChecklistAssignments :checklist-id="id" :can-edit="edit" />
            <ChecklistLinks :checklist="c" :edit="edit" />
          </div>
        </div>
        <div v-else-if="tab === 'runs'" class="runs-tab">
          <div class="panel">
            <div class="panel-body"><ChecklistCalendar :checklist-id="id" /></div>
          </div>
          <RunsTable :checklist-id="id" sync-url />
          <div class="panel">
            <div class="panel-body"><ItemHistoryList :checklist-id="id" /></div>
          </div>
        </div>
        <ChecklistHistory v-else :id="id" :name="c.name" />
      </div>
      <ChecklistPrint :name="c.name" :summary="c.summary" :revision="c.revisionNumber" :sections="c.sections" />
    </template>
  </div>
</template>

<style scoped>
.summary {
  margin: 0 0 var(--pnmt-space-3);
  font-size: 1.05rem;
}

.columns {
  display: grid;
  grid-template-columns: minmax(0, 2fr) minmax(18rem, 1fr);
  gap: var(--pnmt-space-4);
  align-items: start;
  margin-top: var(--pnmt-space-3);
}

.main,
.side,
.runs-tab {
  display: grid;
  gap: var(--pnmt-space-4);
  min-width: 0;
}

.runs-tab {
  margin-top: var(--pnmt-space-3);
}

.with-action {
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.facts {
  display: grid;
  grid-template-columns: auto 1fr;
  gap: var(--pnmt-space-2) var(--pnmt-space-3);
  margin: 0;
}

.facts dt {
  color: var(--pnmt-muted);
}

.facts dd {
  margin: 0;
}

.small {
  font-size: 0.857rem;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6, 2rem);
}

@media (max-width: 899px) {
  .columns {
    grid-template-columns: 1fr;
  }
}
</style>
