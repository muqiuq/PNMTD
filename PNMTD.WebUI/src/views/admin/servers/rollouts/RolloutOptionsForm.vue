<script setup lang="ts">
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import MultiSelect from 'primevue/multiselect'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import { computed } from 'vue'
import type { RolloutKind, RolloutOptions } from './rolloutFormat'

/**
 * A rollout's options (docs/fix-run1-plan.md §8.4.1, §8.4.4), the groups of the plan's table: order and waves, the window in each
 * server's local time, the checks, after the update, the problems, quiet while updating, the reporting; for OS updates the mode,
 * the lists first and the servers whose upgrade removes packages. Edits the draft it is given (v-model); the new-rollout form's
 * preview follows it.
 */
const props = defineProps<{ kind: RolloutKind; errors?: Record<string, string | undefined> }>()
const o = defineModel<RolloutOptions>({ required: true })
const os = computed(() => props.kind === 'OsUpdate')

const orders = [
  { label: 'Least important first', value: 'LeastImportantFirst' },
  { label: 'By location', value: 'ByLocation' },
  { label: 'As listed', value: 'AsListed' },
]
const units = [
  { label: 'servers', value: false },
  { label: '%', value: true },
]
const reboots = [
  { label: 'Never', value: 'Never' },
  { label: "At the server's next allowed time", value: 'NextAllowed' },
  { label: 'As soon as the server allows', value: 'AsSoonAsAllowed' },
]
const failures = [
  { label: 'Pause: it waits for a person', value: 'Pause' },
  { label: 'Go on with the others, until Stop after stops it', value: 'GoOn' },
]
const offline = [
  { label: 'Skip them', value: 'Skip' },
  { label: 'Wait until the rollout ends', value: 'WaitUntilEnd' },
  { label: 'Wait at most …', value: 'WaitHours' },
]
const warnings = [
  { label: 'count as done', value: false },
  { label: 'count as failed', value: true },
]
const modes = [
  { label: 'Upgrade', value: 'Upgrade' },
  { label: 'Full upgrade', value: 'FullUpgrade' },
]
const days = ['mon', 'tue', 'wed', 'thu', 'fri', 'sat', 'sun'].map((d) => ({ label: d, value: d }))

const windowOn = computed({
  get: () => !!o.value.window,
  set: (on: boolean) => {
    o.value.window = on ? { from: '22:00', to: '04:00', days: [] } : null
  },
})
const err = (field: string) => props.errors?.[`options.${field}`]
</script>

<template>
  <div class="groups">
    <fieldset class="group">
      <legend>Order and waves</legend>
      <div class="field">
        <label for="ro-order">Order</label>
        <Select
          v-model="o.order"
          input-id="ro-order"
          :options="orders"
          option-label="label"
          option-value="value"
          size="small"
        />
      </div>
      <div class="row">
        <div class="field">
          <label for="ro-canary">Canary</label>
          <InputNumber
            v-model="o.canary"
            input-id="ro-canary"
            :min="0"
            :max="100"
            size="small"
            suffix=" alone"
            :invalid="!!err('canary')"
          />
        </div>
        <div class="field">
          <label for="ro-wave">Wave size</label>
          <span class="inline">
            <InputNumber v-model="o.waveSize" input-id="ro-wave" :min="1" size="small" :invalid="!!err('waveSize')" />
            <SelectButton
              v-model="o.wavePercent"
              :options="units"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              size="small"
            />
          </span>
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="ro-concurrency">At the same time</label>
          <InputNumber
            v-model="o.concurrency"
            input-id="ro-concurrency"
            :min="1"
            :max="50"
            size="small"
            suffix=" servers"
          />
        </div>
        <div class="field">
          <label for="ro-pause">Between waves</label>
          <InputNumber v-model="o.pauseMinutes" input-id="ro-pause" :min="0" :max="1440" size="small" suffix=" min" />
        </div>
      </div>
      <small v-if="err('waveSize')" class="field-error">{{ err('waveSize') }}</small>
    </fieldset>

    <fieldset class="group">
      <legend>Window</legend>
      <label class="check"
        ><Checkbox v-model="windowOn" binary /> Only within these hours, in each server's local time</label
      >
      <template v-if="o.window">
        <div class="row">
          <div class="field">
            <label for="ro-from">From</label>
            <InputText
              id="ro-from"
              v-model="o.window.from"
              size="small"
              placeholder="22:00"
              :invalid="!!err('window.from')"
            />
          </div>
          <div class="field">
            <label for="ro-to">To</label>
            <InputText
              id="ro-to"
              v-model="o.window.to"
              size="small"
              placeholder="04:00"
              :invalid="!!err('window.to')"
            />
          </div>
        </div>
        <div class="field">
          <label for="ro-days">On these days</label>
          <MultiSelect
            v-model="o.window.days"
            input-id="ro-days"
            :options="days"
            option-label="label"
            option-value="value"
            placeholder="Every day"
            size="small"
            display="chip"
          />
        </div>
        <small class="field-hint"
          >A window that ends at or before it starts runs across midnight; its days are the evenings'.</small
        >
      </template>
      <small v-else class="field-hint">Any time. Outside a window, the rollout waits.</small>
    </fieldset>

    <fieldset class="group">
      <legend>Checks</legend>
      <div class="row">
        <div class="field">
          <label for="ro-back">{{ os ? 'The run ends within' : 'Back on the version within' }}</label>
          <InputNumber v-model="o.backMinutes" input-id="ro-back" :min="1" :max="1440" size="small" suffix=" min" />
        </div>
        <div class="field">
          <label for="ro-stable">Then stable for</label>
          <InputNumber v-model="o.stableMinutes" input-id="ro-stable" :min="0" :max="1440" size="small" suffix=" min" />
        </div>
      </div>
      <small v-if="os" class="field-hint"
        >A run is never stopped: past the limit the server counts as failed, and the run goes on.</small
      >
      <small class="field-hint">Stable: heartbeats arrive, no agent problem{{ os ? '' : ', no rollback' }}.</small>
      <label class="check"
        ><Checkbox v-model="o.stateCheck" binary /> The server's state is not worse than before</label
      >
      <label v-if="os" class="check"
        ><Checkbox v-model="o.servicesCheck" binary /> Every service that ran before still runs</label
      >
      <label class="check"
        ><Checkbox v-model="o.diagnosticsCheck" binary /> An assigned diagnostics set runs and passes</label
      >
    </fieldset>

    <fieldset class="group">
      <legend>After the update</legend>
      <div class="field">
        <label for="ro-reboot">Reboot</label>
        <Select
          v-model="o.reboot"
          input-id="ro-reboot"
          :options="reboots"
          option-label="label"
          option-value="value"
          size="small"
        />
      </div>
      <label v-if="os && o.reboot !== 'Never'" class="check"
        ><Checkbox v-model="o.onlyWhenNeeded" binary /> Only when the server needs one (/run/reboot-required)</label
      >
      <label v-if="o.reboot !== 'Never'" class="check"
        ><Checkbox v-model="o.checksAfterReboot" binary /> The checks again after the reboot</label
      >
      <small class="field-hint"
        >PNMT asks; the server decides when (its reboot settings), and PNMT can't force it. At the next allowed time,
        the others go on meanwhile; as soon as allowed, the wave waits for it.</small
      >
    </fieldset>

    <fieldset class="group">
      <legend>Problems</legend>
      <div class="field">
        <label for="ro-stop">Stop after</label>
        <span class="inline">
          <InputNumber v-model="o.stopAfter" input-id="ro-stop" :min="1" size="small" :invalid="!!err('stopAfter')" />
          <SelectButton
            v-model="o.stopAfterPercent"
            :options="[
              { label: 'failed servers', value: false },
              { label: '% of those done', value: true },
            ]"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            size="small"
          />
        </span>
      </div>
      <div class="field">
        <label for="ro-failure">Then</label>
        <Select
          v-model="o.onFailure"
          input-id="ro-failure"
          :options="failures"
          option-label="label"
          option-value="value"
          size="small"
        />
      </div>
      <div v-if="os" class="field">
        <label for="ro-warnings">A run with warnings</label>
        <Select
          v-model="o.warningsFail"
          input-id="ro-warnings"
          :options="warnings"
          option-label="label"
          option-value="value"
          size="small"
        />
      </div>
      <div class="field">
        <label for="ro-offline">Offline servers</label>
        <span class="inline">
          <Select
            v-model="o.offline"
            input-id="ro-offline"
            :options="offline"
            option-label="label"
            option-value="value"
            size="small"
          />
          <InputNumber
            v-if="o.offline === 'WaitHours'"
            v-model="o.offlineHours"
            :min="1"
            :max="168"
            size="small"
            suffix=" h"
            aria-label="Hours"
          />
        </span>
      </div>
      <label class="check"
        ><Checkbox v-model="o.retry" binary /> Failed servers once more when the rollout is resumed</label
      >
    </fieldset>

    <fieldset class="group">
      <legend>Quiet and reporting</legend>
      <label class="check"
        ><Checkbox v-model="o.quiet" binary /> No notifications for the server's sensor while it updates</label
      >
      <div v-if="o.quiet" class="field">
        <label for="ro-quiet">At most</label>
        <InputNumber v-model="o.quietMinutes" input-id="ro-quiet" :min="1" :max="1440" size="small" suffix=" min" />
      </div>
      <label class="check"
        ><Checkbox v-model="o.report" binary /> Report problems on the system sensor Rollouts (935, 435)</label
      >
      <small class="field-hint"
        >The events are still written; notification rules reach people through the system sensor.</small
      >
    </fieldset>

    <fieldset v-if="os" class="group">
      <legend>OS updates</legend>
      <SelectButton
        v-model="o.mode"
        :options="modes"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        size="small"
      />
      <small class="field-hint">{{
        o.mode === 'FullUpgrade'
          ? 'apt-get full-upgrade may remove packages (Proxmox VE needs it).'
          : 'apt-get upgrade --with-new-pkgs never removes a package.'
      }}</small>
      <label class="check"
        ><Checkbox v-model="o.listsFirst" binary /> apt-get update on each server just before its upgrade</label
      >
      <label v-if="o.mode === 'FullUpgrade'" class="check"
        ><Checkbox v-model="o.includeRemovals" binary /> Take servers whose upgrade would remove packages, with the
        removals shown in the preview</label
      >
    </fieldset>
  </div>
</template>

<style scoped>
.groups {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(19rem, 1fr));
  gap: var(--pnmt-space-3);
}

.group {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  margin: 0;
  padding: var(--pnmt-space-2) var(--pnmt-space-3) var(--pnmt-space-3);
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  min-width: 0;
}

legend {
  padding: 0 var(--pnmt-space-1);
  font-weight: 600;
}

.row {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--pnmt-space-2);
}

.inline {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.group :deep(.p-inputnumber-input) {
  width: 7rem;
}
</style>
