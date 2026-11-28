<script setup lang="ts">
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import type { S } from '@/api/resources'
import type { RecordDraft } from './dnsState'

/**
 * A record's fields by type (docs/fix-run1-plan.md §10.3): the TTL; MX as priority and host; SRV as priority, weight, port
 * and target; CAA as flags, tag and value; TXT as plain text, which PNMT quotes. A name without a dot is in the zone.
 */
const draft = defineModel<RecordDraft>({ required: true })
defineProps<{ type: S['DnsZoneResourceType']; idPrefix: string; zone: string }>()
const tags = ['issue', 'issuewild', 'iodef'].map((t) => ({ label: t, value: t }))
</script>

<template>
  <div class="record-fields">
    <div class="field ttl">
      <label :for="`${idPrefix}-ttl`">TTL (s)</label>
      <InputNumber
        v-model="draft.ttl"
        :input-id="`${idPrefix}-ttl`"
        :min="0"
        :use-grouping="false"
        size="small"
        fluid
      />
    </div>
    <template v-if="type === 'MX' || type === 'SRV'">
      <div class="field number">
        <label :for="`${idPrefix}-priority`">Priority</label>
        <InputNumber
          v-model="draft.priority"
          :input-id="`${idPrefix}-priority`"
          :min="0"
          :max="65535"
          :use-grouping="false"
          size="small"
          fluid
        />
      </div>
      <template v-if="type === 'SRV'">
        <div class="field number">
          <label :for="`${idPrefix}-weight`">Weight</label>
          <InputNumber
            v-model="draft.weight"
            :input-id="`${idPrefix}-weight`"
            :min="0"
            :max="65535"
            :use-grouping="false"
            size="small"
            fluid
          />
        </div>
        <div class="field number">
          <label :for="`${idPrefix}-port`">Port</label>
          <InputNumber
            v-model="draft.port"
            :input-id="`${idPrefix}-port`"
            :min="0"
            :max="65535"
            :use-grouping="false"
            size="small"
            fluid
          />
        </div>
      </template>
      <div class="field grow">
        <label :for="`${idPrefix}-target`">{{ type === 'MX' ? 'Mail server' : 'Target' }}</label>
        <InputText
          :id="`${idPrefix}-target`"
          v-model="draft.target"
          size="small"
          class="mono"
          :placeholder="`mail.${zone}.`"
        />
      </div>
    </template>
    <template v-else-if="type === 'CAA'">
      <div class="field number">
        <label :for="`${idPrefix}-flags`">Flags</label>
        <InputNumber
          v-model="draft.flags"
          :input-id="`${idPrefix}-flags`"
          :min="0"
          :max="255"
          :use-grouping="false"
          size="small"
          fluid
        />
      </div>
      <div class="field">
        <label :for="`${idPrefix}-tag`">Tag</label>
        <Select
          v-model="draft.tag"
          :input-id="`${idPrefix}-tag`"
          :options="tags"
          option-label="label"
          option-value="value"
          editable
          size="small"
        />
      </div>
      <div class="field grow">
        <label :for="`${idPrefix}-value`">Value</label>
        <InputText
          :id="`${idPrefix}-value`"
          v-model="draft.value"
          size="small"
          class="mono"
          placeholder="letsencrypt.org"
        />
      </div>
    </template>
    <div v-else-if="type === 'TXT'" class="field grow">
      <label :for="`${idPrefix}-value`">Text</label>
      <Textarea :id="`${idPrefix}-value`" v-model="draft.value" auto-resize rows="1" class="mono" spellcheck="false" />
      <small class="field-hint">Plain text: PNMT quotes it, in strings of up to 255 bytes.</small>
    </div>
    <div v-else class="field grow">
      <label :for="`${idPrefix}-value`">{{
        type === 'A' ? 'IPv4 address' : type === 'AAAA' ? 'IPv6 address' : 'Host name'
      }}</label>
      <InputText
        :id="`${idPrefix}-value`"
        v-model="draft.value"
        size="small"
        class="mono"
        :placeholder="type === 'A' ? '203.0.113.10' : type === 'AAAA' ? '2001:db8::10' : `www.${zone}.`"
      />
    </div>
  </div>
</template>

<style scoped>
.record-fields {
  display: flex;
  flex-wrap: wrap;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
  min-width: 0;
}

.field.ttl {
  width: 6rem;
}

.field.number {
  width: 6rem;
}

.field.grow {
  flex: 1 1 14rem;
  min-width: 0;
}

.field > label {
  font-size: 0.857rem;
}
</style>
