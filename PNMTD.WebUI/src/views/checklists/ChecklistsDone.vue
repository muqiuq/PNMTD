<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import { computed } from 'vue'
import { checklistScheduleApi, checklistScheduleKeys } from '@/api/checklistSchedule'

/**
 * The availability plan's Status column <i>Checklists done</i> (docs/checklists-plan.md §8.3): per person in the plan, their days as
 * the responsible this year up to today, and their day's-responsible runs done, late, missed and still open. Nothing while nobody has
 * a run.
 */
const props = defineProps<{ year: number; label: string }>()
const status = useQuery({
  queryKey: computed(() => checklistScheduleKeys.planStatus(props.year)),
  queryFn: () => checklistScheduleApi.planStatus(props.year),
  staleTime: 60_000,
})
const rows = computed(() =>
  (status.data.value?.people ?? []).filter((p) => p.days || p.done || p.late || p.missed || p.open),
)
const share = (done: number, days: number) => (days ? `${Math.round((done / days) * 100)} %` : '–')
</script>

<template>
  <section v-if="rows.length" class="panel" aria-labelledby="checklists-done-title">
    <div id="checklists-done-title" class="panel-header">Checklists done</div>
    <div class="panel-body body">
      <p class="muted small intro">
        The runs of the day's {{ label }} (Operations → Checklists), up to today, against each person's days as
        {{ label }}.
      </p>
      <table class="table" aria-label="Checklists done">
        <thead>
          <tr>
            <th scope="col">Person</th>
            <th scope="col" class="num">Days as {{ label }}</th>
            <th scope="col" class="num">Done</th>
            <th scope="col" class="num">Late</th>
            <th scope="col" class="num">Missed</th>
            <th scope="col" class="num">Open</th>
            <th scope="col" class="num">On time</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in rows" :key="p.userId">
            <td>
              {{ p.name }} <span v-if="p.code" class="muted small mono">{{ p.code }}</span>
            </td>
            <td class="num">{{ p.days }}</td>
            <td class="num">{{ p.done }}</td>
            <td class="num" :class="{ warn: p.late }">{{ p.late }}</td>
            <td class="num" :class="{ bad: p.missed }">{{ p.missed }}</td>
            <td class="num">{{ p.open }}</td>
            <td class="num">{{ share(p.done, p.done + p.late + p.missed) }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </section>
</template>

<style scoped>
.intro {
  margin: 0 0 var(--pnmt-space-2);
}

.table {
  width: 100%;
  border-collapse: collapse;
}

.table th,
.table td {
  text-align: left;
  padding: var(--pnmt-space-1) var(--pnmt-space-2);
  border-bottom: 1px solid var(--pnmt-border);
}

.table th {
  font-weight: 500;
  color: var(--pnmt-muted);
}

.num {
  text-align: right !important;
  font-variant-numeric: tabular-nums;
}

.warn {
  color: var(--p-amber-700);
}

.bad {
  color: var(--p-red-700);
}
</style>
