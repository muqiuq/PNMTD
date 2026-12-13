<script setup lang="ts">
import Button from 'primevue/button'
import Menu from 'primevue/menu'
import type { MenuItem } from 'primevue/menuitem'
import { ref } from 'vue'

/**
 * The ⋯ menu: destructive and rare actions live here, never as the first button (§5.3). An item's `hint` is a line under its
 * label, and its tooltip: why a greyed-out action isn't possible (docs/more-features-2-plan.md §1), readable on a phone too.
 */
defineProps<{ items: MenuItem[]; label?: string }>()
const menu = ref<InstanceType<typeof Menu> | null>(null)
const id = `more-${Math.random().toString(36).slice(2, 8)}`
</script>

<template>
  <Button
    icon="pi pi-ellipsis-h"
    text
    rounded
    severity="secondary"
    :aria-label="label ?? 'More actions'"
    aria-haspopup="true"
    :aria-controls="id"
    @click="(e: Event) => menu?.toggle(e)"
  />
  <Menu :id="id" ref="menu" :model="items" popup>
    <template #item="{ item, props }">
      <a v-bind="props.action" :title="item.hint">
        <span v-if="item.icon" v-bind="props.icon" />
        <span class="item-text">
          <span v-bind="props.label">{{ item.label }}</span>
          <small v-if="item.hint" class="hint">{{ item.hint }}</small>
        </span>
      </a>
    </template>
  </Menu>
</template>

<style scoped>
.item-text {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.hint {
  max-width: 16rem;
  white-space: normal;
  color: var(--pnmt-muted);
  font-size: 0.786rem;
}
</style>
