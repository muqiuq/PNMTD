<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { checklistKeys, checklistsApi, type ChecklistLinkedItem, type LinkedQuery } from '@/api/checklists'
import ColourDot from '@/components/ColourDot.vue'
import { useNotify } from '@/composables/useNotify'
import { useSession } from '@/stores/session'
import { hasTaskList, stateSeverity, stateText } from './checklists'
import ImportDialog from './ImportDialog.vue'

/**
 * The checklists of a KB page, a host, a location or a responsibility (docs/checklists-plan.md §4.4): those that link it and, on a
 * page, those whose items use it as their help page; on a responsibility's, the assignments that go to it too (§6.1), with their
 * schedule. *Start* runs one from here, remembering the host or location (§5.1); on a page with a task list, *Import from this page*
 * (§4.3). Read with Checklists: View or the object's own right; nothing shows without any.
 */
const props = defineProps<{
  pageId?: string
  hostId?: string
  locationId?: string
  responsibilityId?: string
  /** The page's title and Markdown, for the import: offered only for a page with a task list. */
  pageTitle?: string
  pageContent?: string
}>()
const router = useRouter()
const queryClient = useQueryClient()
const notify = useNotify()
const session = useSession()

const query = computed<LinkedQuery>(() =>
  props.pageId
    ? { page: props.pageId }
    : props.hostId
      ? { host: props.hostId }
      : props.locationId
        ? { location: props.locationId }
        : { responsibility: props.responsibilityId },
)
const linked = useQuery({
  queryKey: computed(() => checklistKeys.linked(query.value)),
  queryFn: () => checklistsApi.linked(query.value),
  staleTime: 60_000,
  retry: false,
})
const items = computed(() => linked.data.value?.items ?? [])
const assignments = computed(() => linked.data.value?.assignments ?? [])
const importable = computed(() => hasTaskList(props.pageContent ?? ''))
const canImport = computed(() => !!props.pageId && importable.value && !!linked.data.value?.canImport)
const canOpen = computed(() => session.can('Checklists', 'View'))
const importing = ref(false)
const starting = ref<string | null>(null)

async function start(c: ChecklistLinkedItem) {
  starting.value = c.id
  try {
    const run = await checklistsApi.start(c.id, { hostId: props.hostId ?? null, locationId: props.locationId ?? null })
    await queryClient.invalidateQueries({ queryKey: checklistKeys.all })
    await router.push({ name: 'checklist-run', params: { runId: run.id } })
  } catch (e) {
    notify.error(e, `${c.name} not started`)
  } finally {
    starting.value = null
  }
}
</script>

<template>
  <section
    v-if="items.length || assignments.length || canImport"
    class="panel no-print"
    aria-labelledby="checklists-panel-title"
    data-test="checklists-panel"
  >
    <div id="checklists-panel-title" class="panel-header">
      <i class="pi pi-check-square muted" aria-hidden="true" />
      Checklists
    </div>
    <ul v-if="items.length" class="panel-body list">
      <li v-for="c in items" :key="c.id">
        <div class="head">
          <span class="name">
            <ColourDot :colour="c.color" />
            <RouterLink v-if="canOpen" :to="{ name: 'checklist', params: { id: c.id } }" class="strong">{{
              c.name
            }}</RouterLink>
            <span v-else class="strong">{{ c.name }}</span>
          </span>
          <span v-if="c.summary" class="muted detail">{{ c.summary }}</span>
          <span v-if="c.helpPage && !c.linked" class="muted detail">Uses this page as an item’s help</span>
          <span v-if="c.lastRun" class="detail">
            <Tag
              :value="stateText(c.lastRun.state, c.lastRun.late)"
              :severity="stateSeverity(c.lastRun.state, c.lastRun.late)"
            />
          </span>
        </div>
        <Button
          v-if="linked.data.value?.canStart"
          label="Start"
          icon="pi pi-play"
          size="small"
          severity="secondary"
          :loading="starting === c.id"
          :aria-label="`Start ${c.name}`"
          data-test="start-checklist"
          @click="start(c)"
        />
      </li>
    </ul>
    <div v-if="assignments.length" class="panel-body assignments" data-test="checklists-panel-assignments">
      <div class="muted small">Assigned to this responsibility</div>
      <ul class="list">
        <li v-for="a in assignments" :key="a.id">
          <div class="head">
            <span class="name">
              <ColourDot :colour="a.color" />
              <RouterLink v-if="canOpen" :to="{ name: 'checklist', params: { id: a.checklistId } }" class="strong"
                >{{ a.checklistName }} · {{ a.name }}</RouterLink
              >
              <span v-else class="strong">{{ a.checklistName }} · {{ a.name }}</span>
            </span>
            <span class="muted detail">{{ a.scheduleText }}<template v-if="!a.enabled"> · off</template></span>
          </div>
        </li>
      </ul>
    </div>
    <div v-if="canImport" class="panel-body import">
      <Button
        label="Import from this page"
        icon="pi pi-file-import"
        size="small"
        text
        data-test="import-from-page"
        @click="importing = true"
      />
    </div>
    <ImportDialog
      v-if="canImport && pageId"
      v-model:visible="importing"
      :preset="{ id: pageId, title: pageTitle ?? 'This page' }"
    />
  </section>
</template>

<style scoped>
.panel-header {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.list {
  list-style: none;
  margin: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.list li {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--pnmt-space-2);
}

.head {
  display: flex;
  flex-direction: column;
  gap: 0.15rem;
  min-width: 0;
}

.name {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.detail {
  font-size: 0.857rem;
  overflow-wrap: anywhere;
}

.import {
  padding-top: 0;
}

.assignments {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.list + .assignments {
  padding-top: 0;
}

.small {
  font-size: 0.857rem;
}
</style>
