<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Column from 'primevue/column'
import InputText from 'primevue/inputtext'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import { logicApi, logicKeys, type LogicRunItem, type LogicRunState, type LogicRunsFilters } from '@/api/logic'
import type { S } from '@/api/resources'
import CodeTag from '@/components/CodeTag.vue'
import FilterBar from '@/components/FilterBar.vue'
import ListTable from '@/components/ListTable.vue'
import { useStatusCodes } from '@/composables/useLookups'
import { useServerTable } from '@/composables/useServerTable'
import { formatAbsolute, formatTime } from '@/format'
import { useSession } from '@/stores/session'
import EndRunDialog from './EndRunDialog.vue'
import { isOpen, runStateLabels, runStates, runStateSeverity } from './labels'
import RunSteps from './RunSteps.vue'
import SensorPicker from './SensorPicker.vue'

/**
 * The runs (docs/logic-plan.md §7.2, §8.4), every logic's or one's, newest first: time, logic, sensor, code, state, and a line per
 * step; a run in a chain says after which logics, a loop or too deep names the chain. Filtered by logic, sensor, states, time and
 * tests, kept in the URL on the page, and as CSV. A waiting or open run has End now… (Logic: Edit).
 */
const props = withDefaults(defineProps<{ logicId?: string; syncUrl?: boolean }>(), {
  logicId: undefined,
  syncUrl: false,
})
const route = useRoute()
const session = useSession()
const canEdit = computed(() => session.can('Logic', 'Edit'))
const codes = useStatusCodes()
const fromUrl = (k: string) => (props.syncUrl && typeof route.query[k] === 'string' ? (route.query[k] as string) : '')
const statesFromUrl = () => {
  const v = props.syncUrl ? route.query.state : undefined
  const list = typeof v === 'string' ? v.split(',') : []
  return list.filter((s): s is LogicRunState => (runStates as string[]).includes(s))
}

const logic = ref<string | null>(fromUrl('logic') || null)
const sensor = ref<string[]>(fromUrl('sensor') ? [fromUrl('sensor')] : [])
const sensorNames = ref<Record<string, string>>({})
const states = ref<LogicRunState[]>(statesFromUrl())
const from = ref(fromUrl('from'))
const to = ref(fromUrl('to'))
const tests = ref(fromUrl('tests') === 'true')

const filters = computed<LogicRunsFilters>(() => ({
  logicId: props.logicId ?? logic.value ?? undefined,
  sensorId: sensor.value[0],
  states: states.value.length ? states.value : undefined,
  from: from.value || undefined,
  to: to.value ? `${to.value}T23:59:59` : undefined,
  tests: tests.value || undefined,
}))
const table = useServerTable<LogicRunItem>({
  key: [...logicKeys.runs, props.logicId ?? 'all'],
  fetch: (q) => logicApi.runs({ ...q, ...filters.value }),
  pageSize: 50,
  filters: computed(() => ({ ...filters.value })),
  syncUrl: props.syncUrl,
  urlQuery: computed(() => ({
    logic: props.logicId ? undefined : (logic.value ?? undefined),
    sensor: sensor.value[0],
    state: states.value.length ? states.value.join(',') : undefined,
    from: from.value || undefined,
    to: to.value || undefined,
    tests: tests.value ? 'true' : undefined,
  })),
})

const logics = useQuery({
  queryKey: logicKeys.list,
  queryFn: logicApi.list,
  enabled: computed(() => !props.logicId),
  staleTime: 30_000,
})
const logicOptions = computed(() => (logics.data.value ?? []).map((l) => ({ value: l.id, label: l.name })))
const stateOptions = runStates.map((s) => ({ value: s, label: runStateLabels[s] }))
const active = computed(
  () =>
    [
      logic.value && !props.logicId,
      sensor.value.length,
      states.value.length,
      from.value || to.value,
      tests.value,
    ].filter(Boolean).length,
)
const csv = computed(() => logicApi.runsCsvUrl({ ...filters.value, search: table.search.value.trim() || undefined }))
const picked = (s: S['SearchSensor']) =>
  (sensorNames.value = { ...sensorNames.value, [s.id]: `${s.hostName} / ${s.name}` })
const sensorLabel = (id: string) =>
  sensorNames.value[id] ?? table.items.value.find((r) => r.sensorId === id)?.sensorName ?? 'This sensor'

/** The logics before this one in its chain (itself last, §7.4). */
const before = (r: LogicRunItem) => r.chain.slice(0, -1)
const namesChain = (r: LogicRunItem) => r.state === 'Loop' || r.state === 'TooDeep'

const ending = ref<LogicRunItem | null>(null)
const endOpen = ref(false)
function endNow(r: LogicRunItem) {
  ending.value = r
  endOpen.value = true
}
</script>

<template>
  <div class="runs" data-test="logic-runs">
    <FilterBar v-model:search="table.search.value" placeholder="Logic, sensor, message…" :active="active">
      <Select
        v-if="!logicId"
        v-model="logic"
        :options="logicOptions"
        option-label="label"
        option-value="value"
        filter
        show-clear
        placeholder="All logics"
        size="small"
        aria-label="Logic"
      />
      <div class="sensor">
        <SensorPicker
          v-model="sensor"
          single
          label="Sensor"
          placeholder="Any sensor"
          :label-of="sensorLabel"
          @picked="picked"
        />
      </div>
      <MultiSelect
        v-model="states"
        :options="stateOptions"
        option-label="label"
        option-value="value"
        placeholder="Every state"
        size="small"
        aria-label="States"
        data-test="runs-states"
      />
      <InputText v-model="from" type="date" size="small" aria-label="From" class="day" />
      <InputText v-model="to" type="date" size="small" aria-label="To" class="day" />
      <label class="check">
        <Checkbox v-model="tests" binary input-id="logic-runs-tests" />
        <span>Tests</span>
      </label>
      <template #end>
        <Button as="a" :href="csv" download label="CSV" icon="pi pi-download" size="small" severity="secondary" text />
      </template>
    </FilterBar>
    <ListTable :table="table" what="runs" empty-text="No runs match.">
      <Column header="Time" style="width: 10rem">
        <template #body="{ data }">
          <span :title="formatAbsolute(data.startedAt)">{{ formatAbsolute(data.startedAt) }}</span>
          <Tag v-if="data.test" value="test" severity="secondary" class="test" />
        </template>
      </Column>
      <Column v-if="!logicId" header="Logic">
        <template #body="{ data }">
          <RouterLink :to="{ name: 'logic-edit', params: { id: data.logicId, tab: 'runs' } }">{{
            data.logicName
          }}</RouterLink>
        </template>
      </Column>
      <Column header="Sensor">
        <template #body="{ data }">
          <RouterLink :to="{ name: 'sensor', params: { id: data.sensorId } }"
            >{{ data.hostName }} / {{ data.sensorName }}</RouterLink
          >
        </template>
      </Column>
      <Column header="Code" style="width: 11rem">
        <template #body="{ data }">
          <CodeTag :code="data.eventCode" :name="codes.nameOf(data.eventCode)" />
          <div v-if="data.eventMessage" class="muted ellipsis message" :title="data.eventMessage">
            {{ data.eventMessage }}
          </div>
        </template>
      </Column>
      <Column header="State" style="width: 12rem">
        <template #body="{ data }">
          <Tag :value="runStateLabels[data.state as LogicRunState]" :severity="runStateSeverity(data.state)" />
          <div v-if="data.detail" class="muted small">{{ data.detail }}</div>
          <div v-if="data.matches" class="muted small">{{ data.matches }} more</div>
          <div v-if="data.state === 'Waiting' && data.dueAt" class="muted small">due {{ formatTime(data.dueAt) }}</div>
          <div v-if="data.endedAt" class="muted small">ended {{ formatTime(data.endedAt) }}</div>
          <div v-if="data.escalationStep" class="muted small">escalation {{ data.escalationStep }}</div>
        </template>
      </Column>
      <Column header="Steps">
        <template #body="{ data }">
          <p v-if="namesChain(data)" class="chain small">
            Chain:
            <template v-for="(l, i) in data.chain" :key="i"
              >{{ i ? ' → ' : ''
              }}<RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }">{{ l.name }}</RouterLink></template
            >
          </p>
          <p v-else-if="before(data).length" class="chain small">
            After
            <template v-for="(l, i) in before(data)" :key="l.id"
              >{{ i ? ' → ' : ''
              }}<RouterLink :to="{ name: 'logic-edit', params: { id: l.id, tab: 'runs' } }">{{
                l.name
              }}</RouterLink></template
            >
          </p>
          <RunSteps :steps="data.steps" :end-steps="data.endSteps" />
        </template>
      </Column>
      <Column v-if="canEdit" header="" style="width: 7rem">
        <template #body="{ data }">
          <Button
            v-if="isOpen(data.state)"
            label="End now…"
            size="small"
            severity="secondary"
            :data-test="`end-run-${data.id}`"
            @click="endNow(data)"
          />
        </template>
      </Column>
      <template #mobile="{ item }">
        <div class="mobile-head">
          <span class="strong">{{ logicId ? `${item.hostName} / ${item.sensorName}` : item.logicName }}</span>
          <Tag :value="runStateLabels[item.state as LogicRunState]" :severity="runStateSeverity(item.state)" />
        </div>
        <div class="muted small">
          {{ formatAbsolute(item.startedAt) }} · {{ item.eventCode
          }}<template v-if="!logicId"> · {{ item.hostName }} / {{ item.sensorName }}</template>
        </div>
        <RunSteps :steps="item.steps" :end-steps="item.endSteps" />
        <Button
          v-if="canEdit && isOpen(item.state)"
          label="End now…"
          size="small"
          severity="secondary"
          @click.stop="endNow(item)"
        />
      </template>
    </ListTable>
    <EndRunDialog v-model:visible="endOpen" :run="ending" />
  </div>
</template>

<style scoped>
.runs {
  margin-top: var(--pnmt-space-3);
}

.sensor {
  min-width: 14rem;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.day {
  width: 9.5rem;
}

.test {
  margin-left: 4px;
}

.message {
  max-width: 11rem;
  font-size: 0.857rem;
}

.chain {
  margin: 0 0 2px;
}

.mobile-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}
</style>
