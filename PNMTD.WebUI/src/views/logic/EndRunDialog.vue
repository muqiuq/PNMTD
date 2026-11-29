<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import { ref } from 'vue'
import { logicApi, logicKeys, type LogicRunItem } from '@/api/logic'
import { useNotify } from '@/composables/useNotify'

/**
 * End now (docs/logic-plan.md §4.4, §8.4): a waiting or open run ends at once, with its end actions (withdraw, the lounge line,
 * resolved to the same people) or without them. Logic: Edit; audited.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ run: LogicRunItem | null }>()
const emit = defineEmits<{ ended: [run: LogicRunItem] }>()
const queryClient = useQueryClient()
const notify = useNotify()
const busy = ref<boolean | null>(null)

async function end(endActions: boolean) {
  if (!props.run) return
  busy.value = endActions
  try {
    const ended = await logicApi.endRun(props.run.id, endActions)
    notify.success('Run ended', endActions ? 'With its end actions.' : 'Without its end actions.')
    await queryClient.invalidateQueries({ queryKey: logicKeys.all })
    visible.value = false
    emit('ended', ended)
  } catch (e) {
    notify.error(e, 'Not ended')
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    header="End this run now?"
    :style="{ width: '32rem' }"
    data-test="end-run-dialog"
  >
    <p v-if="run">
      <strong>{{ run.logicName }}</strong> on <strong>{{ run.hostName }} / {{ run.sensorName }}</strong>
      {{ run.state === 'Waiting' ? 'is waiting' : 'is open' }}. Ended now, it doesn't wait for the sensor.
    </p>
    <p class="muted">
      With its end actions, its board messages are withdrawn and whoever it reached hears it's over. Without them, its
      board messages run out by themselves.
    </p>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button
        label="End without end actions"
        severity="secondary"
        :loading="busy === false"
        :disabled="busy !== null"
        data-test="end-without"
        @click="end(false)"
      />
      <Button
        label="End with end actions"
        severity="danger"
        :loading="busy === true"
        :disabled="busy !== null"
        data-test="end-with"
        @click="end(true)"
      />
    </template>
  </Dialog>
</template>
