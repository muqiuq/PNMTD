<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import type { RoadDay, RoadPlan } from '@/roadboard/types'
import { shortDate } from '@/roadboard/format'
import { chipStyle } from '@/components/colours'
import { api, RoadError } from './net'
import { road } from './state'
import { prefs, read, savePrefs, write } from './storage'
import DaySheet from './DaySheet.vue'

/**
 * Page 2 (docs/roadboard-plan.md §9.2): Mine (one's own days) and Team (everyone, read-only, one's own column first), both as a table
 * like the admin's plan: a row for each month, one for each year, today marked strongly, 🗨 where a day has notes or a comment. The last
 * plan comes from local storage at once; without a connection it stays, and nothing can be changed.
 */
const plan = ref<RoadPlan | null>(read<RoadPlan>('plan')?.data ?? null)
const tab = ref<'mine' | 'team'>(prefs().tab ?? 'mine')
const error = ref<string | null>(null)
const open = ref<RoadDay | null>(null)
const range = ref<{ from?: string; to?: string }>({})

const me = computed(() => plan.value?.people.find((p) => p.me) ?? null)
const view = computed(() => (plan.value?.inPlan ? tab.value : 'team'))
const types = computed(() => new Map((plan.value?.types ?? []).map((t) => [t.id, t])))
const people = computed(() => new Map((plan.value?.people ?? []).map((p) => [p.id, p])))

async function load() {
  error.value = null
  const query = new URLSearchParams()
  if (range.value.from) query.set('from', range.value.from)
  if (range.value.to) query.set('to', range.value.to)
  try {
    plan.value = await api.get<RoadPlan>(`/plan${query.size ? `?${query}` : ''}`)
    write('plan', plan.value)
    if (open.value) open.value = plan.value.days.find((d) => d.date === open.value!.date) ?? null
    road.online = true
  } catch (e) {
    if (e instanceof RoadError && e.kind === 'offline') {
      road.online = false
      error.value = plan.value ? null : 'No connection, and no plan stored yet.'
    } else error.value = (e as Error).message
  }
}

function add(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + days)
  return d.toISOString().slice(0, 10)
}

function earlier() {
  if (!plan.value) return
  range.value = { from: add(plan.value.from, -30), to: add(plan.value.to, -30) }
  void load()
}

function later() {
  if (!plan.value) return
  range.value = { from: add(plan.value.from, 30), to: add(plan.value.to, 30) }
  void load()
}

function setTab(t: 'mine' | 'team') {
  tab.value = t
  savePrefs({ tab: t })
}

/** A person's type on a day: the whole cell takes its colour, as in the admin's plan. */
function typeOf(day: RoadDay, userId: string | undefined) {
  const cell = day.cells.find((c) => c.userId === userId)
  return cell ? types.value.get(cell.typeId) : undefined
}

function mine(day: RoadDay) {
  return typeOf(day, me.value?.id)
}

/** "2 notes and a comment": what the 🗨 mark stands for, for the title and screen readers. */
function notesText(d: RoadDay) {
  const notes = d.notes.length ? `${d.notes.length} ${d.notes.length === 1 ? 'note' : 'notes'}` : ''
  return [notes, d.comment ? 'a comment' : ''].filter(Boolean).join(' and ')
}
const hasNotes = computed(() => (plan.value?.days ?? []).some((d) => d.notes.length || d.comment))

const months = [
  'January',
  'February',
  'March',
  'April',
  'May',
  'June',
  'July',
  'August',
  'September',
  'October',
  'November',
  'December',
]

/** The table's rows (as the admin's planRows): a year's row before 1 January, a month's before each first, then the days. */
type Row = { kind: 'year' | 'month' | 'day'; key: string; label: string; day: RoadDay }
const rows = computed<Row[]>(() => {
  const out: Row[] = []
  const days = plan.value?.days ?? []
  days.forEach((d, i) => {
    if (d.date.endsWith('-01-01')) out.push({ kind: 'year', key: `y${d.date}`, label: d.date.slice(0, 4), day: d })
    if (d.date.endsWith('-01') || i === 0)
      out.push({
        kind: 'month',
        key: `m${d.date}`,
        label: `${months[Number(d.date.slice(5, 7)) - 1]} ${d.date.slice(0, 4)}`,
        day: d,
      })
    out.push({ kind: 'day', key: d.date, label: '', day: d })
  })
  return out
})
const span = computed(() => (view.value === 'mine' ? 4 : 1 + (plan.value?.people.length ?? 0)))

function code(id: string | null | undefined) {
  return id ? (people.value.get(id)?.code ?? '?') : null
}

function scrollToToday() {
  document.getElementById('road-today')?.scrollIntoView({ block: 'center' })
}

onMounted(load)
</script>

<template>
  <div>
    <div class="road-line">
      <div v-if="plan?.inPlan" class="road-seg" role="group" aria-label="View">
        <button :aria-pressed="view === 'mine'" @click="setTab('mine')">Mine</button>
        <button :aria-pressed="view === 'team'" @click="setTab('team')">Team</button>
      </div>
      <button class="road-button small" @click="scrollToToday">Today ↓</button>
    </div>
    <p v-if="error" class="road-error">{{ error }}</p>
    <template v-if="plan">
      <div class="road-plan-nav" role="group" aria-label="Days, at the top">
        <button class="road-button small" @click="earlier">↑ Earlier</button>
        <button class="road-button small" @click="later">Later ↓</button>
      </div>
      <p v-if="hasNotes" class="road-muted road-legend">🗨 a day with notes or a comment: tap it to read them.</p>
      <div class="road-grid-wrap" :class="{ mine: view === 'mine' }">
        <table class="road-grid">
          <thead>
            <tr>
              <th scope="col">Day</th>
              <template v-if="view === 'mine'">
                <th scope="col" class="me">{{ me?.code }}</th>
                <th scope="col">{{ plan.responsibleLabel }}</th>
                <th scope="col"><span class="sr-only">Notes</span>🗨</th>
              </template>
              <template v-else>
                <th v-for="p in plan.people" :key="p.id" scope="col" :class="{ me: p.me }" :title="p.name">
                  {{ p.code }}
                </th>
              </template>
            </tr>
          </thead>
          <tbody>
            <template v-for="r in rows" :key="r.key">
              <tr v-if="r.kind === 'year'" class="year">
                <td class="c-label">{{ r.label }}</td>
                <td :colspan="span - 1" />
              </tr>
              <tr v-else-if="r.kind === 'month'" class="month">
                <td class="c-label">{{ r.label }}</td>
                <td :colspan="span - 1" />
              </tr>
              <tr
                v-else
                :id="r.day.date === plan.today ? 'road-today' : undefined"
                class="day"
                :class="{ today: r.day.date === plan.today, past: r.day.date < plan.today, closed: r.day.closed }"
                :aria-current="r.day.date === plan.today ? 'date' : undefined"
                @click="open = r.day"
              >
                <td class="c-day">
                  <button class="road-day-button" :aria-label="`${shortDate(r.day.date)}, open the day`">
                    {{ shortDate(r.day.date) }}
                    <span v-if="r.day.date === plan.today" class="road-today-badge">Today</span>
                    <span
                      v-if="view === 'team' && (r.day.notes.length || r.day.comment)"
                      class="road-has-notes"
                      :title="notesText(r.day)"
                      :aria-label="notesText(r.day)"
                      >🗨 {{ r.day.notes.length || '' }}</span
                    >
                  </button>
                </td>
                <td v-if="r.day.closed" :colspan="span - 1" class="road-muted">{{ r.day.holiday ?? 'closed' }}</td>
                <template v-else-if="view === 'mine'">
                  <td class="me" :class="{ typed: !!mine(r.day) }" :style="chipStyle(mine(r.day)?.color)">
                    <template v-if="mine(r.day)">{{ mine(r.day)!.name }}</template>
                    <span v-else-if="r.day.missing" class="road-muted">○ not set</span>
                  </td>
                  <td>{{ code(r.day.responsibleId) ?? '' }}</td>
                  <td>
                    <span
                      v-if="r.day.notes.length || r.day.comment"
                      class="road-has-notes"
                      :title="notesText(r.day)"
                      :aria-label="notesText(r.day)"
                      >🗨 {{ r.day.notes.length || '' }}</span
                    >
                  </td>
                </template>
                <template v-else>
                  <td
                    v-for="p in plan.people"
                    :key="p.id"
                    :class="{ me: p.me, typed: !!typeOf(r.day, p.id) }"
                    :style="chipStyle(typeOf(r.day, p.id)?.color)"
                    :title="typeOf(r.day, p.id)?.name"
                  >
                    {{ typeOf(r.day, p.id)?.code }}
                  </td>
                </template>
              </tr>
            </template>
          </tbody>
        </table>
      </div>
      <div class="road-plan-nav" role="group" aria-label="Days, at the bottom">
        <button class="road-button small" @click="earlier">↑ Earlier</button>
        <button class="road-button small" @click="later">Later ↓</button>
      </div>
    </template>
    <DaySheet v-if="open && plan" :day="open" :plan="plan" @close="open = null" @changed="load" />
  </div>
</template>
