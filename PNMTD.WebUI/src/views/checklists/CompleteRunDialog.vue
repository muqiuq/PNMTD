<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import Textarea from 'primevue/textarea'
import { computed, ref, watch } from 'vue'
import { checklistsApi, type ChecklistRun } from '@/api/checklists'
import { ApiError } from '@/api/client'
import { useNotify } from '@/composables/useNotify'
import { blocking, runItems } from './checklists'

/**
 * Complete… (docs/checklists-plan.md §5.2): the summary first, the required items still open (they block it), the problems and
 * those still without a note, the required photos missing; then a handover note for whoever is next and a note, each at most
 * 2,000 characters. A run with a problem is done with problems.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ run: ChecklistRun }>()
const emit = defineEmits<{ completed: [run: ChecklistRun]; go: [key: string] }>()
const notify = useNotify()

const handover = ref('')
const note = ref('')
const saving = ref(false)
const error = ref<string | null>(null)
watch(visible, (open) => {
  if (!open) return
  handover.value = props.run.handoverNote ?? ''
  note.value = props.run.note ?? ''
  error.value = null
})
const items = computed(() => runItems(props.run))
const open = computed(() => items.value.filter((i) => i.required && !i.entry?.outcome))
const problems = computed(() => items.value.filter((i) => i.entry?.outcome === 'Problem'))
const missingPhotos = computed(() =>
  items.value.filter(
    (i) => i.photo === 'Required' && (i.entry?.outcome === 'Done' || i.entry?.outcome === 'Problem') && !i.entry?.photo,
  ),
)
const blocked = computed(() => blocking(props.run.progress))

async function complete() {
  saving.value = true
  error.value = null
  try {
    const done = await checklistsApi.complete(props.run.id, {
      handoverNote: handover.value.trim() || null,
      note: note.value.trim() || null,
    })
    notify.success(
      done.state === 'DoneWithProblems' ? 'Done with problems' : 'Done',
      `${done.checklist.name} completed`,
    )
    emit('completed', done)
    visible.value = false
  } catch (e) {
    if (
      e instanceof ApiError &&
      (e.code === 'run_incomplete' || e.code === 'run_closed' || Object.keys(e.errors).length)
    ) {
      error.value = e.field('handoverNote') ?? e.field('note') ?? e.message
    } else {
      notify.error(e, 'Not completed')
    }
  } finally {
    saving.value = false
  }
}
function go(key: string) {
  visible.value = false
  emit('go', key)
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Complete the run"
    modal
    :style="{ width: '34rem' }"
    :breakpoints="{ '640px': '100vw' }"
    data-test="complete-dialog"
  >
    <div class="summary">
      <p class="progress">
        <strong>{{ run.progress.filled }} of {{ run.progress.total }}</strong> filled in<template
          v-if="problems.length"
        >
          ·
          <span class="warn">{{ problems.length }} {{ problems.length === 1 ? 'problem' : 'problems' }}</span></template
        >
      </p>
      <div v-if="open.length" class="block" data-test="complete-open">
        <h3><i class="pi pi-lock" aria-hidden="true" /> Required, still open</h3>
        <ul>
          <li v-for="i in open" :key="i.key">
            <button type="button" class="link" @click="go(i.key)">{{ i.text }}</button>
            <span class="muted"> · {{ i.section }}</span>
          </li>
        </ul>
      </div>
      <div v-if="problems.length" class="block" data-test="complete-problems">
        <h3><i class="pi pi-exclamation-triangle warn" aria-hidden="true" /> Problems</h3>
        <ul>
          <li v-for="i in problems" :key="i.key">
            <button type="button" class="link" @click="go(i.key)">{{ i.text }}</button>
            <span v-if="i.entry?.value"> · {{ i.entry.value }}{{ i.unit ? ` ${i.unit}` : '' }}</span>
            <span v-if="i.entry?.comment" class="muted"> · {{ i.entry.comment }}</span>
            <span v-else class="warn"> · needs a note</span>
          </li>
        </ul>
      </div>
      <div v-if="missingPhotos.length" class="block">
        <h3><i class="pi pi-camera" aria-hidden="true" /> Photos missing</h3>
        <ul>
          <li v-for="i in missingPhotos" :key="i.key">
            <button type="button" class="link" @click="go(i.key)">{{ i.text }}</button>
          </li>
        </ul>
      </div>
      <div class="field">
        <label for="handover">Handover note <span class="muted">(optional, for whoever is next)</span></label>
        <Textarea
          id="handover"
          v-model="handover"
          rows="4"
          auto-resize
          maxlength="2000"
          fluid
          data-test="handover-note"
        />
        <small class="field-hint">{{ handover.length }} / 2,000</small>
      </div>
      <div class="field">
        <label for="run-note">Note <span class="muted">(optional)</span></label>
        <Textarea id="run-note" v-model="note" rows="2" auto-resize maxlength="2000" fluid />
      </div>
      <p v-if="blocked.length" class="warn blocked" data-test="complete-blocked">Not yet: {{ blocked.join(', ') }}.</p>
      <small v-if="error" class="field-error">{{ error }}</small>
    </div>
    <template #footer>
      <Button label="Back to the run" severity="secondary" text @click="visible = false" />
      <Button
        :label="problems.length ? 'Complete with problems' : 'Complete'"
        icon="pi pi-check"
        :severity="problems.length ? 'warn' : undefined"
        :disabled="blocked.length > 0"
        :loading="saving"
        data-test="complete-submit"
        @click="complete"
      />
    </template>
  </Dialog>
</template>

<style scoped>
.summary {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.progress {
  margin: 0;
}

.block h3 {
  margin: 0 0 var(--pnmt-space-1);
  font-size: 0.929rem;
}

.block ul {
  margin: 0;
  padding-left: var(--pnmt-space-4);
}

.block li {
  min-height: 2rem;
}

.warn {
  color: var(--pnmt-warn);
}

.blocked {
  margin: 0;
}

.link {
  background: none;
  border: 0;
  padding: 0.25rem 0;
  color: var(--p-primary-color);
  font: inherit;
  cursor: pointer;
  text-align: left;
}
</style>
