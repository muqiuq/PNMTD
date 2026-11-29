<script setup lang="ts">
import { computed } from 'vue'
import { blobRoute, shortCommit, type KbPageSource } from '@/api/repositories'
import RelativeTime from '@/components/RelativeTime.vue'
import { useSession } from '@/stores/session'

/**
 * A linked page's source (docs/git-repositories-plan.md §7.3): the repository, the file, the branch @ commit and when it was fetched,
 * the file's newest commit, *Browse* for Repositories: View; and when the file is gone or refused, why, and what to do.
 */
const props = withDefaults(defineProps<{ source: KbPageSource; editing?: boolean }>(), { editing: false })
const session = useSession()
const canBrowse = computed(() => props.source.available && session.can('Repositories', 'View'))
</script>

<template>
  <div class="source-strip" :class="{ problem: source.state !== 'Ok' }" data-test="kb-source">
    <div class="line">
      <i class="pi pi-code" aria-hidden="true" />
      <span
        >From <strong>{{ source.repositoryName }}</strong> · <span class="mono">{{ source.path }}</span>
        <template v-if="source.branch">
          · <span class="mono">{{ source.branch }}</span><template v-if="source.commit">
            @ <span class="mono">{{ shortCommit(source.commit) }}</span></template
          >
        </template>
        <template v-if="source.fetchedAt"> · fetched <RelativeTime :value="source.fetchedAt" /></template>
      </span>
    </div>
    <div v-if="source.lastCommit" class="line muted">
      <span
        >{{ source.lastCommit.subject }}, {{ source.lastCommit.authorName }},
        <RelativeTime :value="source.lastCommit.date"
      /></span>
    </div>
    <div v-if="source.state === 'Missing'" class="line warn">
      <i class="pi pi-exclamation-triangle" aria-hidden="true" />
      <span
        >{{ source.message ?? `${source.path} is gone from ${source.branch ?? 'the branch'}` }}: link another file, or
        unlink.</span
      >
    </div>
    <div v-else-if="source.state === 'Refused'" class="line warn">
      <i class="pi pi-exclamation-triangle" aria-hidden="true" />
      <span>{{ source.message ?? 'The file was refused' }}: the page keeps the text it had.</span>
    </div>
    <div v-if="!source.available" class="line muted">The git service isn't available: images and browsing wait.</div>
    <div class="line links">
      <span v-if="editing" class="muted">Its title and content follow the file: change them in the repository.</span>
      <RouterLink v-if="canBrowse" :to="blobRoute(source.repositoryId, source.path)">Browse</RouterLink>
      <slot />
    </div>
  </div>
</template>

<style scoped>
.source-strip {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  background: var(--pnmt-bg);
  font-size: 0.929rem;
}

.source-strip.problem {
  border-color: var(--p-orange-300, #fdba74);
}

.line {
  display: flex;
  align-items: baseline;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.warn {
  color: var(--p-orange-700, #c2410c);
}

.links:empty {
  display: none;
}
</style>
