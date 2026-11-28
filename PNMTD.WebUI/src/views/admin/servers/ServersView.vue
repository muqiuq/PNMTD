<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useSession } from '@/stores/session'
import AdvisoriesTab from './AdvisoriesTab.vue'
import AgentLogTab from './AgentLogTab.vue'
import DefaultsTab from './DefaultsTab.vue'
import DownloadTab from './DownloadTab.vue'
import RolloutsTab from './RolloutsTab.vue'
import RolloutStrip from './rollouts/RolloutStrip.vue'
import RunAsTab from './RunAsTab.vue'
import ScriptsTab from './ScriptsTab.vue'
import ServersTab from './ServersTab.vue'
import TokensTab from './TokensTab.vue'
import VersionsTab from './VersionsTab.vue'

/**
 * Admin → Servers (docs/linux-sensor-plan.md §11.1; Admin → Windows servers before L1, docs/windows-sensor-plan.md §10.1):
 * the fleet of both platforms, the join tokens, the scripts, Windows' run-as accounts, the agent's downloads, the agents'
 * versions (docs/agent-update-plan.md §8.1), the OS advisories' sources and texts (docs/linux-os-updates-plan.md §10.4), the
 * defaults for servers that join (docs/fix-run1-plan.md §5.7), the rollouts (§8.4.3; with the strip while one runs) and every agent's
 * log. Servers: Manage; the rollouts alone also for Servers: Run, whose OS-update rollouts they are.
 */
const route = useRoute()
const session = useSession()
const manage = computed(() => session.can('Servers', 'Manage'))
const tab = computed(() =>
  route.name === 'servers-rollouts' || !manage.value
    ? 'rollouts'
    : typeof route.params.tab === 'string' && route.params.tab
      ? route.params.tab
      : 'servers',
)
const all = [
  { key: 'servers', label: 'Servers', icon: 'pi pi-server', to: { name: 'servers', params: { tab: 'servers' } } },
  { key: 'tokens', label: 'Join tokens', icon: 'pi pi-key', to: { name: 'servers', params: { tab: 'tokens' } } },
  { key: 'scripts', label: 'Scripts', icon: 'pi pi-code', to: { name: 'servers', params: { tab: 'scripts' } } },
  { key: 'run-as', label: 'Run-as accounts', icon: 'pi pi-user', to: { name: 'servers', params: { tab: 'run-as' } } },
  { key: 'download', label: 'Download', icon: 'pi pi-download', to: { name: 'servers', params: { tab: 'download' } } },
  { key: 'versions', label: 'Versions', icon: 'pi pi-box', to: { name: 'servers', params: { tab: 'versions' } } },
  {
    key: 'advisories',
    label: 'Advisories',
    icon: 'pi pi-shield',
    to: { name: 'servers', params: { tab: 'advisories' } },
  },
  { key: 'defaults', label: 'Defaults', icon: 'pi pi-sliders-h', to: { name: 'servers', params: { tab: 'defaults' } } },
  { key: 'rollouts', label: 'Rollouts', icon: 'pi pi-forward', to: { name: 'servers-rollouts' } },
  { key: 'log', label: 'Agent log', icon: 'pi pi-history', to: { name: 'servers', params: { tab: 'log' } } },
]
const tabs = computed(() => (manage.value ? all : all.filter((t) => t.key === 'rollouts')))
</script>

<template>
  <div class="page">
    <PageHeader title="Servers" />
    <RolloutStrip />
    <TabNav :items="tabs" :active="tab" label="Servers" />
    <TokensTab v-if="tab === 'tokens'" />
    <ScriptsTab v-else-if="tab === 'scripts'" />
    <RunAsTab v-else-if="tab === 'run-as'" />
    <DownloadTab v-else-if="tab === 'download'" />
    <VersionsTab v-else-if="tab === 'versions'" />
    <AdvisoriesTab v-else-if="tab === 'advisories'" />
    <DefaultsTab v-else-if="tab === 'defaults'" />
    <AgentLogTab v-else-if="tab === 'log'" />
    <RolloutsTab v-else-if="tab === 'rollouts'" />
    <ServersTab v-else />
  </div>
</template>
