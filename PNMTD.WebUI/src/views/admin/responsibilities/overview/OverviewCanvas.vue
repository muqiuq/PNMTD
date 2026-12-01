<script setup lang="ts">
import Button from 'primevue/button'
import { computed, defineComponent, nextTick, onMounted, ref, watch } from 'vue'
import { personLabel, type ResponsibilityGlobal } from '@/api/responsibilities'
import { isColour, textOn } from '@/components/colours'
import type { Point } from '@/components/graph/forceLayout'
import { bendOf, edgePath } from '@/components/graph/geometry'
import { useMoving } from '@/components/graph/useMoving'
import { noteNodes } from '@/boards/boardMarkdown'
import { gridColumns, UNASSIGNED } from './arrange'
import { boxAt, cardPort, TITLE_FONT, SUMMARY_FONT, TITLE_STEP, SUMMARY_STEP, PADDING } from './cardGeometry'
import { usePanZoom } from '@/composables/usePanZoom'
import {
  collisionRadius,
  layoutOverview,
  nodeRadius,
  isCard,
  noteSize,
  type Lines,
  type NoteWidth,
  type OverviewEdge,
  type OverviewNode,
} from './overviewLayout'

/** A note as the canvas draws it: note:<id>, its Markdown, colour, width and top-left corner. */
export interface CanvasNote {
  id: string
  text: string
  colour: string
  width: NoteWidth
  x: number
  y: number
}

const props = defineProps<{
  nodes: OverviewNode[]
  edges: OverviewEdge[]
  global: ResponsibilityGlobal
  notes?: CanvasNote[]
  showNotes?: boolean
  focus?: string | null
  editable?: boolean
  /** Which of the escalation order the people's lines show, for the legend. */
  lineView?: Lines
  /** Arranged places not saved yet (docs/responsibilities-mcp-and-map-plan.md §5.4): fixed for the layout, as saved ones. */
  anchors?: ReadonlyMap<string, Point>
}>()
const linesNote: Record<Lines, string> = {
  responsible: 'Lines: the first in each escalation order',
  deputy: 'Lines: the second in each escalation order',
  both: 'Lines: the first two in each escalation order',
}
const selected = defineModel<string | null>('selected', { default: null })
const moved = defineModel<Map<string, Point>>('moved', { default: () => new Map() })
const emit = defineEmits<{ open: [id: string]; 'edit-note': [id: string] }>()

const svg = ref<SVGSVGElement | null>(null)
const pan = usePanZoom(svg)
// Notes are fixed bodies where they were saved (not where they are dragged), so nothing jumps while one moves.
const notePlaces = computed(
  () => new Map((props.notes ?? []).map((n) => [n.id, { ...noteSize(n.text, n.width), x: n.x, y: n.y }])),
)
const obstacles = computed(() => [...notePlaces.value].map(([id, n]) => ({ id, ...n })))
const width = () => svg.value?.getBoundingClientRect().width ?? 800
const columns = ref(3)
const computedLayout = computed(() =>
  layoutOverview(props.nodes, props.edges, obstacles.value, props.anchors, columns.value),
)
// Only another set of nodes fits anew (the map refreshes every minute); the moves stay until saved or discarded.
const nodeSet = computed(() => props.nodes.map((n) => n.id).join(','))
/** Where a node is now, or a note's top-left corner: its move, its saved place, or the layout's. */
function at(id: string): Point {
  const note = notePlaces.value.get(id)
  return (
    moved.value.get(id) ??
    (note ? { x: note.x, y: note.y } : null) ??
    computedLayout.value.nodes.get(id) ?? { x: 0, y: 0 }
  )
}

const MAX_LABEL = 28
const label = (n: OverviewNode) => {
  const text = n.kind === 'page' && n.number != null ? `KB-${n.number} ${n.name}` : n.name
  return text.length > MAX_LABEL ? `${text.slice(0, MAX_LABEL - 1)}…` : text
}
const kindLabel: Record<OverviewNode['kind'], string> = {
  responsibility: 'Responsibility',
  person: 'Person',
  host: 'Host',
  location: 'Location',
  page: 'Page',
}

const drawn = computed(() =>
  props.nodes.map((n) => ({
    ...n,
    p: at(n.id),
    r: nodeRadius(n.kind),
    unsaved: !!props.editable && n.kind === 'responsibility' && moved.value.has(n.id),
  })),
)
const byId = computed(() => new Map(drawn.value.map((n) => [n.id, n])))
const drawnNotes = computed(() =>
  (props.showNotes ? (props.notes ?? []) : []).map((n) => ({
    ...n,
    ...noteSize(n.text, n.width),
    p: at(n.id),
    unsaved: !!props.editable && moved.value.has(n.id),
    firstLine: n.text
      .split('\n')[0]!
      .replace(/[*_#>`]/g, '')
      .trim()
      .slice(0, 60),
  })),
)
/** A note's Markdown, as a board's note draws it; on the map without links, so a click moves or selects it. */
const NoteText = defineComponent({
  props: { markdown: { type: String, required: true } },
  setup: (p) => () => noteNodes(p.markdown, false),
})
const lines = computed(() =>
  props.edges
    .map((e, i) => {
      const a = byId.value.get(e.source)
      const b = byId.value.get(e.target)
      if (!a || !b) return null
      // A person who is both, say, the global responsible standing in and an inactive responsible: the lines bend apart.
      const twins = props.edges.filter((x) => x.source === e.source && x.target === e.target)
      return {
        ...e,
        a: a.p,
        b: b.card ? cardPort(b.p, a.p, b.card) : b.p,
        bend: bendOf(twins.indexOf(e), twins.length),
        key: `${e.kind}|${e.source}|${e.target}|${i}`,
      }
    })
    .filter((e): e is NonNullable<typeof e> => e !== null),
)

const hovered = ref<string | null>(null)
/** The selected or hovered node and what is next to it; the rest fades. */
const near = computed(() => {
  const id = hovered.value ?? selected.value
  if (!id || !byId.value.has(id)) return null
  const set = new Set([id])
  for (const e of props.edges) {
    if (e.source === id) set.add(e.target)
    if (e.target === id) set.add(e.source)
  }
  return set
})

function bounds() {
  const boxes = [
    ...drawn.value.map((n) => {
      const diameter = 2 * collisionRadius(n)
      return boxAt(n.p, n.card ?? { w: diameter, h: diameter })
    }),
    ...drawnNotes.value.map((n) => ({ ...n.p, w: n.w, h: n.h })),
  ]
  const marker = computedLayout.value.nodes.get(UNASSIGNED)
  if (marker) boxes.push(boxAt(marker, { w: 90, h: 32 }))
  if (!boxes.length) return computedLayout.value.bounds
  return {
    minX: Math.min(...boxes.map((b) => b.x)) - 6,
    minY: Math.min(...boxes.map((b) => b.y)) - 6,
    maxX: Math.max(...boxes.map((b) => b.x + b.w)) + 6,
    maxY: Math.max(...boxes.map((b) => b.y + b.h)) + 6,
  }
}
function fit() {
  pan.fit(bounds())
}
function showFocus(id?: string | null) {
  if (!id || !(byId.value.has(id) || (props.showNotes && notePlaces.value.has(id)))) return false
  pan.centre(at(id))
  selected.value = id
  return true
}
function initialView() {
  if (showFocus(props.focus)) return
  fit()
  const cards = props.nodes.filter(isCard)
  if (!cards.length || cards.some((n) => n.saved) || props.anchors?.size) return
  // Keep the first reading view legible even if a distant note or a linked host makes Fit very small.
  const phone = width() < 600
  if (!phone && pan.view.value.k >= 1) return
  const boxes = cards.map((n) => boxAt(at(n.id), n.card))
  const top = Math.min(...boxes.map((b) => b.y))
  const bottom = Math.max(...boxes.map((b) => b.y + b.h))
  const height = svg.value?.getBoundingClientRect().height ?? 600
  const margin = phone ? 24 : Math.max(24, (height - (bottom - top)) / 2)
  pan.view.value = { x: width() / 2, y: margin - top, k: 1 }
}
onMounted(() => {
  columns.value = gridColumns(width())
  nextTick(initialView)
})
watch(nodeSet, () => nextTick(initialView))
watch(
  () => props.focus,
  (id) => showFocus(id),
)

// --- moving (components/graph/useMoving.ts) -----------------------------------------------------------------------------
const { begin, move, end, release, nudge } = useMoving(moved, { at, toWorld: (e) => pan.toWorld(e) })
function up(id: string) {
  if (release()) selected.value = id
}
/** Enter selects a note; on a selected one it opens it for editing (with Edit). */
function enterNote(id: string) {
  if (selected.value === id && props.editable) emit('edit-note', id)
  else selected.value = id
}
/** Enter selects a node; on a selected responsibility it opens its page. */
function enter(n: OverviewNode) {
  if (selected.value === n.id && n.kind === 'responsibility') emit('open', n.id)
  else selected.value = n.id
}

const zoom = computed(() => pan.view.value.k)
const transform = computed(() => `translate(${pan.view.value.x} ${pan.view.value.y}) scale(${pan.view.value.k})`)
const fill = (n: OverviewNode) => (isColour(n.color) ? { fill: n.color } : {})
const ink = (n: OverviewNode) => (isColour(n.color) ? textOn(n.color) : undefined)

/** Where every node on the map is now: its move, its saved place, or the layout's. */
function positions(): Map<string, Point> {
  return new Map(drawn.value.map((n) => [n.id, n.p]))
}

/** The middle of what is shown, in the map's units: where a new note goes. */
function middle(): Point {
  const rect = svg.value?.getBoundingClientRect()
  return pan.toWorld({
    clientX: (rect?.left ?? 0) + (rect?.width ?? 800) / 2,
    clientY: (rect?.top ?? 0) + (rect?.height ?? 600) / 2,
  } as PointerEvent)
}

defineExpose({ fit, positions, middle, at, width })
</script>

<template>
  <div class="map">
    <svg
      ref="svg"
      class="canvas"
      role="group"
      aria-label="Responsibilities overview"
      data-testid="responsibilities-map"
      @wheel="pan.onWheel"
      @pointerdown="pan.onPointerDown"
      @pointermove="pan.onPointerMove"
      @pointerup="pan.onPointerUp"
      @pointercancel="pan.onPointerUp"
      @click.self="selected = null"
    >
      <g :transform="transform">
        <g
          v-for="n in drawnNotes"
          :key="n.id"
          class="note"
          :class="[`note-${n.colour.toLowerCase()}`, { chosen: selected === n.id }]"
          :transform="`translate(${n.p.x} ${n.p.y})`"
          :data-note="n.id"
          :data-unsaved="n.unsaved || undefined"
          role="button"
          tabindex="0"
          :aria-label="`Note ${n.firstLine}${n.unsaved ? ' (moved, not saved)' : ''}`"
          @pointerdown="(ev: PointerEvent) => begin(ev, [n.id])"
          @pointermove="move"
          @pointerup="up(n.id)"
          @pointercancel="end"
          @dblclick="editable && emit('edit-note', n.id)"
          @keydown.enter="enterNote(n.id)"
          @keydown="(ev: KeyboardEvent) => nudge(ev, [n.id])"
        >
          <rect v-if="n.unsaved" class="unsaved" x="-6" y="-6" :width="n.w + 12" :height="n.h + 12" rx="8" />
          <rect class="paper" :width="n.w" :height="n.h" rx="4" />
          <foreignObject :width="n.w" :height="n.h">
            <div xmlns="http://www.w3.org/1999/xhtml" class="note-text"><NoteText :markdown="n.text" /></div>
          </foreignObject>
        </g>
        <g
          v-for="e in lines"
          :key="e.key"
          class="edge"
          :class="[`kind-${e.kind}`, { faded: near && !(near.has(e.source) && near.has(e.target)) }]"
        >
          <path :d="edgePath(e.a, e.b, e.bend)" />
        </g>
        <text
          v-if="computedLayout.nodes.has(UNASSIGNED)"
          class="unassigned"
          text-anchor="middle"
          :x="at(UNASSIGNED).x"
          :y="at(UNASSIGNED).y"
        >
          Unassigned
        </text>
        <g
          v-for="n in drawn"
          :key="n.id"
          class="node"
          :class="[
            n.kind,
            {
              faded: near && !near.has(n.id),
              chosen: selected === n.id,
              inactive: n.inactive,
              plain: !isColour(n.color),
            },
          ]"
          :transform="`translate(${n.p.x} ${n.p.y})`"
          :data-node="n.id"
          :data-unsaved="n.unsaved || undefined"
          role="button"
          tabindex="0"
          :aria-label="`${kindLabel[n.kind]} ${n.name}${n.inactive ? ' (inactive)' : ''}${n.attention ? ' (needs attention)' : ''}${n.standsIn ? ' (global responsible stands in)' : ''}${n.summary ? ' · ' + n.summary : ''}${n.unsaved ? ' (moved, not saved)' : ''}`"
          @pointerdown="(ev: PointerEvent) => begin(ev, [n.id])"
          @pointermove="move"
          @pointerup="up(n.id)"
          @pointercancel="end"
          @pointerenter="hovered = n.id"
          @pointerleave="hovered = null"
          @dblclick="n.kind === 'responsibility' && emit('open', n.id)"
          @keydown.enter="enter(n)"
          @keydown="(ev: KeyboardEvent) => nudge(ev, [n.id])"
        >
          <title>{{ n.name }}{{ n.summary ? ` · ${n.summary}` : '' }}</title>
          <g v-if="n.card" :transform="`translate(${-n.card.w / 2} ${-n.card.h / 2})`">
            <rect
              v-if="n.unsaved"
              class="unsaved"
              x="-5"
              y="-5"
              :width="n.card.w + 10"
              :height="n.card.h + 10"
              rx="10"
            />
            <rect class="body" :width="n.card.w" :height="n.card.h" rx="6" />
            <rect x="1" y="5" width="3" :height="n.card.h - 10" rx="1.5" class="accent" :style="fill(n)" />
            <text class="card-title" :style="{ font: TITLE_FONT }">
              <tspan v-for="(line, i) in n.card.title" :key="i" :x="PADDING" :y="PADDING + 13 + i * TITLE_STEP">
                {{ line }}
              </tspan>
            </text>
            <text v-if="n.card.summary.length" class="card-summary" :style="{ font: SUMMARY_FONT }">
              <tspan
                v-for="(line, i) in n.card.summary"
                :key="i"
                :x="PADDING"
                :y="PADDING + n.card.title.length * TITLE_STEP + 16 + i * SUMMARY_STEP"
              >
                {{ line }}
              </tspan>
            </text>
            <text v-if="n.attention" class="mark" text-anchor="middle" :x="n.card.w - (n.standsIn ? 36 : 18)" y="23">
              ⚠
            </text>
            <g v-if="n.standsIn" class="badge" :transform="`translate(${n.card.w - 18} 18)`">
              <circle r="8" />
              <text text-anchor="middle" dy="3.5">G</text>
            </g>
          </g>
          <rect
            v-else-if="n.kind === 'page'"
            class="body"
            :x="-n.r"
            :y="-n.r"
            :width="2 * n.r"
            :height="2 * n.r"
            rx="3"
          />
          <circle v-else class="body" :r="n.r" :style="fill(n)" />
          <text v-if="n.kind === 'person'" class="code" text-anchor="middle" dy="4" :style="{ fill: ink(n) }">
            {{ n.code }}
          </text>
          <text
            v-if="!n.card && (zoom > 0.6 || selected === n.id || hovered === n.id)"
            class="label"
            :y="n.r + 14"
            text-anchor="middle"
          >
            {{ label(n) }}
          </text>
        </g>
      </g>
    </svg>
    <div class="global" data-test="overview-global">
      <template v-if="global.responsible || global.deputy">
        <div><span class="muted">Global responsible</span> {{ personLabel(global.responsible) }}</div>
        <div><span class="muted">Global deputy</span> {{ personLabel(global.deputy) }}</div>
      </template>
      <span v-else class="muted">No global responsible is set.</span>
    </div>
    <div class="bar">
      <slot name="bar" />
    </div>
    <div class="controls">
      <slot name="controls" />
      <Button icon="pi pi-plus" size="small" severity="secondary" aria-label="Zoom in" @click="pan.zoomBy(1.25)" />
      <Button icon="pi pi-minus" size="small" severity="secondary" aria-label="Zoom out" @click="pan.zoomBy(0.8)" />
      <Button label="Fit" size="small" severity="secondary" @click="fit" />
    </div>
    <div class="legend muted">
      <span
        ><svg width="28" height="8"><line x1="0" y1="4" x2="28" y2="4" class="legend-line" stroke-width="2" /></svg>
        responsible</span
      >
      <span>
        <svg width="28" height="8">
          <line x1="0" y1="4" x2="28" y2="4" class="legend-line" stroke-width="2" stroke-dasharray="6 4" />
        </svg>
        deputy
      </span>
      <span>
        <svg width="28" height="8">
          <line x1="0" y1="4" x2="28" y2="4" class="legend-line warn" stroke-width="2" stroke-dasharray="2 4" />
        </svg>
        global, standing in
      </span>
      <span>
        <svg width="28" height="8"><line x1="0" y1="4" x2="28" y2="4" class="legend-line thin" stroke-width="1" /></svg>
        linked
      </span>
      <span v-if="lineView" data-test="overview-lines-note">{{ linesNote[lineView] }}</span>
    </div>
  </div>
</template>

<style scoped>
.map {
  display: grid;
  grid-template: 'global bar' auto 'canvas canvas' minmax(0, 1fr) 'legend controls' auto / minmax(0, 1fr) auto;
  border: 1px solid var(--pnmt-border);
  border-radius: 6px;
  background: var(--pnmt-panel);
  overflow: hidden;
  height: calc(100vh - 17rem);
  min-height: 420px;
}

.canvas {
  grid-area: canvas;
  width: 100%;
  height: 100%;
  touch-action: none;
  cursor: grab;
  user-select: none;
}

.edge path {
  fill: none;
  stroke: var(--pnmt-text);
  stroke-width: 2;
  opacity: 0.55;
}

.edge.kind-deputy path {
  stroke-dasharray: 6 4;
}

.edge.kind-global path {
  stroke: var(--pnmt-warn);
  stroke-dasharray: 2 4;
  opacity: 0.9;
}

.edge.kind-link path {
  stroke: var(--pnmt-muted);
  stroke-width: 1;
}

.node {
  cursor: pointer;
}

.node:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: 2px;
}

.node .body {
  fill: var(--pnmt-none-soft);
  stroke: var(--pnmt-border);
  stroke-width: 1.5;
}

/* Without a colour: neutral, the outline dashed. */
.node.responsibility.plain .body {
  stroke: var(--pnmt-muted);
  stroke-dasharray: 4 3;
}

.node.responsibility .body {
  fill: var(--pnmt-panel);
  stroke-width: 1.5;
}

.node.person .body {
  fill: var(--pnmt-panel);
  stroke: var(--pnmt-text);
}

.node.person:not(.plain) .body {
  stroke: var(--pnmt-border);
}

.node.inactive {
  opacity: 0.55;
}

.node.host .body,
.node.location .body,
.node.page .body {
  fill: var(--pnmt-panel);
  stroke: var(--pnmt-muted);
}

.node.chosen .body {
  stroke: var(--p-primary-color);
  stroke-width: 4;
}

/* Notes: paper in their colour, the text cut at the edge; the side panel shows all of it. */
.note {
  cursor: move;
}

.note:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: 2px;
}

.note .paper {
  fill: var(--pnmt-note-yellow);
  stroke: var(--pnmt-border);
  stroke-width: 1;
}

.note.note-green .paper {
  fill: var(--pnmt-note-green);
}

.note.note-blue .paper {
  fill: var(--pnmt-note-blue);
}

.note.note-pink .paper {
  fill: var(--pnmt-note-pink);
}

.note.note-purple .paper {
  fill: var(--pnmt-note-purple);
}

.note.note-grey .paper {
  fill: var(--pnmt-note-grey);
}

.note.chosen .paper {
  stroke: var(--p-primary-color);
  stroke-width: 3;
}

.note foreignObject {
  pointer-events: none;
}

.note-text {
  height: 100%;
  overflow: hidden;
  padding: 8px 10px;
  color: var(--pnmt-text);
  font-size: 12px;
  line-height: 17px;
  overflow-wrap: anywhere;
}

.note-text :deep(p),
.note-text :deep(ul),
.note-text :deep(ol) {
  margin: 0 0 4px;
}

.note-text :deep(ul),
.note-text :deep(ol) {
  padding-left: 16px;
}

.note .unsaved {
  fill: none;
  stroke: var(--p-primary-color);
  stroke-width: 2;
  stroke-dasharray: 4 3;
}

/* Moved, not saved yet: what Save layout will write. */
.node .unsaved {
  fill: none;
  stroke: var(--p-primary-color);
  stroke-width: 2;
  stroke-dasharray: 4 3;
}

.node .code {
  fill: var(--pnmt-text);
  font-size: 10px;
  font-weight: 700;
  pointer-events: none;
}

.node .mark {
  fill: var(--pnmt-text);
  font-size: 16px;
  pointer-events: none;
}

.node .badge circle {
  fill: var(--pnmt-warn);
  stroke: var(--pnmt-panel);
  stroke-width: 1.5;
}

.node .badge text {
  fill: #000;
  font-size: 9px;
  font-weight: 700;
  pointer-events: none;
}

.node .label {
  fill: var(--pnmt-text);
  font-size: 11px;
  paint-order: stroke;
  stroke: var(--pnmt-panel);
  stroke-width: 3px;
}

.node .accent,
.card-summary,
.unassigned {
  fill: var(--pnmt-muted);
}
.card-title {
  fill: var(--pnmt-text);
}
.unassigned {
  font-size: 13px;
}

.faded {
  opacity: 0.2;
}

.global {
  grid-area: global;
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 4px 16px;
  padding: 8px 12px;
  font-size: 0.857rem;
}

.global .muted {
  margin-right: var(--pnmt-space-1);
}

.controls {
  grid-area: controls;
  display: flex;
  align-items: center;
  justify-content: flex-end;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1);
  padding: 6px 8px;
}

.bar {
  grid-area: bar;
  align-self: center;
  justify-self: end;
  max-width: 100%;
}

.legend {
  grid-area: legend;
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 4px 12px;
  padding: 6px 8px;
  font-size: 0.786rem;
}

.legend span {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
}

.legend-line {
  stroke: var(--pnmt-text);
}

.legend-line.warn {
  stroke: var(--pnmt-warn);
}

.legend-line.thin {
  stroke: var(--pnmt-muted);
}
@media (max-width: 799px) {
  .map {
    grid-template: 'global' auto 'bar' auto 'canvas' minmax(0, 1fr) 'controls' auto 'legend' auto / minmax(0, 1fr);
  }
}
@media (max-width: 599px) {
  .map {
    height: max(480px, 75dvh);
  }
}
</style>
