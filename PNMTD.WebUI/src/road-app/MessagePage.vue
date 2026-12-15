<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import type { components } from '@/api/schema'
import type { MessageKind, RoadMessageRequest } from '@/roadboard/types'
import { dayTime } from '@/roadboard/format'
import { kindNames, kindOrder } from '@/shared/messageKinds'
import { api, RoadError } from './net'
import { road, saving } from './state'

type Sent = components['schemas']['BoardMessageItem']

// A message to boards from the road (docs/roadboard-plan.md §8.4): the boards, kinds and minutes the admin allowed; one's own open messages
// to withdraw. Sending needs a connection; nothing is queued.
const messaging = computed(() => road.view?.messaging ?? null)
const zone = computed(() => road.view?.timeZone ?? 'UTC')
const kinds = computed(() => kindOrder.filter((k) => messaging.value?.kinds.includes(k)))
const minuteChoices = computed(() => {
  const max = messaging.value?.maxMinutes ?? 15
  const list = [5, 15, 30, 60, 120, 240, 480].filter((m) => m < max)
  return [...list, max]
})

const boards = ref<string[]>([])
const kind = ref<MessageKind | null>(null)
const title = ref('')
const text = ref('')
const minutes = ref(15)
const error = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})
const done = ref<string | null>(null)
const sending = ref(false)
const open = ref<Sent[]>([])
const listError = ref<string | null>(null)

function reset() {
  const m = messaging.value
  boards.value = m && m.boards.length === 1 ? [m.boards[0]!.id] : []
  kind.value = kinds.value.includes('Information') ? 'Information' : (kinds.value[0] ?? null)
  title.value = ''
  text.value = ''
  minutes.value = minuteChoices.value.includes(15) ? 15 : minuteChoices.value[0]!
}

function toggle(id: string) {
  boards.value = boards.value.includes(id) ? boards.value.filter((b) => b !== id) : [...boards.value, id]
}

const ready = computed(() => boards.value.length > 0 && !!kind.value && title.value.trim().length > 0 && !sending.value)

function minutesLabel(m: number): string {
  return m < 60 ? `${m} min` : m % 60 === 0 ? `${m / 60} h` : `${Math.floor(m / 60)} h ${m % 60}`
}

function why(e: unknown): string {
  return e instanceof RoadError && e.kind === 'offline' ? 'Needs a connection. Nothing was sent.' : (e as Error).message
}

async function load() {
  try {
    open.value = await api.get<Sent[]>('/messages')
    listError.value = null
  } catch (e) {
    listError.value = e instanceof RoadError && e.kind === 'offline' ? 'No connection.' : (e as Error).message
  }
}

async function send() {
  if (!ready.value || !kind.value) return
  error.value = null
  fieldErrors.value = {}
  done.value = null
  sending.value = true
  const request: RoadMessageRequest = {
    boardIds: boards.value,
    kind: kind.value,
    title: title.value.trim(),
    text: text.value.trim() || null,
    minutes: minutes.value,
  }
  try {
    const sent = await saving(() => api.post<Sent>('/messages', request))
    done.value = `Sent: “${sent.title}”, until ${dayTime(sent.endsAt, zone.value)}.`
    reset()
    await load()
  } catch (e) {
    if (e instanceof RoadError && e.body.errors) {
      for (const f of ['boardIds', 'kind', 'title', 'text', 'minutes']) {
        const m = e.field(f)
        if (m) fieldErrors.value[f] = m
      }
    }
    error.value = why(e)
  } finally {
    sending.value = false
  }
}

async function withdraw(m: Sent) {
  if (!confirm(`Withdraw “${m.title}” from the boards?`)) return
  try {
    await saving(() => api.post(`/messages/${m.id}/withdraw`))
    await load()
  } catch (e) {
    listError.value = why(e)
  }
}

onMounted(() => {
  reset()
  if (messaging.value) void load()
})
// Opened before the first view arrived (a fresh start on /pnmt-road/message): the form starts once it is there.
watch(messaging, (now, before) => {
  if (now && !before) {
    reset()
    void load()
  }
})
</script>

<template>
  <div class="road-columns">
    <section class="road-card road-section">
      <h2>Message to a board</h2>
      <p v-if="!messaging" class="road-muted">Board messages from the roadboard are off.</p>
      <form v-else class="road-form" @submit.prevent="send">
        <fieldset>
          <legend>Boards</legend>
          <div class="road-types road-choices">
            <button
              v-for="b in messaging.boards"
              :key="b.id"
              type="button"
              :aria-pressed="boards.includes(b.id)"
              @click="toggle(b.id)"
            >
              {{ b.name }}
            </button>
          </div>
          <p v-if="fieldErrors.boardIds" class="road-error">{{ fieldErrors.boardIds }}</p>
        </fieldset>
        <fieldset>
          <legend>Kind</legend>
          <div class="road-types road-choices">
            <button
              v-for="k in kinds"
              :key="k"
              type="button"
              :class="`k-${k}`"
              :aria-pressed="kind === k"
              @click="kind = k"
            >
              {{ kindNames[k] }}
            </button>
          </div>
        </fieldset>
        <label>
          <span>Title</span>
          <input v-model="title" class="road-input" maxlength="100" required enterkeyhint="next" />
          <span v-if="fieldErrors.title" class="road-error">{{ fieldErrors.title }}</span>
        </label>
        <label>
          <span>Text <span class="road-muted">(optional)</span></span>
          <textarea v-model="text" class="road-input road-textarea" maxlength="1000" rows="3" />
          <span v-if="fieldErrors.text" class="road-error">{{ fieldErrors.text }}</span>
        </label>
        <fieldset>
          <legend>Shown for</legend>
          <div class="road-seg road-wrap">
            <button
              v-for="m in minuteChoices"
              :key="m"
              type="button"
              :aria-pressed="minutes === m"
              @click="minutes = m"
            >
              {{ minutesLabel(m) }}
            </button>
          </div>
        </fieldset>
        <div class="road-row">
          <button type="submit" class="road-button primary" :disabled="!ready">
            {{ sending ? 'Sending…' : boards.length > 1 ? `Send to ${boards.length} boards` : 'Send' }}
          </button>
        </div>
        <p v-if="done" class="road-ok-text" role="status">{{ done }}</p>
        <p v-if="error" class="road-error" role="alert">{{ error }}</p>
      </form>
    </section>
    <section v-if="messaging" class="road-card road-section">
      <h2>My open messages</h2>
      <p v-if="listError" class="road-error">{{ listError }}</p>
      <p v-else-if="open.length === 0" class="road-muted">None.</p>
      <ul class="road-list">
        <li v-for="m in open" :key="m.id" class="road-line">
          <div>
            <b>{{ m.title }}</b> <span class="road-muted">· {{ kindNames[m.kind] }}</span>
            <div class="road-muted">
              {{ m.boards.map((b) => b.name).join(', ') }} · until {{ dayTime(m.endsAt, zone) }}
            </div>
          </div>
          <button class="road-button small danger" @click="withdraw(m)">Withdraw</button>
        </li>
      </ul>
    </section>
  </div>
</template>
