<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Message from 'primevue/message'
import { computed, ref, watch } from 'vue'
import { api, keys, type S } from '@/api/resources'
import CopyField from '@/components/CopyField.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { useNow } from '@/composables/useNow'
import { useSession } from '@/stores/session'
import AcknowledgeDifferencesDialog from './AcknowledgeDifferencesDialog.vue'
import {
  acknowledgedDifferences,
  mayAcknowledge,
  modeLabel,
  openDifferences,
  rulesHint,
  scriptHasRules,
} from './mikrotikDraft'
import { connectionText, durationText, pollLabel } from './pollInterval'

/**
 * A router's Setup tab (docs/mikrotik-plan.md §11.1): the steps with their live state, the join
 * script (hidden until asked for: viewing it is audit-logged, and in the WireGuard modes it holds a
 * key), the host key with the router's identity, poll now, and the removal script. The join script's
 * options, and the differences acknowledged as intended (docs/mikrotik-join-options-plan.md §4). How it is
 * polled (docs/fix-run1-plan.md §6.1): how often, that each poll connects over SSH, the last one's duration and the next.
 */
const props = defineProps<{ sensor: S['SensorDetail']; canWrite: boolean; isAdmin: boolean }>()
const emit = defineEmits<{ edit: [] }>()
const queryClient = useQueryClient()
const { run, busy, ask } = useActions()
const session = useSession()

/** The network map (docs/network-map-plan.md §8.8): a scan of this router is Commands: Run, as a poll is. */
async function scan() {
  await run(() => api.network.startScan({ scope: 'Router', sensorId: props.sensor.id }), {
    success: 'Queued for a network scan: its result shows on the network map',
    failure: 'Not started',
    invalidate: [keys.network],
  })
}

const m = computed(() => props.sensor.mikrotik!)
const script = ref<S['MikrotikScript'] | null>(null)
const removal = ref<S['MikrotikScript'] | null>(null)
// The join script's options (§2): the router's own, those it was last shown with, until changed here.
const firewall = ref(true)
const removals = ref(true)
watch(
  () => props.sensor.id,
  () => {
    script.value = null
    removal.value = null
    firewall.value = m.value.scriptOptions.firewall
    removals.value = m.value.scriptOptions.removals
  },
  { immediate: true },
)
const hasRules = computed(() => scriptHasRules(m.value))
const took = computed(() => durationText(m.value.lastPollMilliseconds))
const now = useNow()
const nextDue = computed(() => !!m.value.nextPollAt && new Date(m.value.nextPollAt).getTime() <= now.value)
const open = computed(() => openDifferences(m.value.differences))
const acknowledged = computed(() => acknowledgedDifferences(m.value.differences))
const acknowledging = ref(false)

type Step = { key: string; label: string; state: 'done' | 'current' | 'todo' | 'failed'; detail?: string }
const steps = computed<Step[]>(() => {
  const s = m.value.setupState
  const wireGuard = m.value.mode !== 'DirectSsh'
  const ssh = m.value.mode !== 'WireGuardOnly'
  const list: Step[] = [
    {
      key: 'script',
      label: 'Paste the join script on the router',
      state: s === 'AwaitingRouter' ? 'current' : 'done',
      detail: s === 'AwaitingRouter' && m.value.lastError ? `The last try: ${m.value.lastError}` : undefined,
    },
  ]
  if (wireGuard) {
    const t = m.value.tunnel
    list.push({
      key: 'tunnel',
      label: 'Tunnel up',
      state: t?.up ? 'done' : s === 'AwaitingRouter' ? 'todo' : 'failed',
      detail: !t?.gatewayUp
        ? 'The WireGuard gateway is down.'
        : t?.up || !t?.latestHandshake
          ? undefined
          : 'No handshake lately.',
    })
  }
  if (ssh) {
    list.push({
      key: 'login',
      label: 'PNMTD logged in as pnmt',
      state: s === 'Ready' ? 'done' : s === 'NeedsAttention' ? 'failed' : 'todo',
      detail: s === 'NeedsAttention' ? (m.value.lastError ?? undefined) : undefined,
    })
  }
  list.push({ key: 'ready', label: 'Ready', state: s === 'Ready' ? 'done' : 'todo' })
  return list
})

/** Each view is audit-logged and keeps its options with the router, which changes what is compared: the detail follows. */
async function show() {
  const shown = await run(() => api.mikrotik.joinScript(props.sensor.id, options()), {
    failure: 'No join script',
    invalidate: [keys.sensor(props.sensor.id), keys.mikrotik],
  })
  if (shown) script.value = shown
}

/** Firewall rules only where the script has them; elsewhere the router's own stays as it is. */
const options = (): Partial<S['MikrotikScriptOptions']> =>
  hasRules.value ? { firewall: firewall.value, removals: removals.value } : { removals: removals.value }

/** A changed option while the script is shown: the script with it, another view (the panel says each is recorded). */
async function changed() {
  if (script.value) await show()
}

async function unacknowledge(d: S['MikrotikScriptDifference']) {
  if (
    !(await ask('Remove the acknowledgement?', `The warning comes back while the router differs: ${d.text}`, 'Remove'))
  )
    return
  const detail = await run(() => api.mikrotik.unacknowledgeDifference(props.sensor.id, d.id), {
    success: 'Acknowledgement removed',
    invalidate: [keys.mikrotik],
  })
  if (detail) queryClient.setQueryData(keys.sensor(props.sensor.id), { ...props.sensor, mikrotik: detail })
}

async function showRemoval() {
  removal.value =
    (await run(() => api.mikrotik.removalScript(props.sensor.id), { failure: 'No removal script' })) ?? null
}

function download(s: S['MikrotikScript']) {
  const url = URL.createObjectURL(new Blob([s.script], { type: 'text/plain' }))
  const a = document.createElement('a')
  a.href = url
  a.download = s.fileName
  a.click()
  URL.revokeObjectURL(url)
}

async function poll() {
  const detail = await run(() => api.mikrotik.poll(props.sensor.id), { failure: 'Not polled' })
  if (detail) {
    queryClient.setQueryData(keys.sensor(props.sensor.id), { ...props.sensor, mikrotik: detail })
    await queryClient.invalidateQueries({ queryKey: [...keys.sensor(props.sensor.id)] })
  }
}

async function regenerate() {
  const ok = await ask(
    'Regenerate the tunnel keys?',
    'Every copy of the join script stops working, and so does the router, until the new script is pasted on it. Use it when a script may have been copied.',
    'Regenerate',
  )
  if (!ok) return
  const detail = await run(() => api.mikrotik.regenerateKeys(props.sensor.id), {
    success: 'New tunnel keys: paste the new join script on the router',
    invalidate: [keys.sensor(props.sensor.id)],
  })
  if (detail) script.value = null
}

async function accept() {
  await run(() => api.mikrotik.acceptHostKey(props.sensor.id), {
    success: 'New host key accepted',
    invalidate: [keys.sensor(props.sensor.id)],
  })
}
</script>

<template>
  <div class="setup">
    <section class="panel" aria-labelledby="steps-title">
      <div id="steps-title" class="panel-header">
        Setup · {{ modeLabel(m.mode) }}
        <span class="spacer" />
        <Button v-if="canWrite" label="Edit settings…" icon="pi pi-sliders-h" size="small" text @click="emit('edit')" />
        <Button
          v-if="canWrite && m.mode !== 'WireGuardOnly'"
          label="Poll now"
          icon="pi pi-refresh"
          size="small"
          :loading="busy"
          @click="poll"
        />
        <Button
          v-if="canWrite && m.mode !== 'WireGuardOnly' && m.setupState === 'Ready'"
          label="Scan now"
          icon="pi pi-sync"
          size="small"
          severity="secondary"
          :disabled="busy"
          @click="scan"
        />
        <RouterLink
          v-if="session.can('NetworkMap', 'View')"
          :to="{ name: 'network-map', query: { focus: `router:${sensor.id}` } }"
          class="map-link"
          >Show on the network map</RouterLink
        >
      </div>
      <div class="panel-body">
        <ol class="steps">
          <li v-for="step in steps" :key="step.key" :class="step.state">
            <i
              :class="{
                'pi pi-check-circle': step.state === 'done',
                'pi pi-circle': step.state === 'todo',
                'pi pi-arrow-circle-right': step.state === 'current',
                'pi pi-times-circle': step.state === 'failed',
              }"
              aria-hidden="true"
            />
            <div>
              <div>{{ step.label }}</div>
              <small v-if="step.detail" class="muted">{{ step.detail }}</small>
            </div>
          </li>
        </ol>
        <p class="polling" aria-label="Polling">
          <i class="pi pi-sync" aria-hidden="true" />
          <span
            >{{ pollLabel(sensor.interval) }}. {{ connectionText(m.mode) }}.<template v-if="took">
              The last took {{ took }}.</template
            ><template v-if="nextDue"> The next is due.</template
            ><template v-else-if="m.nextPollAt"> Next <RelativeTime :value="m.nextPollAt" />.</template></span
          >
        </p>
        <Message v-if="open.length" severity="warn" :closable="false" size="small">
          <div>The router differs from its join script; paste the script again to apply it:</div>
          <ul class="differences">
            <li v-for="d in open" :key="d.id">{{ d.text }}</li>
          </ul>
          <Button
            v-if="canWrite"
            label="Acknowledge…"
            icon="pi pi-check"
            size="small"
            text
            class="acknowledge"
            @click="acknowledging = true"
          />
        </Message>
        <div v-if="acknowledged.length" class="acknowledged">
          <div class="muted small">Acknowledged differences</div>
          <ul>
            <li v-for="d in acknowledged" :key="d.id">
              <div>{{ d.text }}</div>
              <div class="small muted">
                Acknowledged<template v-if="d.acknowledgement!.byName"> by {{ d.acknowledgement!.byName }}</template
                >{{ ' ' }}<RelativeTime :value="d.acknowledgement!.at" />:
                <span class="reason">{{ d.acknowledgement!.reason }}</span>
              </div>
              <Button
                v-if="canWrite && mayAcknowledge(d, isAdmin)"
                label="Remove acknowledgement"
                size="small"
                text
                severity="secondary"
                @click="unacknowledge(d)"
              />
            </li>
          </ul>
        </div>
      </div>
    </section>
    <AcknowledgeDifferencesDialog v-model:visible="acknowledging" :sensor="sensor" :is-admin="isAdmin" />

    <section v-if="canWrite" class="panel" aria-labelledby="script-title">
      <div id="script-title" class="panel-header">Join script</div>
      <div class="panel-body script-body">
        <p class="text">
          Paste it into a terminal on the router (WinBox, WebFig or SSH) while signed in as an admin, or upload
          <code>pnmt-join.rsc</code> and run <code>/import file-name=pnmt-join.rsc</code>. It creates the user pnmt,
          which may read but not change anything, and can be pasted again: it replaces what it created before.
        </p>
        <div class="options">
          <template v-if="hasRules">
            <div class="option">
              <Checkbox v-model="firewall" input-id="join-firewall" binary @update:model-value="changed" />
              <label for="join-firewall">Firewall rules</label>
            </div>
            <small v-if="firewall" class="muted hint">{{ rulesHint(m) }}</small>
            <Message v-else severity="warn" :closable="false" size="small" class="hint">
              The script leaves the filter list alone: it adds, removes and moves no rule, and shows the rules as
              comments. Allow what PNMT needs yourself; the Setup tab no longer compares the firewall.
            </Message>
          </template>
          <div class="option">
            <Checkbox v-model="removals" input-id="join-removals" binary @update:model-value="changed" />
            <label for="join-removals">Remove what an earlier script created</label>
          </div>
          <small v-if="removals" class="muted hint"
            >Pasting it again replaces what PNMT created (comment pnmt:…).</small
          >
          <Message v-else severity="info" :closable="false" size="small" class="hint">
            The script removes nothing: it adds what is missing and updates what is there. What it no longer needs stays
            on the router, and the Setup tab lists it.
          </Message>
        </div>
        <Button v-if="!script" label="Show join script" icon="pi pi-eye" :loading="busy" @click="show" />
        <template v-else>
          <pre class="script" aria-label="Join script">{{ script.script }}</pre>
          <div class="buttons">
            <CopyField :value="script.script" label="Join script" display="Copy the whole script" />
            <Button
              label="Download .rsc"
              icon="pi pi-download"
              size="small"
              severity="secondary"
              @click="download(script)"
            />
          </div>
          <Message v-for="n in script.notes" :key="n" severity="info" :closable="false" size="small">{{ n }}</Message>
          <small class="muted">Every view of a join script is recorded in the audit log.</small>
        </template>
      </div>
    </section>

    <section v-if="m.tunnel" class="panel" aria-labelledby="tunnel-title">
      <div id="tunnel-title" class="panel-header">
        Tunnel
        <span class="spacer" />
        <Button
          v-if="canWrite"
          label="Regenerate keys…"
          icon="pi pi-refresh"
          size="small"
          text
          severity="danger"
          @click="regenerate"
        />
      </div>
      <dl class="panel-body facts">
        <dt>Address</dt>
        <dd class="mono">{{ m.tunnel.address }}</dd>
        <dt>Handshake</dt>
        <dd>
          <RelativeTime v-if="m.tunnel.latestHandshake" :value="m.tunnel.latestHandshake" />
          <span v-else class="muted">none yet</span>
          <span v-if="!m.tunnel.gatewayUp" class="bad"> · the gateway is down</span>
        </dd>
        <dt>From</dt>
        <dd class="mono">{{ m.tunnel.endpoint ?? '–' }}</dd>
        <dt>Public key</dt>
        <dd class="mono">{{ m.tunnel.publicKey }}</dd>
        <dt>Keys made</dt>
        <dd><RelativeTime :value="m.tunnel.keysCreatedAt" /></dd>
      </dl>
    </section>

    <section class="panel" aria-labelledby="hostkey-title">
      <div id="hostkey-title" class="panel-header">The router PNMTD talks to</div>
      <dl class="panel-body facts">
        <dt>Identity</dt>
        <dd>{{ m.identity ?? '–' }}</dd>
        <dt>Model</dt>
        <dd>{{ m.model ?? m.boardName ?? '–' }}</dd>
        <dt>Serial number</dt>
        <dd class="mono">{{ m.serialNumber ?? '–' }}</dd>
        <dt>Host key</dt>
        <dd>
          <template v-if="m.hostKey">
            <span class="mono">{{ m.hostKey.type }} SHA256:{{ m.hostKey.fingerprint }}</span>
            <div class="muted small">pinned <RelativeTime :value="m.hostKey.at" /> at the first login</div>
          </template>
          <span v-else class="muted">pinned at the first login</span>
        </dd>
        <template v-if="m.pendingHostKey">
          <dt>Presented instead</dt>
          <dd>
            <span class="mono bad">{{ m.pendingHostKey.type }} SHA256:{{ m.pendingHostKey.fingerprint }}</span>
            <div class="muted small">
              seen <RelativeTime :value="m.pendingHostKey.at" />. PNMTD refuses to log in until an Admin accepts it, for
              example after the router was replaced or reinstalled.
            </div>
            <Button
              v-if="isAdmin"
              label="Accept the new host key"
              icon="pi pi-check"
              size="small"
              severity="danger"
              class="accept"
              @click="accept"
            />
          </dd>
        </template>
      </dl>
    </section>

    <section v-if="canWrite" class="panel" aria-labelledby="removal-title">
      <div id="removal-title" class="panel-header">Removing PNMT from the router</div>
      <div class="panel-body script-body">
        <p class="text">
          Deleting the sensor stops PNMTD, but what the join script created stays on the router: PNMTD may not change
          it. The removal script takes it away.
        </p>
        <Button
          v-if="!removal"
          label="Show removal script"
          icon="pi pi-eye"
          severity="secondary"
          @click="showRemoval"
        />
        <template v-else>
          <pre class="script" aria-label="Removal script">{{ removal.script }}</pre>
          <div class="buttons">
            <CopyField :value="removal.script" label="Removal script" display="Copy the whole script" />
            <Button
              label="Download .rsc"
              icon="pi pi-download"
              size="small"
              severity="secondary"
              @click="download(removal)"
            />
          </div>
        </template>
      </div>
    </section>
  </div>
</template>

<style scoped>
.map-link {
  font-size: 0.857rem;
  margin-left: var(--pnmt-space-2);
}

.setup {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.panel-header {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.spacer {
  flex: 1;
}

.steps {
  list-style: none;
  margin: 0 0 var(--pnmt-space-3);
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2) var(--pnmt-space-6);
}

.polling {
  margin: 0 0 var(--pnmt-space-3);
  display: flex;
  align-items: baseline;
  gap: var(--pnmt-space-2);
  color: var(--pnmt-muted);
  font-size: 0.857rem;
}

.steps li {
  display: flex;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
}

.steps .done i {
  color: var(--pnmt-ok);
}

.steps .current i {
  color: var(--pnmt-warn);
}

.steps .failed i {
  color: var(--pnmt-fail);
}

.steps .todo {
  color: var(--pnmt-muted);
}

.differences {
  margin: var(--pnmt-space-1) 0 0;
  padding-left: var(--pnmt-space-4);
}

.acknowledge {
  margin-top: var(--pnmt-space-1);
}

.acknowledged {
  margin-top: var(--pnmt-space-2);
}

.acknowledged ul {
  list-style: none;
  margin: var(--pnmt-space-1) 0 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.acknowledged li {
  color: var(--pnmt-muted);
}

.reason {
  white-space: pre-wrap;
}

.options {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  width: 100%;
}

.option {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.hint {
  margin-left: calc(1.25rem + var(--pnmt-space-2));
}

.script-body {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  align-items: flex-start;
}

.text {
  margin: 0;
}

.script {
  width: 100%;
  max-height: 24rem;
  overflow: auto;
  margin: 0;
  padding: var(--pnmt-space-2);
  font-family: var(--pnmt-mono);
  font-size: 0.857rem;
  background: var(--pnmt-bg);
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  white-space: pre;
}

.buttons {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.mono {
  font-family: var(--pnmt-mono);
  overflow-wrap: anywhere;
}

.small {
  font-size: 0.857rem;
}

.bad {
  color: var(--pnmt-fail);
}

.accept {
  margin-top: var(--pnmt-space-2);
}
</style>
