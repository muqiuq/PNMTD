<script setup lang="ts">
import { keepPreviousData, useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import ProgressSpinner from 'primevue/progressspinner'
import { computed, ref } from 'vue'
import { checklistInsightKeys, checklistInsightsApi } from '@/api/checklistInsights'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import {
  calendarMonths,
  calendarSummary,
  cellLabel,
  monthsEnding,
  shiftMonth,
  toneGlyph,
  toneLabel,
  tones,
} from './calendar'

/**
 * A checklist's run calendar (docs/checklists-plan.md §8.2): a month per row, a column per day, and within each month a line per
 * assignment (Morning and Evening as two), so that a forgotten evening shows at a glance. Each occurrence is a square in its run's tone
 * (green done, amber late or with problems, red missed, grey skipped, outlined open or waiting) with a glyph beside the colour, and links to
 * its run; the runs when needed are dots. Three months at a time, earlier and later by three.
 */
const props = withDefaults(defineProps<{ checklistId: string; monthsShown?: number }>(), { monthsShown: 3 })

/** The last month shown, as its first day; null: the server's, this month. */
const end = ref<string | null>(null)
const range = computed(() => (end.value ? monthsEnding(end.value, props.monthsShown) : {}))
const query = useQuery({
  queryKey: computed(() => checklistInsightKeys.calendar(props.checklistId, range.value)),
  queryFn: () => checklistInsightsApi.calendar(props.checklistId, range.value),
  placeholderData: keepPreviousData,
})
const calendar = computed(() => query.data.value)
const months = computed(() => (calendar.value ? calendarMonths(calendar.value) : []))
const summary = computed(() => (calendar.value ? calendarSummary(calendar.value) : ''))
const hasRows = computed(() => !!calendar.value?.rows.length)
const later = computed(() => !!calendar.value && calendar.value.to < calendar.value.today)

function move(by: number) {
  const current = calendar.value?.to
  if (current) end.value = shiftMonth(current, by * props.monthsShown)
}
const run = (runId: string) => ({ name: 'checklist-run', params: { runId } })
</script>

<template>
  <section class="checklist-calendar" aria-labelledby="checklist-calendar-title" data-test="checklist-calendar">
    <header class="head">
      <h3 id="checklist-calendar-title" class="title">Calendar</h3>
      <ul class="legend" aria-label="Legend">
        <li v-for="t in tones" :key="t" class="key">
          <span class="mark" :data-tone="t" aria-hidden="true">{{ toneGlyph[t] }}</span>
          {{ toneLabel[t] }}
        </li>
        <li class="key"><span class="dot" data-tone="Done" aria-hidden="true" /> When needed</li>
      </ul>
      <span class="nav">
        <Button
          icon="pi pi-angle-left"
          :label="`${monthsShown} months earlier`"
          size="small"
          text
          :disabled="!calendar"
          data-test="calendar-earlier"
          @click="move(-1)"
        />
        <Button
          icon="pi pi-angle-right"
          icon-pos="right"
          label="Later"
          size="small"
          text
          :disabled="!later"
          data-test="calendar-later"
          @click="move(1)"
        />
      </span>
    </header>

    <ErrorState v-if="query.isError.value" :error="query.error.value" what="the calendar" @retry="query.refetch()" />
    <div v-else-if="!calendar" class="loading"><ProgressSpinner style="width: 2rem; height: 2rem" /></div>
    <EmptyState
      v-else-if="!hasRows"
      icon="pi pi-calendar"
      title="Nothing to show yet"
      text="This checklist has no assignments and no runs in these months."
    />
    <template v-else>
      <p class="muted summary" data-test="calendar-summary">{{ summary }}</p>
      <div class="scroll">
        <table v-for="month in months" :key="month.key" class="month" :data-month="month.key">
          <caption>
            {{
              month.label
            }}
          </caption>
          <thead>
            <tr>
              <th scope="col" class="name"><span class="visually-hidden">Assignment</span></th>
              <th
                v-for="d in month.days"
                :key="d.day"
                scope="col"
                class="day"
                :class="{ weekend: d.weekend, today: d.today }"
                :aria-current="d.today ? 'date' : undefined"
              >
                {{ d.day }}
              </th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in month.rows" :key="row.key" :data-row="row.name">
              <th scope="row" class="name" :class="{ off: !row.enabled }">
                {{ row.name }}<span v-if="!row.enabled" class="muted"> (off)</span>
              </th>
              <td
                v-for="(runs, i) in row.days"
                :key="i"
                class="cell"
                :class="{
                  weekend: month.days[i]!.weekend,
                  today: month.days[i]!.today,
                  outside: !month.days[i]!.inRange,
                }"
              >
                <span v-if="runs.length" class="runs" :class="{ dots: row.whenNeeded }">
                  <RouterLink
                    v-for="cell in runs"
                    :key="cell.runId"
                    :to="run(cell.runId)"
                    :class="row.whenNeeded ? 'dot' : 'mark'"
                    :data-tone="cell.tone"
                    :data-state="cell.state"
                    :aria-label="cellLabel(row.name, cell)"
                    :title="cellLabel(row.name, cell)"
                    data-test="calendar-run"
                    >{{ row.whenNeeded ? '' : toneGlyph[cell.tone] }}</RouterLink
                  >
                </span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </template>
  </section>
</template>

<style scoped>
.checklist-calendar {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2) var(--pnmt-space-4);
}

.title {
  margin: 0;
  font-size: 1rem;
}

.legend {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1) var(--pnmt-space-3);
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 0.857rem;
  color: var(--pnmt-muted);
}

.key {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
}

.nav {
  margin-left: auto;
  display: inline-flex;
}

.summary {
  margin: 0;
  font-size: 0.857rem;
}

.loading {
  padding: var(--pnmt-space-3);
}

.scroll {
  overflow-x: auto;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.month {
  border-collapse: separate;
  border-spacing: 2px;
  font-size: 0.786rem;
}

caption {
  text-align: left;
  font-weight: 600;
  font-size: 0.857rem;
  padding-bottom: 2px;
}

th.name {
  text-align: left;
  font-weight: 500;
  padding-right: var(--pnmt-space-2);
  white-space: nowrap;
  min-width: 7rem;
  max-width: 12rem;
  overflow: hidden;
  text-overflow: ellipsis;
}

th.name.off {
  color: var(--pnmt-muted);
}

th.day {
  width: 18px;
  min-width: 18px;
  font-weight: 400;
  color: var(--pnmt-muted);
  text-align: center;
}

th.day.weekend,
td.weekend {
  background: var(--pnmt-none-soft);
}

th.day.today {
  color: var(--pnmt-text);
  font-weight: 700;
}

td.cell {
  width: 18px;
  height: 18px;
  padding: 0;
  text-align: center;
  vertical-align: middle;
  border-radius: 3px;
}

td.today {
  box-shadow: inset 0 0 0 1px var(--pnmt-text);
}

td.outside {
  opacity: 0.35;
}

.runs {
  display: inline-flex;
  gap: 1px;
  align-items: center;
  justify-content: center;
}

/* A square per occurrence: the run's tone, its glyph in the surface's ink; open runs outlined only. */
.mark {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 16px;
  height: 16px;
  border-radius: 4px;
  font-size: 0.7rem;
  font-weight: 700;
  line-height: 1;
  text-decoration: none;
  color: var(--pnmt-panel);
  background: var(--pnmt-none);
  border: 2px solid transparent;
}

.runs:not(.dots) .mark + .mark {
  width: 8px;
}

.mark[data-tone='Done'] {
  background: var(--pnmt-ok);
}

.mark[data-tone='Attention'] {
  background: var(--pnmt-warn);
}

.mark[data-tone='Missed'] {
  background: var(--pnmt-fail);
}

.mark[data-tone='Skipped'] {
  background: var(--pnmt-none);
}

.mark[data-tone='Open'] {
  background: transparent;
  border-color: var(--pnmt-muted);
}

.dot {
  display: inline-block;
  width: 8px;
  height: 8px;
  border-radius: 50%;
  background: var(--pnmt-ok);
}

.dot[data-tone='Attention'] {
  background: var(--pnmt-warn);
}

.dot[data-tone='Missed'] {
  background: var(--pnmt-fail);
}

.dot[data-tone='Skipped'] {
  background: var(--pnmt-none);
}

.dot[data-tone='Open'] {
  background: transparent;
  box-shadow: inset 0 0 0 2px var(--pnmt-muted);
}

a.mark:focus-visible,
a.dot:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: 1px;
}

.visually-hidden {
  position: absolute;
  width: 1px;
  height: 1px;
  overflow: hidden;
  clip: rect(0 0 0 0);
  white-space: nowrap;
}
</style>
