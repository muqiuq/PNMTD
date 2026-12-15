<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import type { RoadDay, RoadPerson, RoadPlan } from '@/roadboard/types'
import { chipStyle } from '@/components/colours'
import { api, RoadError } from './net'
import { road } from './state'
import { prefs, read, savePrefs, write } from './storage'
import DaySheet from './DaySheet.vue'

/**
 * Page 2 (docs/roadboard-plan.md §9.2): *Mine* (one's own days) and *Team*, the admin's plan table read-only: the day, the date, one's
 * own column first (it stays when the table scrolls sideways), the responsible, the fallback, the comment, the notes, the counts, then
 * everyone else when the settings show them. Both with a row for each month and each year, today marked strongly. The last plan comes
 * from local storage at once; without a connection it stays, and nothing can be changed.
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
/** Everyone else, in the plan's order, when Team shows them (a plan stored before 1.40.1 has no switch: everyone). */
const others = computed(() => (plan.value?.team === false ? [] : (plan.value?.people ?? []).filter((p) => !p.me)))
const columns = computed(() => plan.value?.columns ?? [])
const label = computed(() => plan.value?.responsibleLabel || 'Responsible')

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

/** An empty cell that should be set, as the admin's plan marks it: an open day from today on. */
function missing(day: RoadDay, p: RoadPerson) {
  return !day.closed && day.date >= plan.value!.today && !day.cells.some((c) => c.userId === p.id)
}
const shown = computed(() => [...(me.value ? [me.value] : []), ...others.value])
const emptyCells = (day: RoadDay) => shown.value.filter((p) => missing(day, p)).length

function cellTitle(day: RoadDay, p: RoadPerson) {
  const t = typeOf(day, p.id)
  return `${p.name}, ${day.weekday} ${planDate(day.date)}: ${t ? t.name : 'empty'}${missing(day, p) ? ' (to be set)' : ''}`
}

/** "2 notes and a comment": what the 🗨 mark stands for, for the title and screen readers. */
function notesText(d: RoadDay) {
  const notes = d.notes.length ? `${d.notes.length} ${d.notes.length === 1 ? 'note' : 'notes'}` : ''
  return [notes, d.comment ? 'a comment' : ''].filter(Boolean).join(' and ')
}
const hasNotes = computed(() => (plan.value?.days ?? []).some((d) => d.notes.length || d.comment))

/** The notes' cell, as the admin's plan: the newest note, and how many more. */
function newest(d: RoadDay) {
  if (!d.notes.length) return null
  const n = [...d.notes].sort((a, b) => b.changedAt.localeCompare(a.changedAt) || b.id.localeCompare(a.id))[0]!
  return { note: n, more: d.notes.length - 1 }
}

// --- the responsible and the fallback, warned as in the admin's plan --------------------------------------------------
function staffWarning(d: RoadDay, col: 'responsible' | 'fallback'): string | null {
  if (d.closed) return null
  if (col === 'responsible') {
    if (!d.responsibleId) return `${label.value}: nobody on a working day.`
    return d.responsibleWorks === false ? `${label.value}: doesn't work that day.` : null
  }
  return d.fallbackId && d.fallbackWorks === false ? "The fallback doesn't work that day." : null
}
function staffTitle(d: RoadDay, col: 'responsible' | 'fallback') {
  const id = col === 'responsible' ? d.responsibleId : d.fallbackId
  const p = id ? people.value.get(id) : undefined
  const who = id ? (p ? `${p.name} (${p.code})` : 'Someone who is no longer in the plan') : 'Nobody'
  const warning = staffWarning(d, col)
  return `${col === 'responsible' ? label.value : 'Fallback'}: ${who}${warning ? `. ${warning}` : ''}`
}

// --- the counts ----------------------------------------------------------------------------------------------------
function count(d: RoadDay, i: number) {
  return d.counts?.[i] ?? 0
}
function low(d: RoadDay, i: number) {
  const minimum = columns.value[i]?.minimum
  return !d.closed && minimum !== null && minimum !== undefined && count(d, i) < minimum
}
/** A count's bar, as a share of everyone in the plan (like Excel's data bars), 0 to 100. */
function bar(d: RoadDay, i: number) {
  const n = plan.value?.people.length ?? 0
  return n > 0 ? Math.max(0, Math.min(100, Math.round((count(d, i) / n) * 100))) : 0
}
function countTitle(d: RoadDay, i: number) {
  const c = columns.value[i]
  const minimum = c?.minimum !== null && c?.minimum !== undefined ? `, the minimum is ${c.minimum}` : ''
  return `${c?.name}: ${count(d, i)}${minimum}${low(d, i) ? ' (below)' : ''}`
}

/** 17.11.2026, as the admin's plan writes it. */
function planDate(iso: string) {
  const [y, m, d] = iso.split('-')
  return `${d}.${m}.${y}`
}
const dateLine = (d: RoadDay) => (d.holiday ? `${d.holiday} · ${d.hours}` : d.hours)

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

/**
 * Team's columns and their widths (rem): fixed, so the day, the date and one's own column stay put while the rest scrolls
 * sideways (the admin's plan does the same with the day and the date).
 */
const W = { day: 2.75, date: 7, person: 3.5, staff: 6.25, comment: 9, notes: 11, count: 4.75 }
const teamWidth = computed(
  () =>
    W.day +
    W.date +
    (me.value ? W.person : 0) +
    2 * W.staff +
    W.comment +
    W.notes +
    columns.value.length * W.count +
    others.value.length * W.person,
)
const span = computed(() =>
  view.value === 'mine' ? 5 : 6 + (me.value ? 1 : 0) + columns.value.length + others.value.length,
)

function code(id: string | null | undefined) {
  return id ? (people.value.get(id)?.code ?? '?') : null
}
function colour(id: string | null | undefined) {
  return id ? people.value.get(id)?.color : undefined
}

function scrollToToday() {
  document.getElementById('road-today')?.scrollIntoView({ block: 'center' })
}

onMounted(load)
</script>

<template>
  <div class="road-plan">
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
      <p v-if="hasNotes && view === 'mine'" class="road-muted road-legend">
        🗨 a day with notes or a comment: tap it to read them.
      </p>
      <div class="road-grid-wrap" :class="view">
        <table
          class="road-grid"
          :class="{ team: view === 'team', 'with-me': !!me }"
          :style="view === 'team' ? { width: `${teamWidth}rem` } : undefined"
        >
          <thead>
            <tr>
              <th scope="col" class="c-day">Day</th>
              <th scope="col" class="c-date">Date</th>
              <template v-if="view === 'mine'">
                <th scope="col" class="me c-mine">
                  <span class="road-code" :style="chipStyle(me?.color)">{{ me?.code }}</span>
                </th>
                <th scope="col">{{ label }}</th>
                <th scope="col"><span class="sr-only">Notes</span>🗨</th>
              </template>
              <template v-else>
                <th v-if="me" scope="col" class="me c-person c-own" :title="me.name">
                  <span class="road-code" :style="chipStyle(me.color)">{{ me.code }}</span>
                </th>
                <th scope="col" class="c-staff">{{ label }}</th>
                <th scope="col" class="c-staff">Fallback</th>
                <th scope="col" class="c-comment">Comment</th>
                <th scope="col" class="c-notes">Notes</th>
                <th
                  v-for="c in columns"
                  :key="c.id"
                  scope="col"
                  class="c-count"
                  :title="c.minimum !== null && c.minimum !== undefined ? `${c.name}: at least ${c.minimum}` : c.name"
                >
                  {{ c.name }}
                </th>
                <th v-for="p in others" :key="p.id" scope="col" class="c-person" :title="p.name">
                  <span class="road-code" :style="chipStyle(p.color)">{{ p.code }}</span>
                </th>
              </template>
            </tr>
          </thead>
          <tbody>
            <template v-for="r in rows" :key="r.key">
              <tr v-if="r.kind === 'year'" class="year">
                <td colspan="2" class="c-label">{{ r.label }}</td>
                <td :colspan="span - 2" />
              </tr>
              <tr v-else-if="r.kind === 'month'" class="month">
                <td colspan="2" class="c-label">{{ r.label }}</td>
                <td :colspan="span - 2" />
              </tr>
              <tr
                v-else
                :id="r.day.date === plan.today ? 'road-today' : undefined"
                class="day"
                :class="{ today: r.day.date === plan.today, past: r.day.date < plan.today, closed: r.day.closed }"
                :aria-current="r.day.date === plan.today ? 'date' : undefined"
                @click="open = r.day"
              >
                <td class="c-day">{{ r.day.weekday }}</td>
                <td class="c-date" :title="dateLine(r.day)">
                  <button
                    class="road-day-button"
                    :aria-label="`${r.day.weekday} ${planDate(r.day.date)}, open the day`"
                  >
                    <span class="road-date-line">
                      {{ planDate(r.day.date) }}
                      <span
                        v-if="view === 'team' && emptyCells(r.day)"
                        class="road-missing-mark"
                        :title="`${emptyCells(r.day)} empty`"
                        >!</span
                      >
                    </span>
                    <span class="road-hours" :class="{ holiday: r.day.holiday }">
                      <span v-if="r.day.date === plan.today" class="road-today-badge">Today</span>
                      {{ dateLine(r.day) }}
                    </span>
                  </button>
                </td>
                <template v-if="view === 'mine'">
                  <td v-if="r.day.closed" :colspan="3" class="road-muted">{{ r.day.holiday ?? 'closed' }}</td>
                  <template v-else>
                    <td class="me c-mine" :class="{ typed: !!mine(r.day) }" :style="chipStyle(mine(r.day)?.color)">
                      <template v-if="mine(r.day)">{{ mine(r.day)!.name }}</template>
                      <span v-else-if="r.day.missing" class="road-muted">○ not set</span>
                    </td>
                    <td>
                      <span
                        v-if="r.day.responsibleId"
                        class="road-code"
                        :style="chipStyle(colour(r.day.responsibleId))"
                        :title="staffTitle(r.day, 'responsible')"
                        >{{ code(r.day.responsibleId) }}</span
                      >
                    </td>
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
                </template>
                <template v-else>
                  <td
                    v-if="me"
                    class="me c-person c-own"
                    :class="{ typed: !!typeOf(r.day, me.id), missing: missing(r.day, me) }"
                    :style="chipStyle(typeOf(r.day, me.id)?.color)"
                    :title="cellTitle(r.day, me)"
                  >
                    {{ typeOf(r.day, me.id)?.code }}
                  </td>
                  <td
                    v-for="col in ['responsible', 'fallback'] as const"
                    :key="col"
                    class="c-staff"
                    :class="{ warn: !!staffWarning(r.day, col) }"
                    :title="staffTitle(r.day, col)"
                  >
                    <span
                      v-if="col === 'responsible' ? r.day.responsibleId : r.day.fallbackId"
                      class="road-code"
                      :style="chipStyle(colour(col === 'responsible' ? r.day.responsibleId : r.day.fallbackId))"
                      >{{ code(col === 'responsible' ? r.day.responsibleId : r.day.fallbackId) }}</span
                    >
                    <span v-else-if="staffWarning(r.day, col)" class="road-nobody">–</span>
                  </td>
                  <td class="c-comment" :title="r.day.comment ?? undefined">
                    <span class="road-ellipsis">{{ r.day.comment }}</span>
                  </td>
                  <td class="c-notes" :title="newest(r.day) ? notesText(r.day) : undefined">
                    <span v-if="newest(r.day)" class="road-note-line">
                      <span class="road-ellipsis">
                        <strong>{{ newest(r.day)!.note.author }}</strong> {{ newest(r.day)!.note.text }}
                      </span>
                      <span v-if="newest(r.day)!.more" class="road-note-more">+{{ newest(r.day)!.more }}</span>
                    </span>
                  </td>
                  <td
                    v-for="(c, i) in columns"
                    :key="c.id"
                    class="c-count"
                    :class="{ low: low(r.day, i) }"
                    :title="r.day.closed ? undefined : countTitle(r.day, i)"
                  >
                    <template v-if="!r.day.closed">
                      <span class="road-count-bar" :style="{ width: `${bar(r.day, i)}%` }" />
                      <span class="road-count-n">{{ count(r.day, i) }}</span>
                    </template>
                  </td>
                  <td
                    v-for="p in others"
                    :key="p.id"
                    class="c-person"
                    :class="{ typed: !!typeOf(r.day, p.id), missing: missing(r.day, p) }"
                    :style="chipStyle(typeOf(r.day, p.id)?.color)"
                    :title="cellTitle(r.day, p)"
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
