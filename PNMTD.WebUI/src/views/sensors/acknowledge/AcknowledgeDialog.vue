<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import Message from 'primevue/message'
import Textarea from 'primevue/textarea'
import { computed, ref, watch } from 'vue'

/**
 * *Acknowledge …?* (docs/fix-run1-plan.md §4.3): what PNMT writes, that it doesn't fix the cause, and an optional note; ask() can't
 * take a note. For a sensor and, with another header, `writes`, `quote` and text, for one alarm or all (§5.6), as
 * SensorAlarmsPanel does. Emits <code>confirm</code> with the note (trimmed, or null); the caller acknowledges and closes it.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = withDefaults(
  defineProps<{
    /** What is acknowledged: "web-01 / Backup". */
    name: string
    /** The code and the start of the message PNMT writes: 201 and "Acknowledged". */
    code?: number | null
    message?: string | null
    /** What PNMT writes, instead of "201 Acknowledged by you": an alarm's "Acknowledged by you". */
    writes?: string | null
    /** The words of what is acknowledged, quoted: an alarm's message. */
    quote?: string | null
    header?: string
    /** What the acknowledgement does, instead of the sensor's sentence. */
    text?: string
    /** A line more, such as a heartbeat's. */
    extra?: string | null
    busy?: boolean
  }>(),
  {
    code: null,
    message: null,
    writes: null,
    quote: null,
    header: 'Acknowledge?',
    text: undefined,
    extra: null,
    busy: false,
  },
)
const emit = defineEmits<{ confirm: [note: string | null] }>()

const MAX_NOTE = 500
const note = ref('')
watch(
  visible,
  (open) => {
    if (open) note.value = ''
  },
  { immediate: true },
)
const noteError = computed(() =>
  note.value.length > MAX_NOTE ? `At most ${MAX_NOTE} characters (${note.value.length}).` : null,
)
const what = computed(() => props.text ?? 'The sensor is OK until its next event; this doesn’t fix the cause.')
const written = computed(() => props.writes ?? `${props.code ?? ''} ${props.message ?? ''} by you`.trim())

function confirm() {
  if (noteError.value || props.busy) return
  emit('confirm', note.value.trim() || null)
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    :header="header"
    modal
    :style="{ width: '34rem' }"
    :breakpoints="{ '640px': '96vw' }"
    class="acknowledge-dialog"
  >
    <div class="form">
      <p class="lead">
        Acknowledge <em>{{ name }}</em>? PNMT writes <strong>{{ written }}</strong>.
      </p>
      <p v-if="quote" class="quoted">{{ quote }}</p>
      <Message severity="warn" icon="pi pi-exclamation-triangle" :closable="false" size="small">{{ what }}</Message>
      <p v-if="extra" class="muted small">{{ extra }}</p>
      <div class="field">
        <label for="acknowledge-note">A note for the event <span class="muted">(optional)</span></label>
        <Textarea
          id="acknowledge-note"
          v-model="note"
          rows="2"
          :maxlength="MAX_NOTE"
          placeholder="what was done, or why"
          :invalid="!!noteError"
        />
        <small v-if="noteError" class="field-error">{{ noteError }}</small>
      </div>
    </div>
    <template #footer>
      <Button label="Cancel" severity="secondary" text autofocus @click="visible = false" />
      <Button label="Acknowledge" icon="pi pi-check" :loading="busy" :disabled="!!noteError || busy" @click="confirm" />
    </template>
  </Dialog>
</template>

<style scoped>
.form {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.lead {
  margin: 0;
}

.quoted {
  margin: 0;
  padding: var(--pnmt-space-2);
  border-left: 3px solid var(--pnmt-border);
  overflow-wrap: anywhere;
}

.small {
  font-size: 0.857rem;
  margin: 0;
}

.field {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}
</style>
