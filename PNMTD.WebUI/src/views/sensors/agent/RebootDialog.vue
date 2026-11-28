<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import { computed, ref, watch } from 'vue'
import { api, keys, type S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import { useNow } from '@/composables/useNow'
import { pendingText, rebootWhen } from './remoteFormat'

/**
 * *Reboot…* (docs/fix-run1-plan.md §7.3): PNMT asks, the server decides. The dialog says when the server reboots, as it allows it
 * (its next allowed time in its own local time, or within a minute), and asks for a reason, which the shutdown's message and the
 * logs carry. Greyed out with the reason when it isn't possible (an older agent, not allowed there, offline).
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ server: S['AgentServerDetail'] }>()
const { run, busy, notify } = useActions()
const now = useNow()

const reason = ref('')
watch(visible, (open) => {
  if (open) reason.value = ''
})
const reboot = computed(() => props.server.remote?.reboot ?? null)
const unavailable = computed(() =>
  reboot.value ? reboot.value.unavailable : 'The agent reports nothing about reboots: update it first.',
)
const when = computed(() => (reboot.value ? rebootWhen(reboot.value, now.value) : null))
const name = computed(() => `${props.server.server.host.name} / ${props.server.server.name}`)

async function submit() {
  if (unavailable.value) return
  const id = props.server.server.sensorId
  const result = await run(() => api.agents.reboot(id, reason.value.trim() || null), {
    failure: 'Not asked for',
    invalidate: [keys.agentServer(id), keys.agents, keys.sensors],
  })
  if (!result) return
  notify.success(
    'Reboot asked for',
    result.anytime ? 'The server reboots within a minute.' : `The server reboots ${result.atText} server time.`,
  )
  visible.value = false
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    :header="`Reboot ${name}`"
    modal
    :style="{ width: '34rem' }"
    :breakpoints="{ '600px': '95vw' }"
  >
    <form id="reboot-form" class="form" novalidate @submit.prevent="submit">
      <Message v-if="unavailable" severity="warn" :closable="false" size="small">{{ unavailable }}</Message>
      <template v-else>
        <p class="when">
          This server reboots <strong>{{ when }}</strong>.
        </p>
        <Message v-if="reboot?.pending" severity="info" :closable="false" size="small">
          A reboot is pending already: {{ pendingText(reboot.pending) }}. Asking again replaces it.
        </Message>
        <div class="field">
          <label for="reboot-reason">Reason</label>
          <InputText id="reboot-reason" v-model="reason" maxlength="500" placeholder="e.g. kernel update" fluid />
          <small class="field-hint">Optional. The server's shutdown message and both logs name it, with you.</small>
        </div>
      </template>
      <small class="field-hint">
        The server decides when: {{ reboot?.allow ?? 'its own configuration' }} sets the times. A time missed by more
        than an hour (the server off) waits for the next one.
      </small>
    </form>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button
        type="submit"
        form="reboot-form"
        label="Reboot"
        icon="pi pi-power-off"
        severity="danger"
        :loading="busy"
        :disabled="!!unavailable"
      />
    </template>
  </Dialog>
</template>

<style scoped>
.when {
  margin: 0;
}
</style>
