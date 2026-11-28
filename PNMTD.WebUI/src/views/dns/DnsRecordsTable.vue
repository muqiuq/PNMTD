<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import { ref } from 'vue'
import { ApiError } from '@/api/client'
import { api, keys, type S } from '@/api/resources'
import InlineField from '@/components/InlineField.vue'
import { useActions } from '@/composables/useActions'
import DnsRecordFields from './DnsRecordFields.vue'
import { answerOf, draftErrors, draftOf, draftValue, emptyDraft, recordValue, type RecordDraft } from './dnsState'

/**
 * A zone's records (docs/fix-run1-plan.md §10.1, §10.3): the zone file's value next to the resolvers'. With Monitoring:
 * Edit, a record's value opens its fields (TTL, and the type's), saved into the zone file from the version the page
 * loaded; *Delete* is in the row, asked first; a mismatch offers *Accept the actual value…*. Name and type stay: another
 * one is a new record. The SOA changes in the zone file itself.
 */
const props = defineProps<{
  zone: S['DnsZoneDetail']
  records: S['DnsRecord'][]
  canWrite: boolean
  /** The full table: the Ignore column, ignored rows muted. */
  all?: boolean
  label: string
}>()
const emit = defineEmits<{ accept: [record: S['DnsRecord']] }>()
const queryClient = useQueryClient()
const { ask, done, invalidate } = useActions()

const key = () => [...keys.dns, props.zone.id]
// A draft per row: a copy, never the query's readonly data.
const drafts = ref<Record<string, RecordDraft>>({})
const draftFor = (r: S['DnsRecord']) => drafts.value[r.id] ?? emptyDraft(r.ttl)
const editable = (r: S['DnsRecord']) => props.canWrite && r.recordType !== 'SOA'

function edit(r: S['DnsRecord']) {
  drafts.value[r.id] = draftOf(r.recordType, r.referenceValue, r.priority, r.ttl)
}

async function save(r: S['DnsRecord']) {
  const draft = draftFor(r)
  const errors = draftErrors(r.recordType, draft)
  if (Object.keys(errors).length)
    throw new ApiError(400, { code: 'validation_failed', errors: { value: Object.values(errors) } })
  try {
    await api.dns.record(props.zone.id, r.id, {
      ttl: draft.ttl,
      value: draftValue(r.recordType, draft),
      zoneVersion: props.zone.zoneVersion,
    })
  } finally {
    // The zone file has another version, saved or not (409: someone else's).
    await queryClient.invalidateQueries({ queryKey: key() })
  }
  await invalidate([keys.dns])
}

async function setIgnore(r: S['DnsRecord'], ignore: boolean) {
  await api.dns.record(props.zone.id, r.id, { ignore })
  await queryClient.invalidateQueries({ queryKey: key() })
  await invalidate([keys.dns])
}

async function remove(r: S['DnsRecord']) {
  const what = `${r.name} ${r.recordType} ${recordValue(r.recordType, r.referenceValue, r.priority)}`
  const ok = await ask(
    `Delete ${r.name} ${r.recordType}?`,
    `PNMT deletes ${what} from its zone file and stops checking it. The zone at your provider stays as it is.`,
  )
  if (ok) {
    await done(() => api.dns.removeRecord(props.zone.id, r.id, props.zone.zoneVersion), {
      success: `${r.name} ${r.recordType} deleted`,
      failure: 'Not deleted',
      invalidate: [keys.dns],
    })
  }
}

// Accepting takes the name and type's whole answer (§10.4): offered where there is one, a dropped round-robin value too.
const differs = (r: S['DnsRecord']) => {
  const answer = answerOf(props.zone, r.name, r.recordType)
  return !r.isMatch && !r.ignore && !!answer && !answer.failed && answer.answers.length > 0
}
const actual = (r: S['DnsRecord']) =>
  r.actualValue === null ? '–' : recordValue(r.recordType, r.actualValue, r.actualPriority)
const rowClass = (r: S['DnsRecord']) =>
  r.ignore ? (props.all ? 'row-muted' : undefined) : r.isMatch ? undefined : 'mismatch'
</script>

<template>
  <DataTable :value="records" size="small" data-key="id" :row-class="rowClass" :table-props="{ 'aria-label': label }">
    <Column field="name" header="Name">
      <template #body="{ data }"
        ><span class="mono">{{ data.name }}</span></template
      >
    </Column>
    <Column field="recordType" header="Type" style="width: 5rem" />
    <Column field="ttl" header="TTL" style="width: 5rem" />
    <Column header="Reference (zone file)">
      <template #body="{ data }">
        <InlineField
          class="reference"
          :value="recordValue(data.recordType, data.referenceValue, data.priority)"
          type="custom"
          :label="`${data.name} ${data.recordType}`"
          field="value"
          mono
          :readonly="!editable(data)"
          :save="() => save(data)"
          @edit="edit(data)"
        >
          <template #editor>
            <DnsRecordFields
              :model-value="draftFor(data)"
              :type="data.recordType"
              :id-prefix="`dns-row-${data.id}`"
              :zone="zone.zoneName"
              @update:model-value="(d: RecordDraft) => (drafts[data.id] = d)"
            />
          </template>
        </InlineField>
      </template>
    </Column>
    <Column header="Actual (resolvers)">
      <template #body="{ data }">
        <span class="mono value" :class="{ differs: !data.isMatch && !data.ignore }">{{ actual(data) }}</span>
      </template>
    </Column>
    <Column header="Failures" style="width: 6rem">
      <template #body="{ data }"
        ><span :class="{ fail: data.failuresInARow }">{{ data.failuresInARow }}</span></template
      >
    </Column>
    <Column v-if="all" header="Ignore" style="width: 5rem">
      <template #body="{ data }">
        <InlineField
          :value="data.ignore"
          type="bool"
          :label="`Ignore ${data.name} ${data.recordType}`"
          :readonly="!canWrite"
          :save="(v) => setIgnore(data, Boolean(v))"
        />
      </template>
    </Column>
    <Column v-if="canWrite" header="" style="width: 1%">
      <template #body="{ data }">
        <span class="actions">
          <Button
            v-if="differs(data)"
            label="Accept the actual value…"
            size="small"
            severity="warn"
            text
            @click="emit('accept', data)"
          />
          <Button
            v-if="data.recordType !== 'SOA'"
            v-tooltip.top="'Delete'"
            icon="pi pi-trash"
            size="small"
            severity="secondary"
            text
            :aria-label="`Delete ${data.name} ${data.recordType} ${data.referenceValue}`"
            @click="remove(data)"
          />
        </span>
      </template>
    </Column>
    <template #empty><div class="muted pad">No records.</div></template>
  </DataTable>
</template>

<style scoped>
.value {
  overflow-wrap: anywhere;
}

/* The zone file's value wraps as the resolvers' does: a long SOA or TXT would push the row's buttons out of the table. */
.reference :deep(.shown .text) {
  white-space: normal;
  overflow-wrap: anywhere;
}

.differs {
  color: var(--pnmt-fail);
  font-weight: 600;
}

:deep(tr.mismatch) {
  background: var(--pnmt-fail-soft) !important;
}

.fail {
  color: var(--pnmt-fail);
  font-weight: 600;
}

.actions {
  display: inline-flex;
  align-items: center;
  white-space: nowrap;
}

.pad {
  padding: var(--pnmt-space-3);
}
</style>
