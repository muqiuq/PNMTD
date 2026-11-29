import { useQueryClient } from '@tanstack/vue-query'
import { useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { logicApi, logicKeys } from '@/api/logic'
import { useActions } from '@/composables/useActions'
import { cycleOf, cycleText } from './errors'

/** A logic as the list and the editor act on it. */
interface Target {
  id: string
  name: string
  openNow: number
}

/**
 * What the list and the editor do to a logic (docs/logic-plan.md §8.1): switch it (on checks cycles: 409 logic_cycle names the circle),
 * duplicate it (a copy, off, opened in the editor), delete it after a confirmation that says how many runs go and how many open ones end.
 */
export function useLogicActions() {
  const queryClient = useQueryClient()
  const router = useRouter()
  const { ask, notify } = useActions()
  const refresh = () => queryClient.invalidateQueries({ queryKey: logicKeys.all })

  async function setEnabled(logic: Target, enabled: boolean): Promise<boolean> {
    try {
      await logicApi.setEnabled(logic.id, enabled)
      notify.success(
        enabled ? `${logic.name} is on` : `${logic.name} is off`,
        enabled || !logic.openNow
          ? undefined
          : `Its ${logic.openNow} open run${logic.openNow === 1 ? '' : 's'} ended without their end actions.`,
      )
      await refresh()
      return true
    } catch (e) {
      if (e instanceof ApiError && e.code === 'logic_cycle') {
        const cycle = cycleOf(e.body)
        notify.error(new Error(cycle ? cycleText(cycle) : e.message), `${logic.name} stays off`)
      } else notify.error(e, enabled ? 'Not switched on' : 'Not switched off')
      return false
    }
  }

  async function duplicate(logic: Target) {
    try {
      const copy = await logicApi.duplicate(logic.id)
      notify.success(`${copy.name} made`, 'A copy, off.')
      await refresh()
      await router.push({ name: 'logic-edit', params: { id: copy.id } })
    } catch (e) {
      notify.error(e, 'Not duplicated')
    }
  }

  /** How many runs a logic has, tests too: for the confirmation; null when it can't be told. */
  async function runCount(id: string): Promise<number | null> {
    try {
      return (await logicApi.runs({ logicId: id, tests: true, pageSize: 1 })).totalCount
    } catch {
      return null
    }
  }

  async function remove(logic: Target): Promise<boolean> {
    const runs = await runCount(logic.id)
    const goes =
      runs === null
        ? 'Its runs go with it'
        : runs === 0
          ? 'It has no runs'
          : `Its ${runs} run${runs === 1 ? '' : 's'} go with it`
    const open = logic.openNow
      ? `, and its ${logic.openNow} open run${logic.openNow === 1 ? '' : 's'} end${logic.openNow === 1 ? 's' : ''} now without end actions (board messages run out by themselves)`
      : ''
    if (!(await ask(`Delete ${logic.name}?`, `${goes}${open}. This cannot be undone.`))) return false
    try {
      await logicApi.remove(logic.id)
      notify.success(`${logic.name} deleted`)
      await refresh()
      return true
    } catch (e) {
      notify.error(e, 'Not deleted')
      return false
    }
  }

  return { setEnabled, duplicate, remove }
}
