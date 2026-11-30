<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { RouteLocationRaw } from 'vue-router'

/**
 * A page's subpages as tabs, each a link with its own route (§6.2), so a tab can be linked and opened anew. A badge in the
 * danger tone is red: a server's OS updates with a high-risk update or a failure (docs/linux-os-updates-plan.md §10.1).
 */
const props = defineProps<{
  items: {
    key: string
    label: string
    icon?: string
    to: RouteLocationRaw
    badge?: string | number | null
    tone?: 'danger' | null
  }[]
  active: string
  label: string
  /** Many tabs (Admin → Cookie): a second line instead of scrolling, where the tabs past the edge would be hidden. */
  wrap?: boolean
}>()

const nav = ref<HTMLElement | null>(null)
const viewport = ref<HTMLElement | null>(null)
const row = ref<HTMLElement | null>(null)
const overflowing = ref(false)
const canScrollLeft = ref(false)
const canScrollRight = ref(false)
let observer: ResizeObserver | undefined
let lastRevealOffset = 0

function updateEdges() {
  const el = viewport.value
  if (!el) return
  canScrollLeft.value = el.scrollLeft > 1
  canScrollRight.value = el.scrollWidth - el.clientWidth - el.scrollLeft > 1
}

function revealActive() {
  const el = viewport.value
  const active = row.value?.querySelector<HTMLElement>('.tab.active')
  if (overflowing.value && el && active) {
    const link = active.getBoundingClientRect()
    const view = el.getBoundingClientRect()
    if (link.left < view.left) el.scrollLeft += Math.floor(link.left - view.left)
    else if (link.right > view.right) el.scrollLeft += Math.ceil(link.right - view.right)
    lastRevealOffset = el.scrollLeft
  }
}

function measure() {
  const el = viewport.value
  if (!nav.value || !row.value || !el) return
  // Use the full nav width so showing the buttons cannot itself keep the row overflowing.
  overflowing.value = !props.wrap && row.value.offsetWidth > nav.value.clientWidth
  // Badges and fonts can arrive after a deep link opens. Follow it until the user scrolls elsewhere.
  const previous = Math.min(lastRevealOffset, el.scrollWidth - el.clientWidth)
  if (Math.abs(el.scrollLeft - previous) <= 1) revealActive()
  updateEdges()
}

function scrollTabs(direction: number) {
  const el = viewport.value
  if (el) el.scrollBy(direction * el.clientWidth * 0.8, 0)
}

watch(
  [overflowing, () => props.active],
  () => {
    revealActive()
    updateEdges()
  },
  { flush: 'post' },
)

onMounted(() => {
  measure()
  if (typeof ResizeObserver !== 'undefined' && nav.value && row.value) {
    observer = new ResizeObserver(measure)
    observer.observe(nav.value)
    observer.observe(row.value)
  }
})
onBeforeUnmount(() => observer?.disconnect())
</script>

<template>
  <nav ref="nav" class="tab-nav" :class="{ wrap }" :aria-label="label">
    <button
      v-if="overflowing"
      type="button"
      class="scroll-button"
      aria-label="Scroll tabs left"
      :disabled="!canScrollLeft"
      @click="scrollTabs(-1)"
    >
      <i class="pi pi-chevron-left" aria-hidden="true" />
    </button>
    <div ref="viewport" class="tab-viewport" @scroll.passive="updateEdges">
      <div ref="row" class="tab-row">
        <RouterLink
          v-for="item in items"
          :key="item.key"
          :to="item.to"
          class="tab"
          :class="{ active: item.key === active }"
          :aria-current="item.key === active ? 'page' : undefined"
        >
          <i v-if="item.icon" :class="item.icon" aria-hidden="true" />
          <span>{{ item.label }}</span>
          <span v-if="item.badge" class="badge" :class="item.tone ? `tone-${item.tone}` : undefined">{{
            item.badge
          }}</span>
        </RouterLink>
      </div>
    </div>
    <button
      v-if="overflowing"
      type="button"
      class="scroll-button"
      aria-label="Scroll tabs right"
      :disabled="!canScrollRight"
      @click="scrollTabs(1)"
    >
      <i class="pi pi-chevron-right" aria-hidden="true" />
    </button>
  </nav>
</template>

<style scoped>
.tab-nav {
  display: flex;
  min-width: 0;
  border-bottom: 1px solid var(--pnmt-border);
}

.tab-viewport {
  min-width: 0;
  flex: 1;
  overflow-x: auto;
  scrollbar-width: none;
}

.tab-row {
  display: flex;
  width: max-content;
  gap: var(--pnmt-space-1);
}

.wrap .tab-row {
  width: auto;
  flex-wrap: wrap;
}

.wrap .tab-viewport {
  overflow-x: visible;
}

.scroll-button {
  flex: none;
  width: 2.25rem;
  border: 0;
  border-radius: var(--p-border-radius-sm);
  background: transparent;
  color: var(--pnmt-text);
  cursor: pointer;
}

.scroll-button:hover:enabled {
  background: var(--p-content-hover-background);
}

.scroll-button:disabled {
  opacity: 0.35;
  cursor: default;
}

.tab:focus-visible,
.scroll-button:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: -2px;
}

.tab {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  color: var(--pnmt-muted);
  font-weight: 500;
  white-space: nowrap;
  border-bottom: 2px solid transparent;
}

.tab:hover {
  color: var(--pnmt-text);
  text-decoration: none;
}

.tab.active {
  color: var(--p-primary-color);
  border-bottom-color: var(--p-primary-color);
}

.tab i {
  font-size: 0.9rem;
}

.badge {
  font-size: 0.786rem;
  font-weight: 600;
  padding: 0 0.4rem;
  border-radius: 999px;
  background: var(--pnmt-none-soft);
  color: var(--pnmt-text);
}

.badge.tone-danger {
  background: var(--pnmt-fail-soft);
  color: var(--pnmt-fail);
}
</style>
