<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { authApi } from '@/api/auth'
import { ApiError } from '@/api/client'
import ChoiceTiles from '@/components/ChoiceTiles.vue'
import { designOf, designs, tileStyle, type Design } from '@/design/designs'
import { useAppearance } from '@/stores/appearance'
import { usePreferences } from '@/stores/preferences'
import { useSession } from '@/stores/session'

/**
 * The user's design picker (docs/user-designs-plan.md §6), from the user menu: a tile per design, Default first. A click shows the
 * design on the whole page at once (the appearance store's preview); Save design keeps it on the account, Cancel and every other way
 * out show the saved one again. Nothing is written but by Save design.
 */
const visible = defineModel<boolean>('visible', { required: true })
const emit = defineEmits<{ closed: [] }>()

const appearance = useAppearance()
const preferences = usePreferences()
const session = useSession()
const route = useRoute()

const savedId = computed(() => appearance.saved?.id ?? 'default')
const picked = ref(savedId.value)
const saving = ref(false)
const error = ref<string | null>(null)

interface Item {
  id: string
  name: string
  line: string
  design: Design | null
}

const defaultMode = computed(() =>
  preferences.theme === 'system'
    ? `follows system (now ${preferences.isDark() ? 'dark' : 'light'})`
    : preferences.theme === 'dark'
      ? 'dark'
      : 'light',
)
const items = computed<Item[]>(() => [
  { id: 'default', name: 'Default', line: `PNMT blue · ${defaultMode.value}`, design: null },
  ...designs.map((d) => ({ id: d.id, name: d.name, line: d.line, design: d })),
])

/** "Light · dark: Terminal": the scheme, and where the sun/moon button goes. */
function scheme(item: Item): string {
  if (!item.design) return 'Light and dark, in this browser'
  const other = designOf(item.design.counterpart)
  return `${item.design.dark ? 'Dark' : 'Light'} · ${item.design.dark ? 'light' : 'dark'}: ${other?.name ?? ''}`
}

/** Default's miniature, in this browser's mode: PNMT's own colours (preset.ts, base.css). */
const defaultTile = computed<Record<string, string>>(() =>
  preferences.isDark()
    ? {
        '--tile-bg': '#09090b',
        '--tile-bar': '#18181b',
        '--tile-bar-text': '#ffffff',
        '--tile-panel': '#18181b',
        '--tile-border': '#52525b',
        '--tile-text': '#ffffff',
        '--tile-accent': '#9cb0de',
        '--tile-radius': '6px',
        '--tile-control-radius': '6px',
      }
    : {
        '--tile-bg': '#f1f5f9',
        '--tile-bar': '#ffffff',
        '--tile-bar-text': '#0f172a',
        '--tile-panel': '#ffffff',
        '--tile-border': '#cbd5e1',
        '--tile-text': '#0f172a',
        '--tile-accent': '#3b59a5',
        '--tile-radius': '6px',
        '--tile-control-radius': '6px',
      },
)
const miniature = (item: Item) => (item.design ? tileStyle(item.design) : defaultTile.value)

const changed = computed(() => picked.value !== savedId.value)

watch(
  visible,
  async (open, was) => {
    if (open) {
      picked.value = savedId.value
      error.value = null
      appearance.preview = picked.value
      await nextTick()
      const radio = document.querySelector<HTMLInputElement>('.design-picker input[type="radio"]:checked')
      radio?.focus({ preventScroll: true })
      radio?.closest('label')?.scrollIntoView({ block: 'nearest' })
    } else {
      appearance.preview = undefined
      if (was) emit('closed')
    }
  },
  { immediate: true },
)

watch(picked, (id) => {
  if (visible.value) appearance.preview = id
})

// Away to another page (the back button): the preview ends with the dialog.
watch(
  () => route.fullPath,
  () => (visible.value = false),
)

async function save() {
  if (saving.value || !changed.value) return
  const account = session.user?.id
  saving.value = true
  error.value = null
  try {
    const result = await authApi.saveDesign(picked.value)
    // Signed out or another account meanwhile: this draft was theirs.
    if (!session.user || session.user.id !== account) return
    session.user.designId = result.designId ?? null
    preferences.designFlip = undefined
    visible.value = false
  } catch (e) {
    error.value =
      e instanceof ApiError && e.status !== 0
        ? `The design wasn't saved: ${e.detail ?? e.message}`
        : "The design wasn't saved: PNMT can't be reached. Try again."
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Design"
    modal
    class="design-picker"
    :closable="!saving"
    :close-on-escape="!saving"
    :draggable="false"
    :style="{ width: 'min(72rem, 96vw)' }"
  >
    <ChoiceTiles v-model="picked" :items="items" label="Design" name="user-design" test-prefix="design">
      <template #preview="{ item }">
        <span class="mini" :style="miniature(item)" aria-hidden="true">
          <span class="mini-bar" />
          <span class="mini-panel">
            <span class="mini-line" />
            <span class="mini-line short" />
            <span class="mini-button" />
          </span>
        </span>
      </template>
      <template #extra="{ item }">
        <span class="scheme">{{ scheme(item) }}</span>
      </template>
    </ChoiceTiles>
    <template #footer>
      <div class="footer">
        <Message v-if="error" severity="error" size="small" class="error" data-test="design-error">{{ error }}</Message>
        <Tag v-else-if="changed" value="Preview" severity="secondary" data-test="design-preview" />
        <span class="spacer" />
        <Button label="Cancel" severity="secondary" text :disabled="saving" @click="visible = false" />
        <Button
          label="Save design"
          data-test="design-save"
          :loading="saving"
          :disabled="saving || !changed"
          @click="save"
        />
      </div>
    </template>
  </Dialog>
</template>

<style scoped>
.mini {
  display: block;
  overflow: hidden;
  border: 1px solid var(--tile-border);
  border-radius: var(--tile-radius);
  background: var(--tile-bg);
}

.mini-bar {
  display: block;
  height: 1.1rem;
  background: var(--tile-bar);
  background-image: var(--tile-stripe, none);
  background-size: 100% 3px;
  background-position: left bottom;
  background-repeat: no-repeat;
  border-bottom: 1px solid var(--tile-border);
}

.mini-panel {
  display: block;
  margin: 0.45rem;
  padding: 0.45rem;
  border: 1px solid var(--tile-border);
  border-radius: var(--tile-radius);
  background: var(--tile-panel);
}

.mini-line {
  display: block;
  height: 0.3rem;
  margin-bottom: 0.3rem;
  border-radius: 1rem;
  background: var(--tile-text);
  opacity: 0.85;
}

.mini-line.short {
  width: 60%;
  opacity: 0.55;
}

.mini-button {
  display: block;
  width: 45%;
  height: 0.8rem;
  border-radius: var(--tile-control-radius);
  background: var(--tile-accent);
}

.scheme {
  font-size: 0.75rem;
  color: var(--pnmt-muted);
}

.footer {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
  width: 100%;
}

.spacer {
  flex: 1;
}

.error {
  flex: 1 1 20rem;
}
</style>
