<script setup lang="ts">
import { computed } from 'vue'
import { severities, type ZabbixSeverity } from '@/shared/zabbix'
import ZabbixSeverityTag from '@/views/zabbix/ZabbixSeverityTag.vue'

/**
 * Zabbix's severities to show, any set of the six (docs/zabbix-open-problems-plan.md §6): a chip each, worst first, in Zabbix's colours.
 * Native checkboxes: Tab and Space. A chosen chip is outlined, its tag at full colour and with a check, so the choice isn't told by
 * colour alone. The last chosen chip can't be switched off, so a save never fails on it. The model is kept worst first.
 */
const model = defineModel<ZabbixSeverity[]>({ required: true })
defineProps<{
  /** The group's accessible name. */
  label: string
}>()

const chosen = computed(() => new Set(model.value))
const last = (s: ZabbixSeverity) => chosen.value.has(s) && chosen.value.size === 1

function toggle(s: ZabbixSeverity, on: boolean) {
  const next = new Set(chosen.value)
  if (on) next.add(s)
  else if (next.size > 1) next.delete(s)
  model.value = severities.filter((x) => next.has(x))
}
</script>

<template>
  <div class="chips" role="group" :aria-label="label">
    <label
      v-for="s in severities"
      :key="s"
      class="chip"
      :data-chosen="chosen.has(s) ? 'true' : 'false'"
      :data-test="`severity-${s}`"
      :title="last(s) ? 'At least one severity' : undefined"
    >
      <input
        type="checkbox"
        class="box"
        :checked="chosen.has(s)"
        :disabled="last(s)"
        @change="toggle(s, ($event.target as HTMLInputElement).checked)"
      />
      <ZabbixSeverityTag :severity="s" />
      <i class="pi pi-check check" aria-hidden="true" />
    </label>
  </div>
</template>

<style scoped>
.chips {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
}

.chip {
  position: relative;
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 3px 6px;
  border: 1px solid var(--pnmt-border);
  border-radius: 6px;
  cursor: pointer;
  user-select: none;
}

.chip[data-chosen='true'] {
  border-color: var(--pnmt-accent, #3b59a5);
  box-shadow: inset 0 0 0 1px var(--pnmt-accent, #3b59a5);
}

.chip[data-chosen='false'] :deep(.sev) {
  opacity: 0.4;
}

.chip:has(.box:focus-visible) {
  outline: 2px dashed var(--pnmt-accent, #3b59a5);
  outline-offset: 2px;
}

.chip:has(.box:disabled) {
  cursor: not-allowed;
}

.box {
  position: absolute;
  opacity: 0;
  width: 1px;
  height: 1px;
  margin: 0;
}

.check {
  font-size: 0.75em;
  visibility: hidden;
}

.chip[data-chosen='true'] .check {
  visibility: visible;
}
</style>
