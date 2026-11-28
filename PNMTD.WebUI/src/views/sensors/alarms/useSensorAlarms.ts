import { useQuery } from '@tanstack/vue-query'
import { computed, type Ref } from 'vue'
import { api, keys } from '@/api/resources'

/**
 * A sensor's alarms (docs/fix-run1-plan.md §5.6), shared by the panels and the status strip's tag: one query, refreshed every 15 s
 * like the server's detail.
 */
export function useSensorAlarms(id: Ref<string>, enabled: Ref<boolean> = computed(() => true)) {
  const query = useQuery({
    queryKey: computed(() => keys.sensorAlarms(id.value)),
    queryFn: () => api.alarms.list(id.value),
    refetchInterval: 15_000,
    enabled,
  })
  const open = computed(() => query.data.value?.open ?? [])
  const ended = computed(() => query.data.value?.ended ?? [])
  return { query, open, ended }
}

/**
 * What an acknowledgement refreshes: the alarms and the sensor, its events (the condition written at once, naming who), the server's
 * detail, the lists.
 */
export const alarmsInvalidate = (id: string) =>
  [keys.sensor(id), keys.events, keys.agentServer(id), keys.sensors] as const
