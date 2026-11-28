<script setup lang="ts">
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import RadioButton from 'primevue/radiobutton'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import { computed, ref, watch } from 'vue'
import type { S } from '@/api/resources'
import CodeTag from '@/components/CodeTag.vue'
import { useStatusCodes } from '@/composables/useLookups'
import {
  fullSettings,
  levelOptions,
  loginGroups,
  looksLikeNetwork,
  parseList,
  sameSettings,
  type AlarmSettings,
} from './serverSettings'

/**
 * A server's login warnings (docs/fix-run1-plan.md §5.4, §5.5 panel 2), on its Settings tab and in Admin → Servers → Defaults:
 * whether logins raise (Off, Warning, Failure), successful and failed ones, the kinds, every account or admins only, and the
 * accounts and source networks left out. Saving emits the whole settings, the conditions as they were.
 */
const props = defineProps<{
  platform: S['AgentPlatform']
  settings: AlarmSettings
  readonly: boolean
  busy?: boolean
  title?: string
}>()
const emit = defineEmits<{ save: [settings: AlarmSettings] }>()
const codes = useStatusCodes()
const loginCode = computed(() => (props.platform === 'Linux' ? 468 : 455))
const groups = computed(() => loginGroups(props.platform))

const draft = ref(fullSettings(props.settings).logins)
const accounts = ref('')
const networks = ref('')
function reset(s: AlarmSettings) {
  draft.value = fullSettings(s).logins
  accounts.value = draft.value.exceptAccounts.join('\n')
  networks.value = draft.value.exceptNetworks.join('\n')
}
reset(props.settings)
// By value: the server's detail is refetched every 15 s with new objects, and an edit in progress must stay.
watch(
  () => props.settings,
  (s, before) => {
    if (!before || !sameSettings(s, before)) reset(s)
  },
)

const next = computed((): AlarmSettings => ({
  ...fullSettings(props.settings),
  logins: { ...draft.value, exceptAccounts: parseList(accounts.value), exceptNetworks: parseList(networks.value) },
}))
const dirty = computed(() => !sameSettings(next.value, props.settings))
const badNetworks = computed(() => parseList(networks.value).filter((n) => !looksLikeNetwork(n)))
const off = computed(() => draft.value.level === 'Off')
const save = () => !badNetworks.value.length && emit('save', next.value)
const id = (what: string) => `logins-${props.platform}-${what}`
</script>

<template>
  <section class="panel" :aria-labelledby="id('title')">
    <div :id="id('title')" class="panel-header">
      {{ title ?? 'Logins' }}
      <CodeTag :code="loginCode" :name="codes.nameOf(loginCode)" compact />
      <CodeTag :code="loginCode + 500" :name="codes.nameOf(loginCode + 500)" compact />
    </div>
    <form class="panel-body form" @submit.prevent="save">
      <div class="field">
        <label :for="id('level')">Raise on logins</label>
        <Select
          v-model="draft.level"
          :input-id="id('level')"
          :options="levelOptions(true)"
          option-label="label"
          option-value="value"
          size="small"
          class="level"
          :disabled="readonly"
          aria-label="Raise on logins"
        />
        <small class="field-hint"
          >One alarm per account and source; a second login adds to it. It ends only when acknowledged.</small
        >
      </div>
      <fieldset class="group" :disabled="readonly || off">
        <legend>Which</legend>
        <label class="check"><Checkbox v-model="draft.successful" binary /> Successful logins</label>
        <label class="check"><Checkbox v-model="draft.failed" binary /> Failed logins (grouped per 10 minutes)</label>
      </fieldset>
      <fieldset class="group" :disabled="readonly || off">
        <legend>Kinds</legend>
        <label v-for="g in groups" :key="g.value" class="check"
          ><Checkbox v-model="draft.kinds" :value="g.value" /> {{ g.label }}
          <span class="muted small">{{ g.hint }}</span></label
        >
      </fieldset>
      <fieldset class="group" :disabled="readonly || off">
        <legend>Accounts</legend>
        <label class="check"><RadioButton v-model="draft.adminsOnly" :value="false" /> Every account</label>
        <label class="check"><RadioButton v-model="draft.adminsOnly" :value="true" /> Admins only</label>
      </fieldset>
      <div class="field">
        <label :for="id('accounts')">Except these accounts</label>
        <Textarea
          :id="id('accounts')"
          v-model="accounts"
          rows="2"
          :disabled="readonly || off"
          :placeholder="platform === 'Linux' ? 'backup' : 'CONTOSO\\svc-backup'"
        />
        <small class="field-hint"
          >One per line, e.g. a backup account that logs in every hour. A name without a domain is left out in every
          domain.</small
        >
      </div>
      <div class="field">
        <label :for="id('networks')">Except these source networks</label>
        <Textarea
          :id="id('networks')"
          v-model="networks"
          rows="2"
          :disabled="readonly || off"
          placeholder="10.8.0.0/16"
          :invalid="badNetworks.length > 0"
        />
        <small v-if="badNetworks.length" class="field-error"
          >Not a network such as 10.8.0.0/16 or 2001:db8::/32: {{ badNetworks.join(', ') }}</small
        >
        <small v-else class="field-hint"
          >CIDRs, one per line, e.g. the admins' VPN. A console login has no source.</small
        >
      </div>
      <small class="field-hint"
        >PNMT's own script runs under a run-as account are skipped while they last
        {{ platform === 'Linux' ? '(su or runuser for run_as)' : '(their batch logons)' }}. Independent of Cookie's
        access watch: its <i>Expected</i> answers don't silence these.</small
      >
      <div v-if="!readonly" class="form-actions">
        <Button type="submit" label="Save" size="small" :disabled="!dirty || badNetworks.length > 0" :loading="busy" />
      </div>
    </form>
  </section>
</template>

<style scoped>
.level {
  max-width: 12rem;
}

.group {
  border: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2) var(--pnmt-space-4);
}

.group legend {
  font-weight: 500;
  margin-bottom: var(--pnmt-space-1);
  padding: 0;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}

.panel-header :deep(.code-tag) {
  font-weight: 400;
}
</style>
