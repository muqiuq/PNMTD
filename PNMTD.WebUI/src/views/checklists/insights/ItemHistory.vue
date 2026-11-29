<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Tag from 'primevue/tag'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import {
  checklistInsightKeys,
  checklistInsightsApi,
  type ChecklistItemHistory,
  type ChecklistRange,
} from '@/api/checklistInsights'
import ErrorState from '@/components/ErrorState.vue'
import { dayLabel } from './calendar'
import {
  formatNumber,
  historySummary,
  lineChart,
  outcomeGlyph,
  outcomeKeyLabel,
  outcomeOf,
  pointLabel,
  rangeText,
} from './history'

/**
 * One item's history (docs/checklists-plan.md §8.2), followed by its key across revisions: a Value item as a small line over its runs with
 * its expected range as a band, the values out of range marked amber with a ring; a Check or Text item as a row of outcomes, each a square
 * with a glyph. Every run links to it, and shows what was answered, who and the comment on hover and on focus. With `history` given (the
 * list's), it reads nothing itself.
 */
const props = withDefaults(
  defineProps<{
    checklistId: string
    itemKey: string
    history?: ChecklistItemHistory | null
    range?: ChecklistRange
    height?: number
  }>(),
  { history: null, range: () => ({}), height: 96 },
)

const query = useQuery({
  queryKey: computed(() => checklistInsightKeys.item(props.checklistId, props.itemKey, props.range)),
  queryFn: () => checklistInsightsApi.item(props.checklistId, props.itemKey, props.range),
  enabled: computed(() => !props.history),
})
const item = computed(() => props.history ?? query.data.value ?? null)
const isValue = computed(() => item.value?.kind === 'Value')
const rangeLabel = computed(() => (item.value ? rangeText(item.value.min, item.value.max, item.value.unit) : null))
const summary = computed(() => (item.value ? historySummary(item.value) : ''))
const run = (runId: string) => ({ name: 'checklist-run', params: { runId } })

// --- the line -----------------------------------------------------------------------------------------------------------------
const root = ref<HTMLElement | null>(null)
const width = ref(480)
let observer: ResizeObserver | undefined
function observe() {
  observer?.disconnect()
  if (!root.value) return
  width.value = root.value.clientWidth || width.value
  if (typeof ResizeObserver !== 'undefined') {
    observer = new ResizeObserver((entries) => (width.value = entries[0]?.contentRect.width || width.value))
    observer.observe(root.value)
  }
}
onMounted(observe)
onBeforeUnmount(() => observer?.disconnect())
const table = ref(false)
watch([table, isValue], () => void nextTick(observe))

const box = computed(() => ({
  width: Math.max(240, Math.round(width.value)),
  height: props.height,
  left: 36,
  right: 8,
  top: 8,
  bottom: 18,
}))
const chart = computed(() =>
  item.value && isValue.value ? lineChart(item.value.points, item.value.min, item.value.max, box.value) : null,
)
const first = computed(() => item.value?.points[0]?.date ?? null)
const last = computed(() => item.value?.points.at(-1)?.date ?? null)

const active = ref<number | null>(null)
const tip = computed(() => {
  const i = active.value
  const point = i === null ? null : item.value?.points[i]
  const slot = i === null ? null : chart.value?.slots[i]
  if (!point || !slot || !item.value) return null
  const flip = slot.x + 240 > box.value.width
  return {
    text: pointLabel(item.value, point),
    style: {
      left: `${flip ? slot.x - 8 : slot.x + 8}px`,
      top: '0px',
      transform: flip ? 'translateX(-100%)' : undefined,
    },
  }
})
</script>

<template>
  <article class="item-history" :data-item="itemKey" data-test="item-history">
    <ErrorState
      v-if="!history && query.isError.value"
      :error="query.error.value"
      what="the item's history"
      @retry="query.refetch()"
    />
    <template v-else-if="item">
      <header class="head">
        <span class="text">{{ item.text }}</span>
        <Tag v-if="item.removed" value="No longer asked" severity="secondary" />
        <span class="muted detail">{{
          rangeLabel ? `Expected ${rangeLabel}` : item.kind === 'Value' && item.unit ? item.unit : ''
        }}</span>
        <Button
          v-if="item.points.length"
          :label="table ? 'Show as chart' : 'Show as table'"
          :icon="table ? 'pi pi-chart-line' : 'pi pi-table'"
          size="small"
          text
          :aria-pressed="table"
          data-test="history-table-toggle"
          @click="table = !table"
        />
      </header>
      <p class="muted summary">{{ summary }}</p>

      <table v-if="table" class="answers" data-test="history-table">
        <thead>
          <tr>
            <th scope="col">Day</th>
            <th scope="col">Run</th>
            <th scope="col">{{ isValue ? `Value${item.unit ? ` (${item.unit})` : ''}` : 'Answer' }}</th>
            <th scope="col">Comment</th>
            <th scope="col">By</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in item.points" :key="p.runId">
            <td>{{ p.date ? dayLabel(p.date) : '–' }}</td>
            <td>
              <RouterLink :to="run(p.runId)">{{ p.assignment ?? 'When needed' }}</RouterLink>
            </td>
            <td>
              {{
                isValue && p.number != null
                  ? formatNumber(p.number) + (p.outOfRange ? ' (out of range)' : '')
                  : item.kind === 'Text' && p.value
                    ? p.value
                    : outcomeKeyLabel[outcomeOf(p)]
              }}
            </td>
            <td>{{ p.comment ?? '' }}</td>
            <td>{{ p.byName ?? '' }}</td>
          </tr>
        </tbody>
      </table>

      <div v-else-if="!item.points.length" class="muted none">No answers in this range.</div>

      <div v-else-if="isValue && chart" ref="root" class="plot">
        <svg
          :width="box.width"
          :height="box.height"
          :viewBox="`0 0 ${box.width} ${box.height}`"
          role="group"
          :aria-label="`${item.text}: ${summary}`"
          class="svg"
        >
          <rect
            v-if="chart.band"
            class="band"
            :x="box.left"
            :width="box.width - box.left - box.right"
            :y="chart.band.y1"
            :height="Math.max(0, chart.band.y2 - chart.band.y1)"
            aria-hidden="true"
          />
          <g class="edges" aria-hidden="true">
            <g v-for="e in chart.edges" :key="e.label + e.y">
              <line :x1="box.left" :x2="box.width - box.right" :y1="e.y" :y2="e.y" />
              <text :x="box.left - 4" :y="e.y + 4" text-anchor="end">{{ e.label }}</text>
            </g>
          </g>
          <line
            class="baseline"
            :x1="box.left"
            :x2="box.width - box.right"
            :y1="box.height - box.bottom"
            :y2="box.height - box.bottom"
            aria-hidden="true"
          />
          <path class="line" :d="chart.path" aria-hidden="true" />
          <g
            v-for="(slot, i) in chart.slots"
            :key="item.points[i]!.runId"
            class="point"
            :class="{ active: active === i }"
            tabindex="0"
            role="img"
            :aria-label="pointLabel(item, item.points[i]!)"
            data-test="history-point"
            @pointerenter="active = i"
            @pointerleave="active = null"
            @focus="active = i"
            @blur="active = null"
          >
            <rect
              class="hit"
              :x="slot.x - slot.width / 2"
              :y="0"
              :width="slot.width"
              :height="box.height - box.bottom"
            />
            <template v-for="mark in chart.marks.filter((m) => m.index === i)" :key="mark.index">
              <circle class="marker" :class="{ out: mark.outOfRange }" :cx="mark.x" :cy="mark.y" r="4" />
            </template>
          </g>
          <g class="x-axis" aria-hidden="true">
            <text v-if="first" :x="box.left" :y="box.height - 4" text-anchor="start">{{ dayLabel(first) }}</text>
            <text v-if="last && last !== first" :x="box.width - box.right" :y="box.height - 4" text-anchor="end">
              {{ dayLabel(last) }}
            </text>
          </g>
        </svg>
        <div v-if="tip" class="tooltip" :style="tip.style" aria-hidden="true">{{ tip.text }}</div>
        <p class="legend muted" aria-hidden="true">
          <span class="key"><span class="line-key" />{{ item.unit ? `Value (${item.unit})` : 'Value' }}</span>
          <span v-if="rangeLabel" class="key"><span class="band-key" />Expected range</span>
          <span class="key"><span class="out-key" />Out of range</span>
        </p>
      </div>

      <ol v-else class="outcomes" :aria-label="`${item.text}: ${summary}`">
        <li v-for="p in item.points" :key="p.runId">
          <RouterLink
            :to="run(p.runId)"
            class="outcome"
            :data-outcome="outcomeOf(p)"
            :aria-label="pointLabel(item, p)"
            :title="pointLabel(item, p)"
            data-test="history-outcome"
            >{{ outcomeGlyph[outcomeOf(p)] }}</RouterLink
          >
        </li>
      </ol>
    </template>
  </article>
</template>

<style scoped>
.item-history {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}

.head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.text {
  font-weight: 500;
}

.detail,
.summary,
.none {
  font-size: 0.857rem;
}

.head :deep(.p-button) {
  margin-left: auto;
}

.summary {
  margin: 0;
}

.plot {
  position: relative;
}

.svg {
  display: block;
  overflow: visible;
}

.band {
  fill: var(--pnmt-chart-mid);
}

.edges line {
  stroke: var(--pnmt-border);
  stroke-dasharray: 3 3;
}

.edges text,
.x-axis text {
  fill: var(--pnmt-muted);
  font-size: 10px;
}

.baseline {
  stroke: var(--pnmt-border);
}

.line {
  fill: none;
  stroke: var(--pnmt-chart-seq-5);
  stroke-width: 2;
  stroke-linejoin: round;
}

.hit {
  fill: transparent;
}

.point:focus-visible {
  outline: none;
}

.point:focus-visible .hit,
.point.active .hit {
  fill: color-mix(in srgb, var(--pnmt-text) 6%, transparent);
}

/* 8 px markers with a 2 px surface ring; out of range amber, larger by its ring. */
.marker {
  fill: var(--pnmt-chart-seq-5);
  stroke: var(--pnmt-panel);
  stroke-width: 2;
}

.marker.out {
  fill: var(--pnmt-warn);
  stroke: var(--pnmt-warn);
  stroke-width: 2;
  r: 5;
}

.tooltip {
  position: absolute;
  z-index: 2;
  max-width: 240px;
  padding: 4px 8px;
  border: 1px solid var(--pnmt-border);
  border-radius: 6px;
  background: var(--pnmt-panel);
  color: var(--pnmt-text);
  font-size: 0.786rem;
  pointer-events: none;
  box-shadow: 0 2px 6px rgb(0 0 0 / 12%);
}

.legend {
  display: flex;
  gap: var(--pnmt-space-3);
  margin: 2px 0 0;
  font-size: 0.786rem;
}

.key {
  display: inline-flex;
  align-items: center;
  gap: 4px;
}

.line-key {
  width: 14px;
  height: 2px;
  background: var(--pnmt-chart-seq-5);
}

.band-key {
  width: 14px;
  height: 8px;
  background: var(--pnmt-chart-mid);
  border: 1px dashed var(--pnmt-border);
}

.out-key {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: var(--pnmt-warn);
}

.outcomes {
  display: flex;
  flex-wrap: wrap;
  gap: 2px;
  margin: 2px 0 0;
  padding: 0;
  list-style: none;
}

.outcome {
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
  border: 2px solid transparent;
}

.outcome[data-outcome='Done'] {
  background: var(--pnmt-ok);
}

.outcome[data-outcome='Problem'] {
  background: var(--pnmt-warn);
}

.outcome[data-outcome='NotApplicable'] {
  background: var(--pnmt-none);
}

.outcome[data-outcome='None'] {
  border-color: var(--pnmt-muted);
}

.outcome[data-outcome='Missed'] {
  border-color: var(--pnmt-fail);
  color: var(--pnmt-fail);
}

.outcome:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: 1px;
}

.answers {
  border-collapse: collapse;
  font-size: 0.857rem;
}

.answers th,
.answers td {
  text-align: left;
  padding: 2px var(--pnmt-space-2) 2px 0;
  border-bottom: 1px solid var(--pnmt-border);
}
</style>
