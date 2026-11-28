<script setup lang="ts">
import Tag from 'primevue/tag'
import { computed } from 'vue'
import type { S } from '@/api/resources'
import CopyField from '@/components/CopyField.vue'
import { rebootRightsText, untilText } from './remoteFormat'

/**
 * *What this server allows PNMT* (docs/fix-run1-plan.md §5.5, panel 4), read only, as the hello reports it (§7, §8): reboots (allowed or
 * not, at any time or at its times and days, the next allowed time) and updates from PNMT (allowed or not), each with the config.yaml
 * line or the Windows window's tab that changes it on the server. Only the machine's admin changes them; PNMT can't.
 */
const props = defineProps<{ server: S['AgentServerDetail'] }>()
const remote = computed(() => props.server.remote ?? null)
const linux = computed(() => props.server.server.platform === 'Linux')
const reboot = computed(() => remote.value?.reboot ?? null)
const update = computed(() => remote.value?.update ?? null)
const rebootOn = computed(() => !!reboot.value?.rights?.allowed)
const next = computed(() => {
  const r = reboot.value
  if (!r?.nextText) return null
  const until = untilText(r.nextAt, Date.now())
  return `${r.nextText} server time${until ? `, ${until}` : ''}`
})
const where = computed(() =>
  linux.value
    ? 'in /etc/pnmt-agent/config.yaml, as root'
    : "in the PNMT Sensor window's Remote tab, as an administrator",
)
</script>

<template>
  <section class="panel" aria-labelledby="remote-title">
    <div id="remote-title" class="panel-header">What this server allows PNMT</div>
    <div class="panel-body">
      <p v-if="!remote" class="muted small none">Not announced yet: the agent names it when it connects.</p>
      <dl v-else class="facts">
        <dt>Reboots</dt>
        <dd class="stack">
          <span class="line">
            <Tag v-if="!reboot!.capable" value="agent too old" severity="secondary" />
            <Tag v-else :value="rebootOn ? 'allowed' : 'off'" :severity="rebootOn ? 'success' : 'secondary'" />
            <span v-if="reboot!.capable && rebootOn" class="small">{{ rebootRightsText(reboot!.rights) }}</span>
          </span>
          <span v-if="rebootOn && next" class="small muted">Next allowed time: {{ next }}</span>
          <span v-if="!reboot!.capable && reboot!.unavailable" class="small muted">{{ reboot!.unavailable }}</span>
          <span class="small muted">Changed on the server: {{ reboot!.allow }}.</span>
        </dd>
        <dt>Updates from PNMT</dt>
        <dd class="stack">
          <span class="line">
            <Tag v-if="!update!.capable" value="agent too old" severity="secondary" />
            <Tag
              v-else
              :value="update!.allowed ? 'allowed' : 'off'"
              :severity="update!.allowed ? 'success' : 'secondary'"
            />
            <span v-if="update!.capable && update!.allowed" class="small"
              >PNMT may update the agent, in a rollout (Admin → Servers → Rollouts).</span
            >
            <span v-else-if="update!.capable" class="small"
              >Off by default: only the server's admin switches it on.</span
            >
          </span>
          <span v-if="!update!.capable && update!.unavailable" class="small muted">{{ update!.unavailable }}</span>
          <span class="small muted">Changed on the server: {{ update!.allow }}.</span>
        </dd>
      </dl>
      <div v-if="remote && linux" class="lines">
        <CopyField value="pnmt-agent config reboot on" label="Allow reboots at 04:00" />
        <CopyField value="pnmt-agent config remote-update on" label="Allow updates from PNMT" />
      </div>
      <small class="field-hint"
        >PNMT asks; the machine decides. These settings are {{ where }}; PNMT can't change them.</small
      >
    </div>
  </section>
</template>

<style scoped>
.stack {
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.line {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.lines {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
  margin: var(--pnmt-space-3) 0 var(--pnmt-space-2);
}

.none {
  margin: 0;
}

.small {
  font-size: 0.857rem;
}
</style>
