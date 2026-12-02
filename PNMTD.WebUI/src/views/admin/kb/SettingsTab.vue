<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref, watch } from 'vue'
import { kbApi, kbKeys, type KbNavigation } from '@/api/kb'
import ErrorState from '@/components/ErrorState.vue'
import { useActions } from '@/composables/useActions'
import SectionActions from '@/views/admin/cookie/SectionActions.vue'

/**
 * The knowledge base's navigation for the whole installation (docs/fix-run3-plan.md §2): folders and books, each on its
 * own. Saved as a whole; turning either off keeps where every page is.
 */
type Settings = KbNavigation['settings']
const query = useQuery({ queryKey: kbKeys.navigation, queryFn: kbApi.navigation })
const draft = ref<Settings | null>(null)
const base = ref<Settings | null>(null)
const dirty = computed(
  () =>
    !!draft.value &&
    !!base.value &&
    (draft.value.foldersEnabled !== base.value.foldersEnabled || draft.value.booksEnabled !== base.value.booksEnabled),
)
// A refetch replaces the draft only while it is unchanged.
watch(
  () => query.data.value?.settings,
  (s) => {
    if (s && !dirty.value) {
      draft.value = { ...s }
      base.value = { ...s }
    }
  },
  { immediate: true },
)

const { busy, done } = useActions()
async function save() {
  const d = draft.value
  if (!d) return
  if (await done(() => kbApi.settings({ ...d }), { success: 'Saved', invalidate: [kbKeys.all] })) base.value = { ...d }
}
function reset() {
  if (base.value) draft.value = { ...base.value }
}
</script>

<template>
  <div class="tab">
    <ErrorState
      v-if="query.isError.value && !draft"
      :error="query.error.value"
      what="the settings"
      @retry="query.refetch()"
    />
    <section v-else-if="draft" class="panel" aria-labelledby="kb-navigation-title">
      <div id="kb-navigation-title" class="panel-header">Navigation</div>
      <form class="panel-body form" novalidate @submit.prevent="save">
        <div class="field">
          <div class="switch-row">
            <ToggleSwitch v-model="draft.foldersEnabled" input-id="kb-folders" />
            <label for="kb-folders">Enable folders</label>
          </div>
          <small class="field-hint">Folders, with one level of subfolders, in a column beside the pages.</small>
        </div>
        <div class="field">
          <div class="switch-row">
            <ToggleSwitch v-model="draft.booksEnabled" input-id="kb-books" />
            <label for="kb-books">Enable books</label>
          </div>
          <small class="field-hint">Several books, each with its own folders, chosen above them.</small>
        </div>
        <p class="muted small">
          Turning either off keeps where every page is: turned on again, each page is back in its folder.
        </p>
        <SectionActions :busy="busy" :dirty="dirty" :errors="{}" @save="save" @reset="reset" />
      </form>
    </section>
  </div>
</template>

<style scoped>
.tab {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.panel {
  max-width: 960px;
}

.switch-row {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.switch-row label {
  font-weight: 500;
}

.small {
  margin: 0;
  font-size: 0.857rem;
}
</style>
