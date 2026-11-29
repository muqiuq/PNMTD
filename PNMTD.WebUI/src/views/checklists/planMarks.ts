import { useQuery } from '@tanstack/vue-query'
import { computed, type Ref } from 'vue'
import { checklistScheduleApi, checklistScheduleKeys, type ChecklistPlanMark } from '@/api/checklistSchedule'

/**
 * The plan's day marks for the days it has loaded (docs/checklists-plan.md §8.3), by date. One request for the whole range; empty for
 * whoever may not see them, and while it loads.
 */
export function usePlanMarks(dates: Ref<readonly string[]>) {
  const range = computed(() => {
    const sorted = [...dates.value].sort()
    return sorted.length ? { from: sorted[0]!, to: sorted[sorted.length - 1]! } : null
  })
  const marks = useQuery({
    queryKey: computed(() => checklistScheduleKeys.planMarks(range.value?.from ?? '', range.value?.to ?? '')),
    queryFn: () => checklistScheduleApi.planMarks(range.value!.from, range.value!.to),
    enabled: computed(() => !!range.value),
    staleTime: 60_000,
    refetchInterval: 120_000,
  })
  const byDate = computed(() => new Map((marks.data.value ?? []).map((d) => [d.date, d.marks] as const)))
  const none: readonly ChecklistPlanMark[] = []
  return { marksOf: (date: string) => byDate.value.get(date) ?? none }
}
