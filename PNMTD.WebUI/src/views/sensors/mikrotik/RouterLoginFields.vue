<script setup lang="ts">
import Checkbox from 'primevue/checkbox'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import { computed } from 'vue'
import CodeTag from '@/components/CodeTag.vue'
import { useStatusCodes } from '@/composables/useLookups'
import { levelOptions } from '../agent/serverSettings'
import { ROUTER_WAYS, type RouterLoginsDraft } from './mikrotikDraft'

/**
 * A router's login warnings (docs/fix-run1-plan.md §6.2), in its settings as on a server (§5.4): whether logins raise (Off,
 * Warning 944, Failure 444), successful and failed ones, the ways, and the accounts and source networks left out; with the
 * limits beside them. Greyed out for WireGuard only, which has no log to read.
 */
const draft = defineModel<RouterLoginsDraft>({ required: true })
const props = withDefaults(
  defineProps<{ errors: Record<string, string | undefined>; wireGuardOnly?: boolean; idPrefix?: string }>(),
  { wireGuardOnly: false, idPrefix: 'router-logins' },
)
const codes = useStatusCodes()
const set = (patch: Partial<RouterLoginsDraft>) => (draft.value = { ...draft.value, ...patch })
const off = computed(() => props.wireGuardOnly || draft.value.level === 'Off')
const id = (what: string) => `${props.idPrefix}-${what}`
</script>

<template>
  <fieldset class="router-logins wide" :disabled="wireGuardOnly" :aria-describedby="id('limits')">
    <legend>
      Login warnings
      <CodeTag :code="444" :name="codes.nameOf(444)" compact />
      <CodeTag :code="944" :name="codes.nameOf(944)" compact />
    </legend>
    <div class="field">
      <label :for="id('level')">Raise on logins</label>
      <Select
        :model-value="draft.level"
        :input-id="id('level')"
        :options="levelOptions(true)"
        option-label="label"
        option-value="value"
        class="level"
        :disabled="wireGuardOnly"
        aria-label="Raise on logins"
        @update:model-value="(v: RouterLoginsDraft['level']) => set({ level: v })"
      />
      <small class="field-hint"
        >One alarm per account and source; a second login adds to it. It ends only when acknowledged.</small
      >
    </div>
    <div class="group" role="group" aria-label="Which logins">
      <label class="check"
        ><Checkbox
          :model-value="draft.successful"
          binary
          :disabled="off"
          @update:model-value="(v: boolean) => set({ successful: v })"
        />
        Successful</label
      >
      <label class="check"
        ><Checkbox
          :model-value="draft.failed"
          binary
          :disabled="off"
          @update:model-value="(v: boolean) => set({ failed: v })"
        />
        Failed (grouped per 10 minutes)</label
      >
    </div>
    <div class="group" role="group" aria-label="Ways">
      <label v-for="w in ROUTER_WAYS" :key="w.value" class="check"
        ><Checkbox
          :model-value="draft.ways"
          :value="w.value"
          :disabled="off"
          @update:model-value="(v: RouterLoginsDraft['ways']) => set({ ways: v })"
        />
        {{ w.label }}</label
      >
    </div>
    <div class="grid">
      <div class="field">
        <label :for="id('accounts')">Except these accounts</label>
        <Textarea
          :id="id('accounts')"
          :model-value="draft.exceptAccounts"
          rows="2"
          :disabled="off"
          placeholder="backup"
          :invalid="!!errors['mikrotik.logins.exceptAccounts']"
          @update:model-value="(v: string) => set({ exceptAccounts: v })"
        />
        <small v-if="errors['mikrotik.logins.exceptAccounts']" class="field-error">{{
          errors['mikrotik.logins.exceptAccounts']
        }}</small>
        <small v-else class="field-hint">One per line, e.g. a backup script's account.</small>
      </div>
      <div class="field">
        <label :for="id('networks')">Except these source networks</label>
        <Textarea
          :id="id('networks')"
          :model-value="draft.exceptNetworks"
          rows="2"
          :disabled="off"
          placeholder="10.8.0.0/16"
          :invalid="!!errors['mikrotik.logins.exceptNetworks']"
          @update:model-value="(v: string) => set({ exceptNetworks: v })"
        />
        <small v-if="errors['mikrotik.logins.exceptNetworks']" class="field-error">{{
          errors['mikrotik.logins.exceptNetworks']
        }}</small>
        <small v-else class="field-hint">CIDRs, one per line, e.g. the admins' VPN. The console has no source.</small>
      </div>
    </div>
    <ul :id="id('limits')" class="limits muted">
      <li v-if="wireGuardOnly"><strong>WireGuard only routers have no log:</strong> PNMT can't see their logins.</li>
      <li>A login shows up to one poll interval late: the poll reads the router's log.</li>
      <li>
        RouterOS's memory log holds 1,000 lines and loses them at a reboot, so a busy router can drop one. The Access
        tab shows such gaps.
      </li>
      <li>PNMT's own logins never count: the poll's pnmt, and the admin of PNMT's update and command jobs.</li>
    </ul>
  </fieldset>
</template>

<style scoped>
.router-logins {
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  padding: var(--pnmt-space-3);
  margin: 0;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.router-logins:disabled {
  opacity: 0.6;
}

legend {
  font-weight: 600;
  padding: 0 var(--pnmt-space-1);
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

legend :deep(.code-tag) {
  font-weight: 400;
}

.level {
  max-width: 12rem;
}

.group {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2) var(--pnmt-space-4);
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--pnmt-space-3) var(--pnmt-space-4);
}

.limits {
  margin: 0;
  padding-left: 1.2rem;
  font-size: 0.857rem;
  display: flex;
  flex-direction: column;
  gap: 2px;
}

@media (max-width: 599px) {
  .grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
