<script setup lang="ts">
import Button from 'primevue/button'
import Tag from 'primevue/tag'
import { computed, ref, toRef } from 'vue'
import { api } from '@/api/resources'
import CodeTag from '@/components/CodeTag.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { useStatusCodes } from '@/composables/useLookups'
import { useSession } from '@/stores/session'
import AcknowledgeDialog from '../acknowledge/AcknowledgeDialog.vue'
import {
  acknowledgeQuestion,
  alarmKindLabel,
  countText,
  endedText,
  openSeverity,
  toAcknowledgeText,
  type Alarm,
} from './alarmsFormat'
import { alarmsInvalidate, useSensorAlarms } from './useSensorAlarms'

/**
 * A sensor's alarms (docs/fix-run1-plan.md §4.3, §5.2, §5.6), servers' and routers' alike: the open ones (code, words, since,
 * how often), each with *Acknowledge…*, and *Acknowledge all…*; the ended ones folded, with who acknowledged them. Acknowledging
 * asks first in the shared AcknowledgeDialog, with an optional note, and needs Monitoring: Acknowledge. `embedded`: rows inside
 * another box (AcknowledgeBox, at the top of the Configuration box), not a panel of its own; `quiet`: nothing at all while none is
 * open (the Overview). Nothing either while the sensor has no alarms at all. `name`: the sensor's, for the dialog.
 */
const props = withDefaults(
  defineProps<{ sensorId: string; name?: string | null; embedded?: boolean; quiet?: boolean; showEnded?: boolean }>(),
  {
    name: null,
    embedded: false,
    quiet: false,
    showEnded: true,
  },
)
const session = useSession()
const codes = useStatusCodes()
const { open, ended, query } = useSensorAlarms(toRef(() => props.sensorId))
const canAcknowledge = computed(() => session.can('Monitoring', 'Acknowledge'))
// Shown while something is open; on the Events tab also while ended ones can be looked at.
const shown = computed(() => open.value.length > 0 || (!props.quiet && props.showEnded && ended.value.length > 0))
const endedOpen = ref(false)

// The confirmation (AcknowledgeDialog, §4.3): one alarm, or all; a note for the event and the audit log.
const asking = ref<{ alarm: Alarm | null; count: number } | null>(null)
const dialogOpen = computed({
  get: () => asking.value !== null,
  set: (v: boolean) => {
    if (!v) asking.value = null
  },
})
const asked = computed(() => {
  const of = props.name ? ` of ${props.name}` : ''
  return asking.value?.count === 1 ? `this alarm${of}` : `all ${asking.value?.count ?? 0} open alarms${of}`
})
function ask(alarm: Alarm | null) {
  asking.value = { alarm, count: alarm ? 1 : open.value.length }
}
const { run, busy } = useActions()
async function acknowledge(note: string | null) {
  const what = asking.value
  if (!what) return
  const body = { note, confirmed: true }
  const done = await run(
    () =>
      what.alarm
        ? api.alarms.acknowledge(props.sensorId, what.alarm.id, body)
        : api.alarms.acknowledgeAll(props.sensorId, body),
    {
      success: what.count === 1 ? 'Acknowledged' : `${what.count} alarms acknowledged`,
      invalidate: alarmsInvalidate(props.sensorId),
    },
  )
  if (done) {
    asking.value = null
    await query.refetch()
  }
}
</script>

<template>
  <component
    :is="embedded ? 'div' : 'section'"
    v-if="shown"
    :class="embedded ? 'alarms embedded' : 'panel alarms'"
    aria-labelledby="alarms-title"
  >
    <div :class="embedded ? 'head' : 'panel-header'">
      <span id="alarms-title">Alarms</span>
      <Tag v-if="open.length" :value="toAcknowledgeText(open.length)" :severity="openSeverity(open)" />
      <span class="spacer" />
      <Button
        v-if="canAcknowledge && open.length > 1"
        label="Acknowledge all…"
        icon="pi pi-check-square"
        size="small"
        @click="ask(null)"
      />
    </div>
    <div :class="embedded ? 'body' : 'panel-body body'">
      <p v-if="!open.length" class="muted none">No open alarms.</p>
      <ul v-else class="list" aria-label="Open alarms">
        <li v-for="a in open" :key="a.id" class="alarm">
          <CodeTag :code="a.code" :name="codes.nameOf(a.code)" compact />
          <div class="what">
            <span class="message">{{ a.message }}</span>
            <span class="muted small"
              >{{ alarmKindLabel(a.kind) }} · since <RelativeTime :value="a.raisedAt" /><template v-if="a.count > 1">
                · {{ countText(a.count) }}, last <RelativeTime :value="a.lastSeenAt" /></template
            ></span>
          </div>
          <Button
            v-if="canAcknowledge"
            label="Acknowledge…"
            icon="pi pi-check"
            size="small"
            :outlined="open.length > 1"
            :aria-label="`Acknowledge: ${a.message}`"
            @click="ask(a)"
          />
        </li>
      </ul>
      <small v-if="open.length && !canAcknowledge" class="field-hint"
        >Acknowledging needs Monitoring: Acknowledge.</small
      >
      <template v-if="showEnded && ended.length">
        <button type="button" class="fold" :aria-expanded="endedOpen" @click="endedOpen = !endedOpen">
          <i :class="endedOpen ? 'pi pi-chevron-down' : 'pi pi-chevron-right'" aria-hidden="true" /> Ended ({{
            ended.length
          }})
        </button>
        <ul v-if="endedOpen" class="list ended" aria-label="Ended alarms">
          <li v-for="a in ended" :key="a.id" class="alarm">
            <CodeTag :code="a.code" :name="codes.nameOf(a.code)" compact />
            <div class="what">
              <span class="message">{{ a.message }}</span>
              <span class="muted small"
                ><template v-if="a.count > 1">{{ countText(a.count) }} · </template>{{ endedText(a) }}
                <RelativeTime :value="a.endedAt" /><template v-if="a.note"> · “{{ a.note }}”</template></span
              >
            </div>
          </li>
        </ul>
      </template>
    </div>
    <AcknowledgeDialog
      v-model:visible="dialogOpen"
      :header="acknowledgeQuestion(asking?.count ?? 1)"
      :name="asked"
      writes="Acknowledged by you"
      :quote="asking?.alarm?.message"
      :text="`PNMT ends ${asking?.count === 1 ? 'it' : 'them'} in your name and writes the condition again at once: OK, or what else still holds. This doesn’t fix the cause; the next occurrence raises a new alarm.`"
      :busy="busy"
      @confirm="acknowledge"
    />
  </component>
</template>

<style scoped>
.head {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  font-weight: 600;
}

.embedded {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.spacer {
  flex: 1;
}

.body {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.none {
  margin: 0;
}

.list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.alarm {
  display: flex;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
}

.what {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 2px;
}

.message {
  overflow-wrap: anywhere;
}

.fold {
  align-self: flex-start;
  background: none;
  border: none;
  padding: 0;
  color: var(--pnmt-muted);
  cursor: pointer;
  font: inherit;
  font-size: 0.857rem;
}

.ended .message {
  color: var(--pnmt-muted);
}

.small {
  font-size: 0.857rem;
}
</style>
