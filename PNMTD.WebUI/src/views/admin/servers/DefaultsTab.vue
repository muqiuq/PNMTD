<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import ProgressSpinner from 'primevue/progressspinner'
import { computed, ref, watch } from 'vue'
import { api, keys, type S } from '@/api/resources'
import ErrorState from '@/components/ErrorState.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import ServerConditionsForm from '@/views/sensors/agent/ServerConditionsForm.vue'
import ServerLoginsForm from '@/views/sensors/agent/ServerLoginsForm.vue'
import { fullSettings, type AlarmSettings } from '@/views/sensors/agent/serverSettings'
import ApplyDefaultsDialog from './ApplyDefaultsDialog.vue'
import { platforms } from './agentFormat'

/**
 * Admin → Servers → Defaults (docs/fix-run1-plan.md §5.7): one column per platform with the conditions and login warnings as a
 * server's Settings tab shows them, and for Linux the OS update switches. A joining server gets its platform's, copied; *Apply to
 * existing servers…* sets them on servers that joined, after a preview. Servers: Manage.
 */
const queryClient = useQueryClient()
const query = useQuery({ queryKey: keys.agentDefaults, queryFn: api.agents.defaults })
const byPlatform = computed(() => new Map((query.data.value ?? []).map((d) => [d.platform, d])))
const settingsOf = (platform: S['AgentPlatform']) => fullSettings(byPlatform.value.get(platform)?.alarms)

// The OS update switches (Linux), a draft of their own: the query's data is read only.
const os = ref({ osUpdatesEnabled: true, highRiskEvents: true, updateFailedEvents: true })
watch(
  () => byPlatform.value.get('Linux'),
  (d) => {
    if (d)
      os.value = {
        osUpdatesEnabled: d.osUpdatesEnabled,
        highRiskEvents: d.highRiskEvents,
        updateFailedEvents: d.updateFailedEvents,
      }
  },
  { immediate: true },
)
const osDirty = computed(() => {
  const d = byPlatform.value.get('Linux')
  return (
    !!d &&
    (d.osUpdatesEnabled !== os.value.osUpdatesEnabled ||
      d.highRiskEvents !== os.value.highRiskEvents ||
      d.updateFailedEvents !== os.value.updateFailedEvents)
  )
})

const { run, busy } = useActions()
async function save(platform: S['AgentPlatform'], alarms: AlarmSettings) {
  const d = byPlatform.value.get(platform)
  const switches =
    platform === 'Linux'
      ? os.value
      : {
          osUpdatesEnabled: d?.osUpdatesEnabled ?? true,
          highRiskEvents: d?.highRiskEvents ?? true,
          updateFailedEvents: d?.updateFailedEvents ?? true,
        }
  const saved = await run(() => api.agents.saveDefaults(platform, { alarms, ...switches }), { success: 'Saved' })
  if (saved) await queryClient.invalidateQueries({ queryKey: [...keys.agentDefaults] })
}
const applying = ref<S['AgentPlatform'] | null>(null)
</script>

<template>
  <div class="tab">
    <p class="muted intro">
      A server that joins gets its platform's settings below, copied; afterwards they are its own, on its Settings tab.
      <i>Apply to existing servers…</i> sets them on servers that joined, after a preview.
    </p>
    <ErrorState v-if="query.isError.value" :error="query.error.value" what="the defaults" @retry="query.refetch()" />
    <div v-else-if="!query.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <div v-else class="columns">
      <div v-for="platform in platforms" :key="platform" class="column">
        <div class="column-head">
          <h2>{{ platform }} servers</h2>
          <span v-if="byPlatform.get(platform)?.changedAt" class="muted small"
            >changed <RelativeTime :value="byPlatform.get(platform)!.changedAt" /> by
            {{ byPlatform.get(platform)!.changedByName ?? 'someone' }}</span
          >
          <span class="spacer" />
          <Button
            label="Apply to existing servers…"
            icon="pi pi-replay"
            size="small"
            severity="secondary"
            @click="applying = platform"
          />
        </div>
        <ServerConditionsForm
          :platform="platform"
          :settings="settingsOf(platform)"
          :readonly="false"
          :busy="busy"
          :os="
            platform === 'Linux'
              ? {
                  enabled: os.osUpdatesEnabled,
                  highRiskEvents: os.highRiskEvents,
                  updateFailedEvents: os.updateFailedEvents,
                }
              : null
          "
          @save="(s) => save(platform, s)"
        />
        <ServerLoginsForm
          :platform="platform"
          :settings="settingsOf(platform)"
          :readonly="false"
          :busy="busy"
          @save="(s) => save(platform, s)"
        />
        <section v-if="platform === 'Linux'" class="panel" aria-labelledby="defaults-os-title">
          <div id="defaults-os-title" class="panel-header">OS updates</div>
          <form class="panel-body form" @submit.prevent="save('Linux', settingsOf('Linux'))">
            <label class="check"
              ><Checkbox v-model="os.osUpdatesEnabled" binary /> OS updates on the server: the daily apt-get update, and
              the buttons</label
            >
            <label class="check"
              ><Checkbox v-model="os.highRiskEvents" binary /> 466 while a pending update fixes a high-risk
              vulnerability</label
            >
            <label class="check"
              ><Checkbox v-model="os.updateFailedEvents" binary /> 467 for a failed upgrade, interrupted dpkg, or lists
              not refreshed for days</label
            >
            <small class="field-hint">What the server's config.yaml allows still decides on the server.</small>
            <div class="form-actions">
              <Button type="submit" label="Save" size="small" :disabled="!osDirty" :loading="busy" />
            </div>
          </form>
        </section>
      </div>
    </div>
    <ApplyDefaultsDialog
      v-if="applying"
      :platform="applying"
      :visible="applying !== null"
      @update:visible="(v: boolean) => !v && (applying = null)"
    />
  </div>
</template>

<style scoped>
.tab {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.intro {
  margin: 0;
}

.columns {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(34rem, 1fr));
  gap: var(--pnmt-space-4);
  align-items: start;
}

.column {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
  min-width: 0;
}

.column-head {
  display: flex;
  align-items: baseline;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
}

.column-head h2 {
  margin: 0;
  font-size: 1.143rem;
}

.spacer {
  flex: 1;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-4);
}

.small {
  font-size: 0.857rem;
}
</style>
