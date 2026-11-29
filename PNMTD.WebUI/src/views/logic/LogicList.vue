<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { logicApi, logicKeys, type LogicActionKind, type LogicListItem } from '@/api/logic'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import FilterBar from '@/components/FilterBar.vue'
import MoreMenu from '@/components/MoreMenu.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useMedia } from '@/composables/useMedia'
import { useNotify } from '@/composables/useNotify'
import { useSession } from '@/stores/session'
import { actionKinds } from './draft'
import { actionLabels, runStateLabels, runStateSeverity } from './labels'
import { activeFilters, emptyFilter, filterLogics, reordered, targetOptions } from './listFilter'
import { sentence } from './sentence'
import SentenceText from './SentenceText.vue'
import TemplateDialog from './TemplateDialog.vue'
import { useLogicActions } from './useLogicActions'

/**
 * The list (docs/logic-plan.md §8.1): a row per logic in the task's order, with its switch, its name, the sentence of what it does,
 * how many sensors it is open for now, its last run, its runs in 24 h, and a badge per problem. Dragged to reorder (the whole order is
 * saved), filtered by on or off, a sensor or host it names, an action kind, has problems. New, empty or from a template; Duplicate;
 * Delete after a confirmation.
 */
const router = useRouter()
const session = useSession()
const queryClient = useQueryClient()
const notify = useNotify()
const actions = useLogicActions()
const phone = useMedia('(max-width: 599px)')
const canEdit = computed(() => session.can('Logic', 'Edit'))

const list = useQuery({ queryKey: logicKeys.list, queryFn: logicApi.list, refetchInterval: 30_000 })
const items = computed(() => list.data.value ?? [])
const filter = ref(emptyFilter())
const filtering = computed(() => activeFilters(filter.value) > 0 || !!filter.value.search.trim())
/** While a new order is saved: the rows in that order. */
const pending = ref<string[] | null>(null)
const ordered = computed(() => {
  if (!pending.value) return items.value
  const byId = new Map(items.value.map((l) => [l.id, l]))
  return pending.value.map((id) => byId.get(id)).filter((l): l is LogicListItem => !!l)
})
const rows = computed(() => filterLogics(ordered.value, filter.value))
const canReorder = computed(() => canEdit.value && !filtering.value && items.value.length > 1)

const enabledOptions = [
  { value: 'all', label: 'All' },
  { value: 'on', label: 'On' },
  { value: 'off', label: 'Off' },
]
const targets = computed(() => targetOptions(items.value))
const kinds = actionKinds.map((k: LogicActionKind) => ({ value: k, label: actionLabels[k] }))
const said = (l: LogicListItem) => sentence(l.definition, l.mode, { names: l.names })
const templates = ref(false)

async function saveOrder(ids: string[]) {
  pending.value = ids
  try {
    await logicApi.order(ids)
    await queryClient.invalidateQueries({ queryKey: logicKeys.list })
  } catch (e) {
    notify.error(e, 'Order not saved')
  } finally {
    pending.value = null
  }
}
const reorder = (event: { value: LogicListItem[] }) => saveOrder(event.value.map((l) => l.id))
function move(l: LogicListItem, by: -1 | 1) {
  const ids = ordered.value.map((x) => x.id)
  const at = ids.indexOf(l.id)
  void saveOrder(reordered(ids, at, at + by))
}
const open = (l: LogicListItem) => router.push({ name: 'logic-edit', params: { id: l.id } })
const menu = (l: LogicListItem) => [
  { label: 'Open', icon: 'pi pi-pencil', command: () => open(l) },
  {
    label: 'Runs',
    icon: 'pi pi-list',
    command: () => router.push({ name: 'logic-edit', params: { id: l.id, tab: 'runs' } }),
  },
  ...(canEdit.value
    ? [
        { label: 'Duplicate', icon: 'pi pi-clone', command: () => actions.duplicate(l) },
        ...(canReorder.value
          ? [
              {
                label: 'Move up',
                icon: 'pi pi-arrow-up',
                disabled: ordered.value[0]?.id === l.id,
                command: () => move(l, -1),
              },
              {
                label: 'Move down',
                icon: 'pi pi-arrow-down',
                disabled: ordered.value[ordered.value.length - 1]?.id === l.id,
                command: () => move(l, 1),
              },
            ]
          : []),
        { separator: true },
        { label: 'Delete…', icon: 'pi pi-trash', command: () => actions.remove(l) },
      ]
    : []),
]
const missing = (l: LogicListItem) => l.names.filter((n) => !n.exists)
</script>

<template>
  <ErrorState
    v-if="list.isError.value && !list.data.value"
    :error="list.error.value"
    what="logics"
    @retry="list.refetch()"
  />
  <div v-else class="logic-list" data-test="logic-list">
    <FilterBar v-model:search="filter.search" placeholder="Name, description…" :active="activeFilters(filter)">
      <SelectButton
        v-model="filter.enabled"
        :options="enabledOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
        aria-label="On or off"
      />
      <Select
        v-model="filter.target"
        :options="targets"
        option-label="label"
        option-value="value"
        filter
        show-clear
        placeholder="Any sensor or host"
        size="small"
        aria-label="Sensor or host"
        data-test="filter-target"
      />
      <Select
        v-model="filter.action"
        :options="kinds"
        option-label="label"
        option-value="value"
        show-clear
        placeholder="Any action"
        size="small"
        aria-label="Action"
        data-test="filter-action"
      />
      <label class="check">
        <Checkbox v-model="filter.problems" binary input-id="logic-problems" />
        <span>Has problems</span>
      </label>
      <template #end>
        <Button
          v-if="canEdit"
          label="From a template"
          icon="pi pi-clone"
          size="small"
          severity="secondary"
          data-test="logic-from-template"
          @click="templates = true"
        />
        <Button
          v-if="canEdit"
          as="router-link"
          :to="{ name: 'logic-new' }"
          label="New"
          icon="pi pi-plus"
          size="small"
          data-test="logic-new"
        />
      </template>
    </FilterBar>
    <p v-if="canEdit && filtering && items.length > 1" class="muted small">Clear the filters to reorder.</p>

    <EmptyState
      v-if="list.data.value && !items.length"
      icon="pi pi-bolt"
      title="No logic yet."
      text="A logic acts on events by itself: a box on a board, a push to the day's responsible, a ticket."
    />
    <EmptyState v-else-if="list.data.value && !rows.length" title="No logic matches." />
    <ul v-else-if="phone" class="mobile panel">
      <li v-for="l in rows" :key="l.id" :class="{ off: !l.enabled }" :data-test="`logic-row-${l.id}`">
        <div class="mobile-head">
          <RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }" class="strong">{{ l.name }}</RouterLink>
          <ToggleSwitch
            :model-value="l.enabled"
            :disabled="!canEdit"
            :aria-label="`${l.name}: on`"
            @update:model-value="(v: boolean) => actions.setEnabled(l, v)"
          />
          <MoreMenu :items="menu(l)" :label="`More actions for ${l.name}`" />
        </div>
        <div class="small"><SentenceText :segments="said(l)" /></div>
        <div class="muted small">
          <template v-if="l.openNow">{{ l.openNow }} open · </template>{{ l.runs24h }} runs in 24 h
          <template v-if="l.lastRun"> · last {{ runStateLabels[l.lastRun.state] }}</template>
        </div>
      </li>
    </ul>
    <DataTable
      v-else-if="list.data.value"
      :value="rows"
      data-key="id"
      size="small"
      class="panel"
      :row-class="(l: LogicListItem) => (l.enabled ? undefined : 'row-muted')"
      @row-reorder="reorder"
    >
      <Column
        v-if="canReorder"
        row-reorder
        style="width: 2.5rem"
        :pt="{ rowReorderIcon: { 'aria-label': 'Drag to reorder' } }"
      />
      <Column header="On" style="width: 4rem">
        <template #body="{ data }">
          <ToggleSwitch
            :model-value="data.enabled"
            :disabled="!canEdit"
            :aria-label="`${data.name}: on`"
            :data-test="`logic-switch-${data.id}`"
            @update:model-value="(v: boolean) => actions.setEnabled(data, v)"
          />
        </template>
      </Column>
      <Column header="Logic">
        <template #body="{ data }">
          <div class="name-cell">
            <RouterLink :to="{ name: 'logic-edit', params: { id: data.id } }" class="strong">{{
              data.name
            }}</RouterLink>
            <Tag
              v-for="p in data.problems"
              :key="p"
              :value="p"
              severity="warn"
              icon="pi pi-exclamation-triangle"
              class="badge"
            />
            <Tag
              v-if="missing(data).length && !data.problems.length"
              :value="`Gone: ${missing(data)
                .map((n: { name: string }) => n.name)
                .join(', ')}`"
              severity="warn"
              icon="pi pi-exclamation-triangle"
              class="badge"
            />
          </div>
          <div class="said"><SentenceText :segments="said(data)" /></div>
          <div v-if="data.description" class="muted small ellipsis">{{ data.description }}</div>
        </template>
      </Column>
      <Column header="Open now" style="width: 6rem">
        <template #body="{ data }">
          <span :class="{ muted: !data.openNow }">{{ data.openNow || '–' }}</span>
        </template>
      </Column>
      <Column header="Last run" style="width: 10rem">
        <template #body="{ data }">
          <template v-if="data.lastRun">
            <Tag
              :value="runStateLabels[data.lastRun.state as keyof typeof runStateLabels]"
              :severity="runStateSeverity(data.lastRun.state)"
            />
            <div class="muted small"><RelativeTime :value="data.lastRun.at" /></div>
          </template>
          <span v-else class="muted">Never</span>
        </template>
      </Column>
      <Column header="24 h" style="width: 4rem">
        <template #body="{ data }">
          <RouterLink v-if="data.runs24h" :to="{ name: 'logic-edit', params: { id: data.id, tab: 'runs' } }">{{
            data.runs24h
          }}</RouterLink>
          <span v-else class="muted">0</span>
        </template>
      </Column>
      <Column header="" style="width: 3rem">
        <template #body="{ data }">
          <MoreMenu :items="menu(data)" :label="`More actions for ${data.name}`" />
        </template>
      </Column>
    </DataTable>
    <TemplateDialog v-model:visible="templates" />
  </div>
</template>

<style scoped>
.logic-list {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
  margin-top: var(--pnmt-space-3);
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.name-cell {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.badge {
  font-size: 0.75rem;
}

.said {
  margin-top: 2px;
  font-size: 0.9286rem;
  line-height: 1.45;
}

.mobile {
  list-style: none;
  margin: 0;
  padding: 0;
}

.mobile li {
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.mobile li.off {
  opacity: 0.65;
}

.mobile-head {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.mobile-head .strong {
  flex: 1 1 auto;
}

.strong {
  font-weight: 600;
}

.small {
  font-size: 0.857rem;
}
</style>
