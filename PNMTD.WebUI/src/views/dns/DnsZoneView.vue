<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import ProgressSpinner from 'primevue/progressspinner'
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, keys, type S } from '@/api/resources'
import ErrorState from '@/components/ErrorState.vue'
import InlineField from '@/components/InlineField.vue'
import ListTable from '@/components/ListTable.vue'
import MoreMenu from '@/components/MoreMenu.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import StatusBadge from '@/components/StatusBadge.vue'
import { useActions } from '@/composables/useActions'
import { useServerTable } from '@/composables/useServerTable'
import { formatDuration } from '@/format'
import { useSession } from '@/stores/session'
import DnsAcceptDialog, { type AcceptTarget } from './DnsAcceptDialog.vue'
import DnsRecordAddDialog from './DnsRecordAddDialog.vue'
import DnsRecordsTable from './DnsRecordsTable.vue'
import {
  extraAnswers,
  isMismatch,
  loadAllRecordsOpen,
  logLabel,
  recordValue,
  saveAllRecordsOpen,
  zoneStatus,
  type ExtraAnswer,
} from './dnsState'

/**
 * A DNS zone (§5.6; docs/fix-run1-plan.md §10): the mismatches first, with the answers the zone file lacks, and the
 * whole table folded below (*All records*, remembered by the browser). With Monitoring: Edit, records are edited,
 * deleted, accepted from the resolvers and added where they show, and PNMT changes its zone file. "Check now" asks for a
 * check and follows it until the zone is processed.
 */
const route = useRoute()
const router = useRouter()
const session = useSession()
const queryClient = useQueryClient()
const { run, ask, invalidate, notify, done } = useActions()

const id = computed(() => String(route.params.id))
const key = computed(() => [...keys.dns, id.value])
const polling = ref(false)
const query = useQuery({
  queryKey: key,
  queryFn: () => api.dns.get(id.value),
  refetchInterval: computed(() => (polling.value ? 2_000 : 30_000)),
})
const zone = computed(() => query.data.value)
const canWrite = computed(() => session.can('Monitoring', 'Edit'))
const state = computed(() => (zone.value ? zoneStatus(zone.value) : null))

const mismatches = computed(() => zone.value?.records.filter(isMismatch) ?? [])
const ignoredCount = computed(() => zone.value?.records.filter((r) => r.ignore).length ?? 0)
const checked = computed(() => (zone.value?.records.length ?? 0) - ignoredCount.value)
const extras = computed(() => (zone.value ? extraAnswers(zone.value) : []))
const allOpen = ref(loadAllRecordsOpen())
watch(allOpen, (open) => saveAllRecordsOpen(open))

const adding = ref(false)
const accepting = ref(false)
const acceptTarget = ref<AcceptTarget | null>(null)
function accept(record: S['DnsRecord']) {
  acceptTarget.value = { kind: 'accept', name: record.name, recordType: record.recordType }
  accepting.value = true
}
function addExtra(answer: ExtraAnswer) {
  acceptTarget.value = { kind: 'add', answer }
  accepting.value = true
}

// "Check now": followed until the server has processed the zone, at most two minutes.
let pollTimer: ReturnType<typeof setTimeout> | undefined
/** The stored answers are the latest check's: the check stamps both with one time, and clears forceUpdate before its lookups. */
function answersAreLatest(z: S['DnsZoneDetail']) {
  if (!z.lastChecked) return false
  return !!z.answersChecked && Date.parse(z.answersChecked) >= Date.parse(z.lastChecked)
}

async function checkNow() {
  if (
    (await run(() => api.dns.forceUpdate(id.value), { failure: 'Not requested', invalidate: [keys.dns] })) === undefined
  )
    return
  polling.value = true
  pollTimer = setTimeout(() => (polling.value = false), 120_000)
}
watch(
  () =>
    zone.value &&
    polling.value &&
    !zone.value.forceUpdate &&
    !zone.value.requiresProcessing &&
    answersAreLatest(zone.value),
  (done) => {
    if (done) {
      polling.value = false
      clearTimeout(pollTimer)
      notify.success(`${zone.value!.zoneName} checked`)
      void invalidate([keys.dns])
    }
  },
)
onBeforeUnmount(() => clearTimeout(pollTimer))

async function saveZone(patch: Partial<S['DnsZoneRequest']>) {
  const z = zone.value!
  const updated = await api.dns.update(id.value, {
    zoneFileContent: z.zoneFileContent,
    hostId: z.host?.id ?? null,
    interval: z.interval,
    enabled: z.enabled,
    ...patch,
  })
  queryClient.setQueryData(key.value, updated)
  await invalidate([keys.dns])
}

const log = useServerTable<S['DnsLogEntry']>({
  key: [...keys.dns, 'zone-log'],
  fetch: ({ zone: z, ...q }) => api.dns.zoneLog(String(z), q),
  filters: computed(() => ({ zone: id.value })),
  pageSize: 10,
})

async function remove() {
  const z = zone.value!
  const ok = await ask(
    `Delete ${z.zoneName}?`,
    'Its records, its history and its DNS sensor are deleted with it. This cannot be undone.',
  )
  if (ok && (await done(() => api.dns.remove(z.id), { success: `${z.zoneName} deleted`, invalidate: [keys.dns] }))) {
    await router.replace({ name: 'dns-zones' })
  }
}
const more = computed(() => [{ label: 'Delete zone…', icon: 'pi pi-trash', command: remove }])
</script>

<template>
  <div class="page">
    <ErrorState
      v-if="query.isError.value && !zone"
      :error="query.error.value"
      what="the zone"
      @retry="query.refetch()"
    />
    <div v-else-if="!zone" class="center"><ProgressSpinner style="width: 40px; height: 40px" /></div>
    <template v-else>
      <PageHeader :title="zone.zoneName" :crumbs="[{ label: 'DNS zones', to: { name: 'dns-zones' } }]">
        <template #status>
          <StatusBadge v-if="state" :status="state.status" :label="state.label" />
          <span class="muted">checked <RelativeTime :value="zone.lastChecked" /></span>
        </template>
        <template #actions>
          <Button
            v-if="canWrite"
            label="Check now"
            icon="pi pi-sync"
            size="small"
            :loading="polling"
            @click="checkNow"
          />
          <Button
            v-if="canWrite"
            label="Edit zone file"
            icon="pi pi-pencil"
            size="small"
            severity="secondary"
            outlined
            @click="router.push({ name: 'dns-zone-edit', params: { id: zone.id } })"
          />
          <MoreMenu v-if="canWrite" :items="more" label="More actions for the zone" />
        </template>
      </PageHeader>

      <section class="panel facts-strip">
        <dl class="facts row">
          <dt>Host</dt>
          <dd>
            <RouterLink v-if="zone.host" :to="{ name: 'host', params: { id: zone.host.id } }">{{
              zone.host.name
            }}</RouterLink>
            <span v-else class="muted">–</span>
          </dd>
          <dt>Every (s)</dt>
          <dd>
            <InlineField
              :value="zone.interval"
              type="number"
              label="Interval in seconds"
              field="interval"
              :readonly="!canWrite"
              :save="(v) => saveZone({ interval: Number(v) })"
            />
            <span class="muted"> {{ formatDuration(zone.interval * 1000) }}</span>
          </dd>
          <dt>Next check</dt>
          <dd><RelativeTime :value="zone.nextCheck" /></dd>
          <dt>Enabled</dt>
          <dd>
            <InlineField
              :value="zone.enabled"
              type="bool"
              label="Enabled"
              :readonly="!canWrite"
              :save="(v) => saveZone({ enabled: Boolean(v) })"
            />
          </dd>
        </dl>
      </section>

      <section class="panel" aria-labelledby="records-title">
        <div id="records-title" class="panel-header">
          <span v-if="mismatches.length"
            >Mismatches <span class="muted">{{ mismatches.length }}</span></span
          >
          <span v-else>Records</span>
          <Button
            v-if="canWrite"
            label="Add record"
            icon="pi pi-plus"
            size="small"
            severity="secondary"
            outlined
            class="add"
            @click="adding = true"
          />
        </div>
        <DnsRecordsTable
          v-if="mismatches.length"
          :zone="zone"
          :records="mismatches"
          :can-write="canWrite"
          label="Mismatches"
          @accept="accept"
        />
        <p v-else class="all-match">
          <i class="pi pi-check-circle" aria-hidden="true" />
          {{ checked === 1 ? 'The record matches' : `All ${checked} records match` }}
          <span v-if="ignoredCount" class="muted">· {{ ignoredCount }} ignored</span>
        </p>

        <template v-if="extras.length">
          <h3 id="extras-title" class="sub">
            Not in the zone file <span class="muted">{{ extras.length }}</span>
          </h3>
          <DataTable :value="extras" size="small" :table-props="{ 'aria-labelledby': 'extras-title' }">
            <Column header="Name">
              <template #body="{ data }"
                ><span class="mono">{{ data.name }}</span></template
              >
            </Column>
            <Column field="recordType" header="Type" style="width: 5rem" />
            <Column header="Actual (resolvers)">
              <template #body="{ data }">
                <span class="mono value">{{ recordValue(data.recordType, data.value, data.priority) }}</span>
              </template>
            </Column>
            <Column v-if="canWrite" header="" style="width: 1%">
              <template #body="{ data }">
                <Button
                  label="Add to zone file…"
                  size="small"
                  severity="warn"
                  text
                  class="nowrap"
                  @click="addExtra(data)"
                />
              </template>
            </Column>
          </DataTable>
        </template>

        <button
          type="button"
          class="toggle"
          :aria-expanded="allOpen"
          aria-controls="all-records"
          @click="allOpen = !allOpen"
        >
          <i :class="allOpen ? 'pi pi-angle-down' : 'pi pi-angle-right'" aria-hidden="true" />
          All records ({{ zone.records.length }})
        </button>
        <div v-if="allOpen" id="all-records">
          <DnsRecordsTable
            :zone="zone"
            :records="zone.records"
            :can-write="canWrite"
            all
            label="All records"
            @accept="accept"
          />
        </div>
      </section>
      <DnsRecordAddDialog v-if="canWrite" v-model:visible="adding" :zone="zone" />
      <DnsAcceptDialog v-if="canWrite" v-model:visible="accepting" :zone="zone" :target="acceptTarget" />

      <section aria-labelledby="zone-log-title" class="log">
        <h2 id="zone-log-title">History</h2>
        <ListTable :table="log" what="history entries">
          <Column header="Time" style="width: 9rem">
            <template #body="{ data }"><RelativeTime :value="data.created" /></template>
          </Column>
          <Column header="What" style="width: 10rem">
            <template #body="{ data }">{{ logLabel[data.entryType] ?? data.entryType }}</template>
          </Column>
          <Column field="message" header="Detail" />
          <template #mobile="{ item }">
            <div class="muted"><RelativeTime :value="item.created" /> · {{ logLabel[item.entryType] }}</div>
            <div>{{ item.message }}</div>
          </template>
        </ListTable>
      </section>
    </template>
  </div>
</template>

<style scoped>
.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}

.facts-strip {
  padding: var(--pnmt-space-2) var(--pnmt-space-4);
}

.facts.row {
  grid-template-columns: repeat(4, max-content minmax(0, 1fr));
}

.facts.row dd {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.add {
  margin-left: auto;
}

.all-match {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  margin: 0;
  padding: var(--pnmt-space-3);
}

.all-match .pi {
  color: var(--pnmt-ok);
}

.sub {
  font-size: 1rem;
  margin: 0;
  padding: var(--pnmt-space-3) var(--pnmt-space-3) var(--pnmt-space-1);
  border-top: 1px solid var(--pnmt-border);
}

.value {
  overflow-wrap: anywhere;
}

.toggle {
  all: unset;
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  width: 100%;
  box-sizing: border-box;
  min-height: 40px;
  padding: 0 var(--pnmt-space-3);
  border-top: 1px solid var(--pnmt-border);
  font-weight: 600;
  cursor: pointer;
}

.toggle:focus-visible {
  outline: 1px solid var(--p-primary-color);
}

.log {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

@media (max-width: 959px) {
  .facts.row {
    grid-template-columns: max-content minmax(0, 1fr);
  }
}
</style>
