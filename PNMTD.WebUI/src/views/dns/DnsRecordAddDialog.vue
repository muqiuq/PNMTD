<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import { computed, ref, watch } from 'vue'
import { ApiError } from '@/api/client'
import { api, keys, type S } from '@/api/resources'
import { useNotify } from '@/composables/useNotify'
import DnsRecordFields from './DnsRecordFields.vue'
import {
  RECORD_TYPES,
  draftErrors,
  draftOf,
  draftValue,
  emptyDraft,
  ownerName,
  recordValue,
  type RecordDraft,
} from './dnsState'

/**
 * *Add record* (docs/fix-run1-plan.md §10.5): the name (@, relative or full), the type, the TTL (the zone's $TTL by
 * default) and the type's fields. *Look up* asks the resolvers what they answer for the name and type; one of the answers
 * fills the fields. PNMT puts the record after the others of its name in the zone file.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ zone: S['DnsZoneDetail'] }>()
const queryClient = useQueryClient()
const notify = useNotify()

const name = ref('')
const type = ref<S['DnsZoneResourceType']>('A')
const draft = ref<RecordDraft>(emptyDraft())
const errors = ref<Record<string, string | undefined>>({})
const busy = ref(false)
const looking = ref(false)
const found = ref<S['DnsLookupResult'] | null>(null)
watch(
  visible,
  (open) => {
    if (!open) return
    name.value = ''
    type.value = 'A'
    draft.value = emptyDraft(props.zone.defaultTtl)
    errors.value = {}
    found.value = null
  },
  { immediate: true },
)
// Another type: its own fields, the TTL stays.
watch(type, () => {
  draft.value = emptyDraft(draft.value.ttl)
  found.value = null
})

const fullName = computed(() => ownerName(name.value, props.zone.zoneName))
const options = RECORD_TYPES.map((t) => ({ label: t, value: t }))

async function lookUp() {
  errors.value = {
    name: fullName.value ? undefined : `A name in ${props.zone.zoneName}: @, www, or www.${props.zone.zoneName}.`,
  }
  if (!fullName.value) return
  looking.value = true
  try {
    found.value = await api.dns.lookup(props.zone.id, { name: name.value.trim(), type: type.value })
  } catch (e) {
    notify.error(e, 'Not looked up')
  } finally {
    looking.value = false
  }
}

function use(answer: S['DnsAnswerItem']) {
  draft.value = draftOf(type.value, answer.value, answer.priority, draft.value.ttl)
}

async function save() {
  errors.value = {
    name: fullName.value ? undefined : `A name in ${props.zone.zoneName}: @, www, or www.${props.zone.zoneName}.`,
    ...draftErrors(type.value, draft.value),
  }
  if (Object.values(errors.value).some((e) => e)) return
  busy.value = true
  try {
    const record = await api.dns.addRecord(props.zone.id, {
      name: name.value.trim(),
      type: type.value,
      ttl: draft.value.ttl,
      value: draftValue(type.value, draft.value),
      zoneVersion: props.zone.zoneVersion,
    })
    await Promise.all([keys.dns, keys.dashboard].map((k) => queryClient.invalidateQueries({ queryKey: [...k] })))
    notify.success(`${record.name} ${record.recordType} added`, 'It is checked within seconds.')
    visible.value = false
  } catch (e) {
    if (e instanceof ApiError && Object.keys(e.errors).length) {
      errors.value = { name: e.field('name'), type: e.field('type'), ttl: e.field('ttl'), value: e.field('value') }
    } else {
      if (e instanceof ApiError && e.code === 'zone_changed') {
        await queryClient.invalidateQueries({ queryKey: [...keys.dns, props.zone.id] })
      }
      notify.error(e, 'Not added')
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Add record"
    modal
    :style="{ width: '46rem' }"
    :breakpoints="{ '760px': '98vw' }"
  >
    <form class="form" novalidate @submit.prevent="save">
      <div class="row">
        <div class="field grow">
          <label for="dns-add-name">Name</label>
          <InputText
            id="dns-add-name"
            v-model="name"
            class="mono"
            placeholder="@, www, or a full name"
            :invalid="!!errors.name"
            autofocus
          />
          <small v-if="errors.name" class="field-error">{{ errors.name }}</small>
          <small v-else class="field-hint mono">{{ fullName ?? `in ${zone.zoneName}` }}</small>
        </div>
        <div class="field">
          <label for="dns-add-type">Type</label>
          <Select
            v-model="type"
            input-id="dns-add-type"
            :options="options"
            option-label="label"
            option-value="value"
            :invalid="!!errors.type"
          />
          <small v-if="errors.type" class="field-error">{{ errors.type }}</small>
        </div>
      </div>
      <DnsRecordFields v-model="draft" :type="type" id-prefix="dns-add" :zone="zone.zoneName" />
      <small v-if="errors.ttl" class="field-error">{{ errors.ttl }}</small>
      <small v-if="errors.value" class="field-error">{{ errors.value }}</small>

      <div class="lookup">
        <Button
          type="button"
          label="Look up"
          icon="pi pi-search"
          size="small"
          severity="secondary"
          outlined
          :loading="looking"
          @click="lookUp"
        />
        <span class="muted">What the resolvers answer now for this name and type.</span>
      </div>
      <Message v-if="found?.failed" severity="warn" size="small" :closable="false">
        The resolvers gave no answer for {{ found.name }} {{ found.type }}: {{ found.error }}
      </Message>
      <p v-else-if="found && !found.answers.length" class="muted">No {{ found.type }} record for {{ found.name }}.</p>
      <ul v-else-if="found" class="answers" aria-label="The resolvers' answer">
        <li v-for="(a, i) in found.answers" :key="i">
          <span class="mono">{{ recordValue(found.type, a.value, a.priority) }}</span>
          <span v-if="a.inZoneFile" class="muted">in the zone file</span>
          <Button v-else type="button" label="Use" size="small" text @click="use(a)" />
        </li>
      </ul>
    </form>
    <template #footer>
      <Button label="Cancel" text severity="secondary" @click="visible = false" />
      <Button label="Add record" icon="pi pi-check" :loading="busy" @click="save" />
    </template>
  </Dialog>
</template>

<style scoped>
.row {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-3);
}

.grow {
  flex: 1 1 16rem;
}

.lookup {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.answers {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.answers li {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  overflow-wrap: anywhere;
}
</style>
