<script setup lang="ts" generic="T extends { id: string; name: string; line: string }">
/**
 * A grid of tiles to choose one from (docs/user-designs-plan.md §6), as panag's theme picker: five in a row, two below 900 px, one
 * below 420 px; each with a preview (the slot), its name and line. Native radios: arrow keys and Space choose, a click on the tile
 * too. The chosen tile has an outline and a check, a focused one a dashed ring, so neither is told by colour alone. Shared by the
 * user's design picker and a board's theme picker; neither's handlers live here.
 */
const model = defineModel<string>({ required: true })
defineProps<{
  items: readonly T[]
  /** The group's accessible name. */
  label: string
  /** The radios' name, unique on the page. */
  name: string
  /** data-test of a tile: `${testPrefix}-${id}`. */
  testPrefix: string
}>()
</script>

<template>
  <div class="tiles" role="radiogroup" :aria-label="label">
    <label v-for="item in items" :key="item.id" class="tile" :data-test="`${testPrefix}-${item.id}`">
      <input v-model="model" type="radio" class="radio" :name="name" :value="item.id" />
      <slot name="preview" :item="item" />
      <span class="name">
        <span>{{ item.name }}</span>
        <i class="pi pi-check-circle check" aria-hidden="true" />
      </span>
      <span class="line">{{ item.line }}</span>
      <slot name="extra" :item="item" />
    </label>
  </div>
</template>

<style scoped>
.tiles {
  display: grid;
  grid-template-columns: repeat(5, minmax(0, 1fr));
  gap: 0.75rem;
}

@media (max-width: 900px) {
  .tiles {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (max-width: 420px) {
  .tiles {
    grid-template-columns: minmax(0, 1fr);
  }
}

.tile {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: 0.5rem;
  border: 1px solid var(--pnmt-border);
  border-radius: 8px;
  background: var(--pnmt-panel);
  color: var(--pnmt-text);
  text-align: left;
  cursor: pointer;
}

/* The radio itself is the tile: hidden, still focusable and announced. */
.radio {
  position: absolute;
  width: 1px;
  height: 1px;
  margin: 0;
  opacity: 0;
  pointer-events: none;
}

.tile:has(.radio:checked) {
  outline: 3px solid var(--p-primary-color);
  outline-offset: 2px;
}

.tile:has(.radio:focus-visible) {
  box-shadow:
    0 0 0 2px var(--pnmt-panel),
    0 0 0 4px var(--pnmt-text);
  border-style: dashed;
}

.name {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.25rem;
  margin-top: 0.4rem;
  font-weight: 700;
}

.check {
  visibility: hidden;
  color: var(--p-primary-color);
}

.tile:has(.radio:checked) .check {
  visibility: visible;
}

.line {
  font-size: 0.82rem;
  color: var(--pnmt-muted);
}
</style>
