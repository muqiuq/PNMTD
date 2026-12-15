<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import type { RoadDay, RoadPlan } from '@/roadboard/types'
import { longDate } from '@/roadboard/format'
import { api, RoadError } from './net'
import { road, saving } from './state'

/**
 * A day (docs/roadboard-plan.md §9.3): its hours, the responsible and the fallback, the notes; with editing on, one's own type from today on
 * and one's own notes. A type saves at once, with an undo for 5 seconds. Without a connection nothing can be changed, and it says so.
 */
const props = defineProps<{ day: RoadDay; plan: RoadPlan }>()
const emit = defineEmits<{ close: []; changed: [] }>()

const error = ref<string | null>(null)
const note = ref('')
const editing = ref<string | null>(null)
const editText = ref('')
const until = ref(props.day.date)
const several = ref(false)
const undo = ref<{ previous: string | null; dates: string[] } | null>(null)
let undoTimer: ReturnType<typeof setTimeout> | null = null

onMounted(() => road.busy++)
onUnmounted(() => {
  road.busy--
  if (undoTimer) clearTimeout(undoTimer)
})

const me = computed(() => props.plan.people.find((p) => p.me))
const name = (id: string | null | undefined) => (id ? (props.plan.people.find((p) => p.id === id)?.name ?? '?') : null)
const myType = computed(() => props.day.cells.find((c) => c.userId === me.value?.id)?.typeId ?? null)
// One's own days from editFrom on: the near past, 14 days back by default (§9.3).
const canSet = computed(() => props.plan.canEdit && props.day.date >= props.plan.editFrom && !props.day.closed)

function failed(e: unknown) {
  error.value =
    e instanceof RoadError
      ? e.kind === 'offline'
        ? 'Not saved: no connection.'
        : (e.field('text') ?? e.message)
      : String(e)
}

function dates(): string[] {
  const out: string[] = []
  const end = several.value && until.value > props.day.date ? until.value : props.day.date
  for (
    let d = new Date(`${props.day.date}T00:00:00Z`);
    d.toISOString().slice(0, 10) <= end && out.length < 62;
    d.setUTCDate(d.getUTCDate() + 1)
  ) {
    out.push(d.toISOString().slice(0, 10))
  }
  return out
}

async function setType(typeId: string | null) {
  error.value = null
  const days = dates()
  const previous = myType.value
  try {
    await saving(() => api.put('/plan/cells', { cells: days.map((date) => ({ date, typeId })) }))
    emit('changed')
    undo.value = { previous, dates: days }
    if (undoTimer) clearTimeout(undoTimer)
    undoTimer = setTimeout(() => (undo.value = null), 5000)
  } catch (e) {
    failed(e)
  }
}

async function undoLast() {
  const last = undo.value
  if (!last) return
  undo.value = null
  try {
    await saving(() => api.put('/plan/cells', { cells: last.dates.map((date) => ({ date, typeId: last.previous })) }))
    emit('changed')
  } catch (e) {
    failed(e)
  }
}

async function addNote() {
  error.value = null
  try {
    await saving(() => api.post('/plan/notes', { date: props.day.date, text: note.value }))
    note.value = ''
    emit('changed')
  } catch (e) {
    failed(e)
  }
}

async function saveNote(id: string) {
  try {
    await saving(() => api.put(`/plan/notes/${id}`, { text: editText.value }))
    editing.value = null
    emit('changed')
  } catch (e) {
    failed(e)
  }
}

async function deleteNote(id: string) {
  try {
    await saving(() => api.del(`/plan/notes/${id}`))
    emit('changed')
  } catch (e) {
    failed(e)
  }
}
</script>

<template>
  <div class="road-sheet-back" @click="emit('close')" />
  <div class="road-sheet" role="dialog" aria-modal="true" :aria-label="longDate(day.date)">
    <div class="road-line">
      <strong>{{ longDate(day.date) }}</strong>
      <button class="road-icon" aria-label="Close" @click="emit('close')">✕</button>
    </div>
    <p class="road-muted">
      <template v-if="day.closed">Closed</template>
      <template v-else>{{ day.hours }}</template>
      <template v-if="day.holiday"> · {{ day.holiday }}</template>
    </p>
    <p v-if="day.responsibleId">
      {{ plan.responsibleLabel }}: <b>{{ name(day.responsibleId) }}</b>
    </p>
    <p v-if="day.fallbackId">
      Fallback: <b>{{ name(day.fallbackId) }}</b>
    </p>
    <p v-if="day.comment" class="road-muted">{{ day.comment }}</p>

    <section v-if="canSet" class="road-section">
      <h2>Me</h2>
      <p v-if="!road.online" class="road-muted">Offline: changes need a connection.</p>
      <div class="road-types">
        <button
          v-for="t in plan.types"
          :key="t.id"
          :aria-pressed="myType === t.id"
          :disabled="!road.online"
          @click="setType(t.id)"
        >
          <span class="road-swatch" :style="{ background: t.color }" />{{ t.name }}
        </button>
        <button :disabled="!road.online" @click="setType(null)">– clear</button>
      </div>
      <label class="road-line" style="margin-top: 0.4rem">
        <span><input v-model="several" type="checkbox" /> Several days, until</span>
        <input
          v-model="until"
          type="date"
          class="road-input"
          style="max-width: 11rem"
          :min="day.date"
          :disabled="!several"
        />
      </label>
      <div v-if="undo" class="road-row">
        <span class="road-muted">Saved.</span>
        <button class="road-button small" @click="undoLast">Undo</button>
      </div>
    </section>

    <section class="road-section">
      <h2>Notes</h2>
      <ul class="road-list">
        <li v-for="n in day.notes" :key="n.id">
          <template v-if="editing === n.id">
            <input v-model="editText" class="road-input" maxlength="300" />
            <div class="road-row">
              <button class="road-button small primary" :disabled="!road.online" @click="saveNote(n.id)">Save</button>
              <button class="road-button small" @click="editing = null">Cancel</button>
            </div>
          </template>
          <div v-else class="road-line">
            <span
              ><b>{{ n.author }}:</b> {{ n.text }}</span
            >
            <span v-if="n.mine && plan.canEdit" style="white-space: nowrap">
              <button
                class="road-button small"
                :disabled="!road.online"
                aria-label="Change"
                @click="((editing = n.id), (editText = n.text))"
              >
                ✎
              </button>
              <button
                class="road-button small danger"
                :disabled="!road.online"
                aria-label="Delete"
                @click="deleteNote(n.id)"
              >
                🗑
              </button>
            </span>
          </div>
        </li>
        <li v-if="day.notes.length === 0" class="road-muted">No notes.</li>
      </ul>
      <div v-if="plan.canEdit" class="road-row">
        <input v-model="note" class="road-input" maxlength="300" placeholder="Add a note" :disabled="!road.online" />
        <button class="road-button" :disabled="!road.online || !note.trim()" @click="addNote">Add</button>
      </div>
    </section>
    <p v-if="error" class="road-error" role="alert">{{ error }}</p>
  </div>
</template>
