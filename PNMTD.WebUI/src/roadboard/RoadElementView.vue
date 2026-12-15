<script setup lang="ts">
import { computed, defineAsyncComponent } from 'vue'
import { severityLabel, type ZabbixSeverity } from '@/shared/zabbix'
import type { RoadElementData } from './types'
import { ago, time } from './format'
import RoadStatusLine from './RoadStatusLine.vue'

// One element of page 1 (docs/roadboard-plan.md §7.1): a number, a colour and a word; never a detail.
// Markdown's parser is loaded with the first text, not with the app (the service worker keeps it for offline use).
const RoadMarkdown = defineAsyncComponent(() => import('./RoadMarkdown.vue'))
const props = defineProps<{ element: RoadElementData; timeZone: string; half?: boolean; stale?: boolean }>()

const e = computed(() => props.element)
const unavailable = computed(() => e.value.state === 'Unavailable')
const sevColour: Record<ZabbixSeverity, string> = {
  Disaster: 'var(--road-sev-5)',
  High: 'var(--road-sev-4)',
  Average: 'var(--road-sev-3)',
  Warning: 'var(--road-sev-2)',
  Information: 'var(--road-sev-1)',
  NotClassified: 'var(--road-sev-0)',
}
const byHosts = computed(() => e.value.count?.by === 'Hosts')
const count = computed(() => (byHosts.value ? e.value.count?.hosts : e.value.count?.sensors) ?? 0)
const tone = computed(() => {
  if (props.stale) return ''
  if (e.value.type === 'Errors') return count.value > 0 ? 'fail' : 'ok'
  if (e.value.type === 'Warnings') return count.value > 0 ? 'warn' : 'ok'
  if (e.value.type === 'Zabbix') {
    const worst = e.value.zabbix?.worst
    return !worst ? 'ok' : worst === 'Disaster' || worst === 'High' ? 'fail' : 'warn'
  }
  return ''
})
const label = computed(() => {
  const n = count.value
  const what = byHosts.value ? (n === 1 ? 'host' : 'hosts') : n === 1 ? 'sensor' : 'sensors'
  if (e.value.type === 'Errors')
    return n === 0 ? '✓ Nothing failing' : `● ${what} ${byHosts.value ? 'with a failing sensor' : 'failing'}`
  if (e.value.type === 'Warnings')
    return n === 0 ? '✓ No warnings' : `▲ ${what} ${byHosts.value ? 'with a warning' : 'in warning'}`
  return ''
})
const hosts = computed(() => {
  if (count.value === 0) return ''
  if (byHosts.value) {
    const s = e.value.count?.sensors ?? 0
    return `(${s} ${s === 1 ? 'sensor' : 'sensors'})`
  }
  const h = e.value.count?.hosts ?? 0
  return `on ${h} ${h === 1 ? 'host' : 'hosts'}`
})
// The overall state as the dashboard's Cookie card words it (cookieFormat.ts, not imported: it is the main app's).
const overallLabel = computed(
  () =>
    ({ AllFine: 'All fine', Info: 'Info', Warning: 'Warning', Alert: 'Alert' })[e.value.coffee?.state ?? ''] ??
    e.value.coffee?.state,
)
const overallTone = computed(
  () => ({ AllFine: 'ok', Info: 'info', Warning: 'warn', Alert: 'fail' })[e.value.coffee?.state ?? ''] ?? '',
)
const dutyNames = computed(() => (e.value.onDuty?.people ?? []).filter((p) => !p.deputy).map((p) => p.name ?? '?'))
const deputies = computed(() => (e.value.onDuty?.people ?? []).filter((p) => p.deputy).map((p) => p.name ?? '?'))
</script>

<template>
  <RoadStatusLine v-if="e.type === 'StatusLine' && e.status?.text" :status="e.status" :time-zone="timeZone" />
  <section v-else class="road-card" :class="[`t-${e.type}`, { half, dim: unavailable || stale }]" :aria-label="e.title">
    <h2 v-if="e.type !== 'Text' || e.title">{{ e.title }}</h2>
    <template v-if="e.type === 'Errors' || e.type === 'Warnings'">
      <div class="road-big" :class="tone" :aria-label="`${e.title}: ${count} ${hosts}`">{{ count }}</div>
      <div class="road-sub">
        {{ label }} <span v-if="hosts">{{ hosts }}</span>
      </div>
    </template>
    <template v-else-if="e.type === 'Zabbix' && e.zabbix">
      <div class="road-big" :class="tone" :aria-label="`Zabbix: ${e.zabbix.total} open problems`">
        {{ e.zabbix.total }}
      </div>
      <div class="road-sub">{{ e.zabbix.total === 0 ? '✓ No open problems' : 'open problems' }}</div>
      <div v-if="e.zabbix.total > 0" class="road-sevs">
        <span v-for="s in e.zabbix.severities.filter((x) => x.count > 0)" :key="s.severity" class="road-sev">
          <span class="dot" :style="{ background: sevColour[s.severity] }" aria-hidden="true" />{{
            severityLabel(s.severity)
          }}
          <b>{{ s.count }}</b>
        </span>
      </div>
    </template>
    <template v-else-if="e.type === 'Redmine' && e.tiles">
      <div class="road-tiles">
        <div
          v-for="t in e.tiles"
          :key="t.tile"
          class="road-tile"
          :class="t.tone"
          :aria-label="`${t.label}: ${t.value}`"
        >
          <div class="n">{{ t.value }}</div>
          <div class="l">
            {{ t.label
            }}<template v-if="t.yesterday !== null && t.yesterday !== undefined"> · yest. {{ t.yesterday }}</template>
          </div>
        </div>
      </div>
    </template>
    <template v-else-if="e.type === 'OnDuty' && e.onDuty">
      <div v-if="e.onDuty.closed" class="road-sub">Closed today</div>
      <template v-else>
        <div class="road-big" style="font-size: 1.5rem">{{ dutyNames.join(', ') || 'Nobody' }}</div>
        <div v-if="deputies.length" class="road-sub">Fallback: {{ deputies.join(', ') }}</div>
      </template>
    </template>
    <template v-else-if="e.type === 'Uplink' && e.uplink">
      <div class="road-big" :class="e.uplink.up ? 'ok' : 'fail'" style="font-size: 1.75rem">
        {{ e.uplink.up ? '✓ Up' : '● Down' }}
      </div>
      <div v-if="!e.uplink.up && e.uplink.since" class="road-sub">since {{ time(e.uplink.since, timeZone) }}</div>
    </template>
    <!-- The hosts with errors, as the dashboard lists them (§7.1). -->
    <template v-else-if="e.type === 'Problems' && e.hosts">
      <p v-if="e.hosts.length === 0" class="road-sub ok-text">✓ Nothing failing</p>
      <ul v-else class="road-problems">
        <li v-for="h in e.hosts" :key="h.name">
          <div class="host">{{ h.name }}</div>
          <ul>
            <li v-for="x in h.sensors" :key="x.name" :class="x.state">
              <span class="state" :aria-label="x.state">{{ x.state === 'Failing' ? '●' : '▲' }}</span>
              <span class="name">{{ x.name }}</span>
              <span v-if="x.since" class="since">{{ ago(x.since) }}</span>
              <span v-if="x.message" class="message">{{ x.message }}</span>
            </li>
          </ul>
        </li>
      </ul>
    </template>
    <!-- Cookie's and Seraph's words, as on the dashboard (§7.1). -->
    <template v-else-if="e.type === 'Cookie' && e.coffee">
      <p v-if="e.coffee.cookie" class="road-says">
        <span class="who">✨ Cookie</span> <q>{{ e.coffee.cookie }}</q>
      </p>
      <p v-if="e.coffee.seraph" class="road-says">
        <span class="who">🛡 Seraph</span> <q>{{ e.coffee.seraph }}</q>
      </p>
      <p class="road-overall">
        <span class="road-pill" :class="overallTone">{{ overallLabel }}</span>
        <span v-if="e.coffee.reason">{{ e.coffee.reason }}</span>
      </p>
    </template>
    <RoadMarkdown v-else-if="e.type === 'Text' && e.markdown" :markdown="e.markdown" />
    <div v-if="e.message" class="road-note">{{ e.message }}</div>
  </section>
</template>
