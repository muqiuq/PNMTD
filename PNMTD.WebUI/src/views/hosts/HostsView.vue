<script setup lang="ts">
import Button from 'primevue/button'
import Column from 'primevue/column'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, keys, type HostState, type S } from '@/api/resources'
import FilterBar from '@/components/FilterBar.vue'
import ListTable from '@/components/ListTable.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import UptimeBar from '@/components/UptimeBar.vue'
import { useServerTable } from '@/composables/useServerTable'
import { formatPercent } from '@/format'
import { useSession } from '@/stores/session'
import { importanceOptions, importanceSeverity, type Importance } from '@/views/notifications/importance'
import LocationPicker from '@/views/locations/LocationPicker.vue'
import SetLocationDialog from '@/views/locations/SetLocationDialog.vue'

/**
 * The hosts (§5.6): status, sensors by state, 30 days, the last event; quick filters, search. The location's path, or
 * else the text, muted; a filter by location with its sub-locations, *None* included; *Set location…* for the hosts
 * picked (docs/locations-knowledge-plan.md §3.2).
 */
const session = useSession()
const route = useRoute()
const router = useRouter()

const states = [
  { label: 'All', value: '' },
  { label: 'Failing', value: 'Failing' },
  // docs/fix-run1-plan.md §3.3: hosts with a warning sensor and none failing.
  { label: 'Warning', value: 'Warning' },
  { label: 'No data', value: 'NoData' },
  { label: 'Disabled', value: 'Disabled' },
]
const state = ref<string>(typeof route.query.state === 'string' ? route.query.state : '')
watch(state, (value) => router.replace({ query: { ...route.query, state: value || undefined, page: undefined } }))
const importance = ref<string>(typeof route.query.importance === 'string' ? route.query.importance : '')
watch(importance, (value) =>
  router.replace({ query: { ...route.query, importance: value || undefined, page: undefined } }),
)
const importanceChoices = [{ label: 'Any importance', value: '' }, ...importanceOptions]
// null: any location; 'none': hosts without one.
const location = ref<string | null>(typeof route.query.location === 'string' ? route.query.location : null)
watch(location, (value) => router.replace({ query: { ...route.query, location: value ?? undefined, page: undefined } }))
const filters = computed(() => ({
  state: (state.value || undefined) as HostState | undefined,
  importance: (importance.value || undefined) as Importance | undefined,
  locationId: location.value && location.value !== 'none' ? location.value : undefined,
  noLocation: location.value === 'none' ? true : undefined,
}))
const selected = ref<S['HostListItem'][]>([])
const settingLocation = ref(false)

const table = useServerTable<S['HostListItem']>({
  key: keys.hosts,
  fetch: (q) => api.hosts.list(q),
  defaultSort: 'name',
  filters,
  syncUrl: true,
})
</script>

<template>
  <div class="page">
    <PageHeader title="Hosts">
      <template #status>
        <span class="muted">{{ table.total.value }}</span>
      </template>
      <template #actions>
        <Button
          v-if="session.can('Monitoring', 'Edit') && selected.length"
          :label="`Set location… (${selected.length})`"
          icon="pi pi-map-marker"
          size="small"
          severity="secondary"
          outlined
          @click="settingLocation = true"
        />
        <Button
          v-if="session.can('Monitoring', 'Edit')"
          label="New host"
          icon="pi pi-plus"
          size="small"
          @click="router.push({ name: 'host-new' })"
        />
      </template>
    </PageHeader>
    <FilterBar
      v-model:search="table.search.value"
      placeholder="Search name or location"
      :active="(state ? 1 : 0) + (importance ? 1 : 0) + (location ? 1 : 0)"
    >
      <LocationPicker
        v-model="location"
        none-label="Any location"
        with-unassigned
        size="small"
        aria-label="Location, with its sub-locations"
      />
      <SelectButton
        v-model="state"
        :options="states"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
        aria-label="State"
      />
      <Select
        v-model="importance"
        :options="importanceChoices"
        option-label="label"
        option-value="value"
        size="small"
        aria-label="Importance"
      />
    </FilterBar>
    <ListTable
      v-model:selection="selected"
      :table="table"
      what="hosts"
      :row-class="(h) => (h.enabled ? undefined : 'row-muted')"
    >
      <Column v-if="session.can('Monitoring', 'Edit')" selection-mode="multiple" style="width: 2.5rem" />
      <Column field="state" header="" sortable style="width: 2.5rem">
        <template #body="{ data }"><StatusBadge :status="data.state" icon-only /></template>
      </Column>
      <Column field="name" header="Name" sortable>
        <template #body="{ data }">
          <RouterLink :to="{ name: 'host', params: { id: data.id } }" class="strong">{{ data.name }}</RouterLink>
        </template>
      </Column>
      <Column header="Location">
        <template #body="{ data }">
          <span v-if="data.assignedLocation">{{ data.assignedLocation.path }}</span>
          <span v-else class="muted">{{ data.location }}</span>
        </template>
      </Column>
      <Column header="Importance" style="width: 7rem">
        <template #body="{ data }"
          ><Tag
            v-if="data.importance !== 'Normal'"
            :value="data.importance"
            :severity="importanceSeverity(data.importance)"
        /></template>
      </Column>
      <Column header="Sensors" style="width: 9rem">
        <template #body="{ data }">
          <span
            class="counts"
            :title="`${data.sensors.ok} ok · ${data.sensors.failing} failing · ${data.sensors.warning} warning · ${data.sensors.total} in all`"
          >
            <span class="ok">{{ data.sensors.ok }}</span> /
            <span :class="{ fail: data.sensors.failing }">{{ data.sensors.failing }}</span> /
            <template v-if="data.sensors.warning"
              ><span class="warn">{{ data.sensors.warning }}</span> /
            </template>
            <span>{{ data.sensors.total }}</span>
          </span>
        </template>
      </Column>
      <Column field="uptime" header="30 days" sortable style="width: 16rem">
        <template #body="{ data }">
          <div class="uptime">
            <span class="percent">{{ formatPercent(data.uptime30Days) }}</span>
            <UptimeBar
              :values="data.days.values ?? []"
              :start="data.days.start"
              :height="12"
              :minimum="30"
              class="bar"
            />
          </div>
        </template>
      </Column>
      <Column field="lastevent" header="Last event" sortable style="width: 8rem">
        <template #body="{ data }"><RelativeTime :value="data.lastEventAt" /></template>
      </Column>
      <template #mobile="{ item }">
        <RouterLink :to="{ name: 'host', params: { id: item.id } }" class="mobile-row">
          <StatusBadge :status="item.state" icon-only />
          <span class="strong">{{ item.name }}</span>
          <span class="muted ellipsis">{{ item.assignedLocation?.path ?? item.location }}</span>
          <span class="right">{{ formatPercent(item.uptime30Days) }}</span>
        </RouterLink>
      </template>
    </ListTable>
    <SetLocationDialog v-model:visible="settingLocation" :ids="selected.map((h) => h.id)" @done="selected = []" />
  </div>
</template>

<style scoped>
.strong {
  font-weight: 500;
}

.counts {
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.ok {
  color: var(--pnmt-ok);
}

.fail {
  color: var(--pnmt-fail);
  font-weight: 600;
}

.warn {
  color: var(--pnmt-warn);
  font-weight: 600;
}

.uptime {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.percent {
  width: 3.6rem;
  text-align: right;
  font-variant-numeric: tabular-nums;
}

.bar {
  flex: 1;
}

.mobile-row {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  color: var(--pnmt-text);
}

.mobile-row .right {
  margin-left: auto;
  white-space: nowrap;
}
</style>
