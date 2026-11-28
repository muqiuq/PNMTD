<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Dialog from 'primevue/dialog'
import Message from 'primevue/message'
import { computed, ref, watch } from 'vue'
import { ApiError } from '@/api/client'
import { api, keys, type S } from '@/api/resources'
import RelativeTime from '@/components/RelativeTime.vue'
import { useNotify } from '@/composables/useNotify'
import { useNow } from '@/composables/useNow'
import { answerOf, answerStale, listOf, recordValue, type ExtraAnswer } from './dnsState'

/** What the dialog is for: a name and type's whole answer (§10.4), or one answer the zone file lacks (§10.5). */
export type AcceptTarget =
  { kind: 'accept'; name: string; recordType: S['DnsZoneResourceType'] } | { kind: 'add'; answer: ExtraAnswer }

/**
 * *Accept the actual value…* and *Add to zone file* (docs/fix-run1-plan.md §10.4, §10.5), never a one-click ask(): the
 * warning first and in full, the zone file's values next to the resolvers', and a checkbox naming the values, unticked
 * whenever the window opens or the answer changes under it. Accepting takes the last check's whole answer for the name
 * and type, and sends the values shown; a newer answer (409 answer_changed) or an old check (check_again) says so.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ zone: S['DnsZoneDetail']; target: AcceptTarget | null }>()
const queryClient = useQueryClient()
const notify = useNotify()
const now = useNow()

const name = computed(() => (props.target?.kind === 'add' ? props.target.answer.name : (props.target?.name ?? '')))
const type = computed(() =>
  props.target?.kind === 'add' ? props.target.answer.recordType : (props.target?.recordType ?? 'A'),
)
const answers = computed(() => {
  if (!props.target) return []
  if (props.target.kind === 'add')
    return [recordValue(type.value, props.target.answer.value, props.target.answer.priority)]
  return (answerOf(props.zone, name.value, type.value)?.answers ?? []).map((a) =>
    recordValue(type.value, a.value, a.priority),
  )
})
const current = computed(() =>
  props.zone.records
    .filter((r) => r.recordType === type.value && r.name === name.value)
    .map((r) => recordValue(r.recordType, r.referenceValue, r.priority)),
)
const stale = computed(() => props.target?.kind === 'accept' && answerStale(props.zone, now.value))

const confirmed = ref(false)
const again = ref<string | null>(null)
const busy = ref(false)
watch(
  visible,
  (open) => {
    if (!open) return
    confirmed.value = false
    again.value = null
  },
  { immediate: true },
)
watch(
  () => answers.value.join('\n'),
  (next, before) => {
    if (visible.value && before && next !== before) {
      confirmed.value = false
      again.value ??= 'The resolvers answered anew while this window was open: look at it again.'
    }
  },
)

const canAccept = computed(() => confirmed.value && answers.value.length > 0 && !stale.value && !busy.value)

async function confirm() {
  if (!canAccept.value || !props.target) return
  busy.value = true
  try {
    const key = [...keys.dns, props.zone.id]
    if (props.target.kind === 'accept') {
      const updated = await api.dns.accept(props.zone.id, {
        name: name.value,
        type: type.value,
        confirmed: true,
        zoneVersion: props.zone.zoneVersion,
        values: answers.value,
      })
      queryClient.setQueryData(key, updated)
      notify.success(
        `${name.value} ${type.value}: the resolvers' answer accepted`,
        'It is checked again within seconds.',
      )
    } else {
      const a = props.target.answer
      await api.dns.addRecord(props.zone.id, {
        name: `${a.name}.`,
        type: a.recordType,
        ttl: a.ttl,
        value: recordValue(a.recordType, a.value, a.priority),
        zoneVersion: props.zone.zoneVersion,
      })
      notify.success(`${a.name} ${a.recordType} added to the zone file`)
    }
    await Promise.all([keys.dns, keys.dashboard].map((k) => queryClient.invalidateQueries({ queryKey: [...k] })))
    visible.value = false
  } catch (e) {
    if (e instanceof ApiError && ['answer_changed', 'zone_changed', 'check_again', 'no_change'].includes(e.code)) {
      confirmed.value = false
      again.value = e.message
      await queryClient.invalidateQueries({ queryKey: [...keys.dns, props.zone.id] })
    } else {
      notify.error(e, props.target.kind === 'accept' ? 'Not accepted' : 'Not added')
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    :header="
      target?.kind === 'add'
        ? 'Add the resolvers’ answer to the zone file?'
        : 'Make the resolvers’ answer the reference?'
    "
    modal
    :style="{ width: '44rem' }"
    :breakpoints="{ '760px': '98vw' }"
  >
    <div class="form">
      <Message severity="warn" icon="pi pi-exclamation-triangle" :closable="false">
        PNMT trusts the zone file. {{ target?.kind === 'add' ? 'Adding' : 'Accepting' }} writes what the resolvers
        answer right now into it, and PNMT stops reporting this difference. If the change wasn't yours (a hijacked
        domain, a mistake at the provider, a poisoned resolver), PNMT will take the wrong value for the right one. Check
        it with your DNS provider first. This changes PNMT's zone file only, not the zone at your provider.
      </Message>
      <Message v-if="again" severity="error" :closable="false" size="small" role="alert">{{ again }}</Message>
      <Message v-if="stale" severity="info" :closable="false" size="small">
        The last check is older than the zone's interval: check again first.
      </Message>

      <dl class="facts">
        <dt>Record</dt>
        <dd class="mono">{{ name }} {{ type }}</dd>
        <dt>Zone file</dt>
        <dd class="mono values">{{ current.join('\n') || '–' }}</dd>
        <dt>{{ target?.kind === 'add' ? 'To add' : 'Resolvers' }}</dt>
        <dd class="mono values">{{ answers.join('\n') || '–' }}</dd>
        <dt>Checked</dt>
        <dd><RelativeTime :value="zone.answersChecked" /></dd>
      </dl>

      <div class="confirm">
        <Checkbox v-model="confirmed" binary input-id="dns-accept-confirmed" :disabled="!answers.length || stale" />
        <label for="dns-accept-confirmed"
          >I checked that <span class="mono">{{ listOf(answers) }}</span>
          {{ answers.length > 1 ? 'are' : 'is' }} right.</label
        >
      </div>
    </div>
    <template #footer>
      <Button label="Cancel" severity="secondary" text autofocus @click="visible = false" />
      <Button
        :label="target?.kind === 'add' ? 'Add to zone file' : 'Accept the actual value'"
        severity="warn"
        icon="pi pi-check"
        :loading="busy"
        :disabled="!canAccept"
        @click="confirm"
      />
    </template>
  </Dialog>
</template>

<style scoped>
.values {
  white-space: pre-line;
  overflow-wrap: anywhere;
}

.confirm {
  display: flex;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
  font-weight: 500;
}
</style>
