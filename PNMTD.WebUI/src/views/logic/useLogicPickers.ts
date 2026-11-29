import { useQuery } from '@tanstack/vue-query'
import { computed, type Ref } from 'vue'
import { boardKeys, boardsApi } from '@/api/boards'
import { logicApi, logicKeys, type LogicRefName, type LogicReferenceKind } from '@/api/logic'
import { api, keys } from '@/api/resources'
import { useSession } from '@/stores/session'
import { contactHint } from '@/views/rules/useRecipientPickers'

export interface PickerOption {
  label: string
  value: string
  hint?: string
}

/**
 * What the editor picks from (docs/logic-plan.md §8.2): people and groups, responsibilities, boards, checklists and hosts come from
 * `/logic/options`, readable with Logic: View, so an editor without the other areas' rights can still choose them. The board preview's
 * theme needs the boards' own list (Boards: View), and Redmine's projects and trackers Redmine's lookups (Redmine: View): without those
 * rights the preview uses the default theme, and the ticket's project and tracker are entered by number. What the definition already
 * names is always offered by its name (LogicDetail.names).
 */
export function useLogicPickers(names: Ref<LogicRefName[]>, active: Ref<boolean>) {
  const session = useSession()
  const when = (area: Parameters<typeof session.can>[0], level: Parameters<typeof session.can>[1]) =>
    computed(() => active.value && session.can(area, level))

  const options = useQuery({
    queryKey: logicKeys.options,
    queryFn: logicApi.options,
    staleTime: 60_000,
    enabled: when('Logic', 'View'),
  })
  const boards = useQuery({
    queryKey: boardKeys.list(),
    queryFn: boardsApi.list,
    staleTime: 60_000,
    enabled: when('Boards', 'View'),
  })
  const redmine = useQuery({
    queryKey: [...keys.redmine, 'lookups'],
    queryFn: api.redmine.lookups,
    staleTime: 300_000,
    enabled: when('Redmine', 'View'),
  })
  const people = computed(() => options.data.value?.people)

  /** The options, and the names the definition has that the list doesn't (or that can't be read). */
  const withNames = (kind: LogicReferenceKind, options: PickerOption[]) => {
    const known = new Set(options.map((o) => o.value))
    const extra = names.value
      .filter((n) => n.kind === kind && !known.has(n.id))
      .map((n) => ({ value: n.id, label: n.exists ? n.name : `${n.name} (deleted)` }))
    return [...options, ...extra]
  }

  const users = computed(() =>
    withNames(
      'User',
      (people.value?.users ?? []).map((u) => ({
        value: u.id,
        label: `${u.displayName || u.username}${u.isActive ? '' : ' (deactivated)'}`,
        hint: contactHint(u),
      })),
    ),
  )
  const groups = computed(() =>
    withNames(
      'Group',
      (people.value?.groups ?? []).map((g) => ({
        value: g.id,
        label: g.name,
        hint: `${g.members} member${g.members === 1 ? '' : 's'}`,
      })),
    ),
  )
  const responsibilityOptions = computed(() =>
    withNames(
      'Responsibility',
      (options.data.value?.responsibilities ?? []).map((r) => ({
        value: r.id,
        label: r.name,
        hint: r.hint ?? undefined,
      })),
    ),
  )
  /** Boards that can show a message now: on, with messages on (§4.3); the others by name, marked. */
  const boardOptions = computed(() =>
    withNames(
      'Board',
      (options.data.value?.boards ?? []).map((b) => ({
        value: b.id,
        label: b.name,
        hint: !b.enabled ? 'off' : !b.showsMessages ? 'messages off' : undefined,
      })),
    ),
  )
  const checklistOptions = computed(() =>
    withNames(
      'Checklist',
      (options.data.value?.checklists ?? []).map((c) => ({ value: c.id, label: c.name })),
    ),
  )
  const hostOptions = computed(() =>
    withNames(
      'Host',
      (options.data.value?.hosts ?? []).map((h) => ({ value: h.id, label: h.name, hint: h.hint ?? undefined })),
    ),
  )
  const projects = computed(() => (redmine.data.value?.projects ?? []).map((p) => ({ value: p.id, label: p.name })))
  const trackers = computed(() => (redmine.data.value?.trackers ?? []).map((t) => ({ value: t.id, label: t.name })))
  const projectNames = computed(() =>
    Object.fromEntries((redmine.data.value?.projects ?? []).map((p) => [p.id, p.name])),
  )

  return {
    users,
    groups,
    responsibilities: responsibilityOptions,
    boards: boardOptions,
    boardItems: computed(() => boards.data.value ?? []),
    timeZone: computed(() => options.data.value?.timeZone ?? null),
    /** Boards:MessageMaxMinutes in seconds, when the catalog can be read; the server checks it either way. */
    messageMaxSeconds: computed(() => options.data.value?.messageMaxSeconds ?? null),
    checklists: checklistOptions,
    hosts: hostOptions,
    projects,
    trackers,
    projectNames,
    /** Whether the people's channels are known (the options loaded). */
    knowsContacts: computed(() => !!people.value),
  }
}

export type LogicPickers = ReturnType<typeof useLogicPickers>
