<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import { computed } from 'vue'
import { logicApi, logicKeys, type LogicReferenceKind } from '@/api/logic'
import { formatTime } from '@/format'
import { useSession } from '@/stores/session'

/**
 * Used by logics (docs/logic-plan.md §8.5): on a sensor's, a host's and a board's page, the logics that name it, and their open runs
 * on it as chips ("Logic UPS on battery: open since 03:12"). Only with Logic: View, and only when a logic names it.
 */
const props = withDefaults(defineProps<{ kind: LogicReferenceKind; id: string; bare?: boolean }>(), { bare: false })
const session = useSession()
const allowed = computed(() => session.can('Logic', 'View'))
const used = useQuery({
  queryKey: computed(() => logicKeys.usedBy(props.kind, props.id)),
  queryFn: () => logicApi.usedBy(props.kind, props.id),
  enabled: allowed,
  staleTime: 30_000,
  retry: false,
})
const logics = computed(() => used.data.value?.logics ?? [])
const open = computed(() => used.data.value?.open ?? [])
const shown = computed(() => allowed.value && (logics.value.length > 0 || open.value.length > 0))
const since = (at: string) => {
  const d = new Date(at)
  return Date.now() - d.getTime() > 24 * 3600_000 ? d.toLocaleString() : formatTime(at)
}
</script>

<template>
  <template v-if="shown">
    <div v-if="bare" class="used-by" data-test="logic-used-by">
      <ul v-if="open.length" class="chips">
        <li v-for="r in open" :key="r.runId" class="chip">
          <i class="pi pi-bolt" aria-hidden="true" />
          <RouterLink :to="{ name: 'logic-edit', params: { id: r.logicId, tab: 'runs' } }"
            >Logic {{ r.logicName }}: open since {{ since(r.since) }}</RouterLink
          >
        </li>
      </ul>
      <p class="line">
        <span class="muted">Used by logics:</span>
        <template v-for="(l, i) in logics" :key="l.id"
          >{{ i ? ', ' : ' ' }}<RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }">{{ l.name }}</RouterLink
          ><span v-if="!l.enabled" class="muted"> (off)</span></template
        >
      </p>
    </div>
    <section v-else class="panel" aria-labelledby="logic-used-by-title" data-test="logic-used-by">
      <div id="logic-used-by-title" class="panel-header">Used by logics</div>
      <div class="panel-body used-by">
        <ul v-if="open.length" class="chips">
          <li v-for="r in open" :key="r.runId" class="chip">
            <i class="pi pi-bolt" aria-hidden="true" />
            <RouterLink :to="{ name: 'logic-edit', params: { id: r.logicId, tab: 'runs' } }"
              >Logic {{ r.logicName }}: open since {{ since(r.since) }}</RouterLink
            >
          </li>
        </ul>
        <ul class="list">
          <li v-for="l in logics" :key="l.id">
            <i class="pi pi-bolt muted" aria-hidden="true" />
            <RouterLink :to="{ name: 'logic-edit', params: { id: l.id } }">{{ l.name }}</RouterLink>
            <span v-if="!l.enabled" class="muted">off</span>
          </li>
        </ul>
      </div>
    </section>
  </template>
</template>

<style scoped>
.used-by {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.chips,
.list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.list {
  flex-direction: column;
}

.list li {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 2px 10px;
  border-radius: 999px;
  background: var(--pnmt-warn-soft);
  border: 1px solid var(--pnmt-warn);
  font-size: 0.9286rem;
}

.chip i {
  color: var(--pnmt-warn);
}

.line {
  margin: 0;
}
</style>
