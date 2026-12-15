<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watchEffect } from 'vue'
import { designOf } from '@/design/catalogue'
import LogoMark from '@/components/LogoMark.vue'
import { roadVariables } from '@/roadboard/designs'
import RoadStatusPage from '@/roadboard/RoadStatusPage.vue'
import { time, zoneNote } from '@/roadboard/format'
import { go, poll, road, start } from './state'
import { canInstall, isIos, standalone } from './install'
import { prefs, savePrefs } from './storage'
import ConnectPage from './ConnectPage.vue'
import UnconnectedPage from './UnconnectedPage.vue'
import LockScreen from './LockScreen.vue'
import InfoPage from './InfoPage.vue'
import DevicesPage from './DevicesPage.vue'
import LockSettings from './LockSettings.vue'
import PlanPage from './PlanPage.vue'
import StoredPage from './StoredPage.vue'
import MessagePage from './MessagePage.vue'

// The roadboard app (docs/roadboard-plan.md §10, §11): the last data at once, a bar when PNMT doesn't answer, the lock in front.
const now = ref(Date.now())
let tick: ReturnType<typeof setInterval> | null = null
onMounted(() => {
  start()
  tick = setInterval(() => (now.value = Date.now()), 15_000)
})
onUnmounted(() => {
  if (tick) clearInterval(tick)
})

const view = computed(() => road.view)
const zone = computed(() => view.value?.timeZone ?? 'UTC')
/** Old after three polls without an answer (§10.4): dimmed, and never green. */
const stale = computed(
  () => !road.online && road.viewAt !== null && now.value - road.viewAt > 3 * (view.value?.refreshSeconds ?? 60) * 1000,
)
const worst = computed(() => {
  const elements = view.value?.elements ?? []
  if (stale.value || !road.online) return '⚪'
  if (elements.some((e) => e.type === 'Errors' && (e.count?.sensors ?? 0) > 0)) return '🔴'
  if (
    elements.some(
      (e) =>
        (e.type === 'Warnings' && (e.count?.sensors ?? 0) > 0) || (e.type === 'Zabbix' && (e.zabbix?.total ?? 0) > 0),
    )
  )
    return '🟡'
  return '🟢'
})
/** The design this browser chose (§11.1): its variables on the app, its page colour behind it and in the phone's status bar. */
const designStyle = computed(() => roadVariables(designOf(road.design)))
watchEffect(() => {
  const d = designOf(road.design)
  document.body.style.background = d ? d.page.bg : ''
  document.documentElement.style.background = d ? d.page.bg : ''
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', d ? d.bar.bg : '#3b59a5')
})

/** The tab's and the switcher's title carries the worst colour (§7.3). */
watchEffect(() => {
  document.title = `${view.value ? worst.value + ' ' : ''}${view.value?.title ?? 'PNMT'} Roadboard`
})
function back() {
  if (history.length > 1) history.back()
  else go('status', true)
}
const showInstallHint = computed(
  () => road.justConnected && !standalone() && !prefs().installHint && (canInstall.value || isIos()),
)
function hideInstallHint() {
  savePrefs({ installHint: true })
  road.justConnected = false
}
const lockedView = computed(() => road.locked && road.phase === 'app' && !road.lockRequired)
</script>

<template>
  <div
    class="road road-app"
    :class="{
      'with-tabs': !lockedView && view?.planTab,
      // The plan fills the screen and its table scrolls inside, so its header row stays in view (§9.2).
      fit:
        (road.phase === 'app' || road.phase === 'start') &&
        !lockedView &&
        road.page === 'plan' &&
        view?.planTab &&
        !road.lockRequired,
    }"
    :style="designStyle"
  >
    <ConnectPage v-if="road.phase === 'connect'" />
    <UnconnectedPage v-else-if="road.phase === 'unconnected'" />
    <div v-else-if="road.phase === 'message' && road.message" class="road-center">
      <h1>{{ road.message.title }}</h1>
      <p>{{ road.message.text }}</p>
    </div>
    <template v-else>
      <div class="road-top">
        <header class="road-header">
          <button
            v-if="road.page !== 'status' && road.page !== 'plan'"
            class="road-icon"
            aria-label="Back"
            @click="back"
          >
            ←
          </button>
          <div class="road-title">
            <!-- The logo as the main app shows it: the mark and the wordmark (§11.1). -->
            <span class="road-brand"><LogoMark :size="26" /><span class="road-wordmark">PNMT</span></span>
            <span v-if="view?.title && view.title !== 'PNMT'" class="road-muted road-instance">{{
              view.title.replace(/^PNMT · /, '')
            }}</span>
            <span v-if="road.viewAt" class="road-muted">
              {{ time(road.viewAt, zone) }}<template v-if="zoneNote(zone)"> {{ zoneNote(zone) }}</template>
            </span>
          </div>
          <!-- Who this device acts as: the plan's code, else the username (§5.6). -->
          <span
            v-if="view && !lockedView"
            class="road-me"
            :title="`Signed in as ${view.person}`"
            :aria-label="`Signed in as ${view.person}`"
            >{{ view.personCode }}</span
          >
          <button
            v-if="!lockedView"
            class="road-icon"
            aria-label="Info & settings"
            :aria-current="road.page === 'info'"
            @click="go('info')"
          >
            ⓘ
          </button>
        </header>
        <button v-if="!road.online" class="road-bar" @click="poll()">
          ⚠ No connection<template v-if="road.viewAt"> · data {{ time(road.viewAt, zone) }}</template>
          <template v-else> · no data yet</template>
        </button>
        <nav
          v-if="!lockedView && view?.planTab && (road.page === 'status' || road.page === 'plan')"
          class="road-tabs"
          role="tablist"
        >
          <button role="tab" :aria-selected="road.page === 'status'" @click="go('status')">● Status</button>
          <button role="tab" :aria-selected="road.page === 'plan'" @click="go('plan')">▦ Plan</button>
        </nav>
      </div>
      <LockScreen v-if="lockedView" />
      <main v-else class="road-main">
        <div v-if="road.message" class="road-message">
          <strong>{{ road.message.title }}</strong>
          <p>{{ road.message.text }}</p>
        </div>
        <LockSettings v-if="road.page === 'lock' || road.lockRequired" />
        <InfoPage v-else-if="road.page === 'info'" />
        <DevicesPage v-else-if="road.page === 'devices'" />
        <StoredPage v-else-if="road.page === 'stored'" />
        <MessagePage v-else-if="road.page === 'message'" />
        <PlanPage v-else-if="road.page === 'plan' && view?.planTab" />
        <template v-else>
          <div v-if="showInstallHint" class="road-card road-install">
            <strong>Install the app</strong>
            <p v-if="isIos()">Tap <b>Share</b> → <b>Add to Home Screen</b>. It opens without the link from then on.</p>
            <p v-else>It opens from your home screen, without the link.</p>
            <div class="road-row">
              <button v-if="canInstall" class="road-button primary" @click="go('info')">Install</button>
              <button class="road-button" @click="hideInstallHint">Not now</button>
            </div>
          </div>
          <RoadStatusPage v-if="view" :elements="view.elements" :time-zone="zone" :stale="stale" />
          <p v-else class="road-empty">{{ road.online ? 'Loading…' : 'No data yet.' }}</p>
          <!-- A message to a board, when the admin allows it (§8.4). -->
          <div v-if="view?.messaging" class="road-row road-actions">
            <button class="road-button" @click="go('message')">✉ Message to a board</button>
          </div>
        </template>
      </main>
    </template>
    <div v-if="road.covered" class="road-cover" aria-hidden="true">PNMT</div>
  </div>
</template>
