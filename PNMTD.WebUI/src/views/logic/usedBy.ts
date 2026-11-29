import type { QueryClient } from '@tanstack/vue-query'
import { logicApi, logicKeys, type LogicReferenceKind, type LogicUsedBy } from '@/api/logic'

/**
 * The line a delete confirmation adds when logics use what goes (docs/logic-plan.md §8.5): " Used by 2 logics: UPS on battery,
 * Internet down; they skip it afterwards." Empty without Logic: View, when none does, or when it can't be told: deleting is never
 * held up by it.
 */
export function usedByText(used: LogicUsedBy | null | undefined): string {
  const logics = used?.logics ?? []
  if (!logics.length) return ''
  const n = logics.length
  const names = logics
    .slice(0, 3)
    .map((l) => l.name)
    .join(', ')
  return ` Used by ${n} logic${n === 1 ? '' : 's'}: ${names}${n > 3 ? ', …' : ''}; ${n === 1 ? 'it skips' : 'they skip'} it afterwards.`
}

export async function usedByLine(
  queryClient: QueryClient,
  allowed: boolean,
  kind: LogicReferenceKind,
  id: string,
): Promise<string> {
  if (!allowed) return ''
  try {
    const used = await queryClient.fetchQuery({
      queryKey: logicKeys.usedBy(kind, id),
      queryFn: () => logicApi.usedBy(kind, id),
      staleTime: 10_000,
    })
    return usedByText(used)
  } catch {
    return ''
  }
}
