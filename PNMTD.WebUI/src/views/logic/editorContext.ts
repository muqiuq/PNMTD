import { inject, provide, type ComputedRef, type InjectionKey, type Ref } from 'vue'
import type { LogicMode, LogicRefName, LogicReferenceKind } from '@/api/logic'
import type { DraftErrors } from './errors'
import type { LogicPickers } from './useLogicPickers'

/**
 * What the editor's cards share (docs/logic-plan.md §8.2): the names of what the draft refers to (the server's, plus what was picked
 * since, for the sentence and the chips), whether one may change anything, the mode, the save's errors, the logic's name for the
 * previews, and what the pickers offer.
 */
export interface EditorContext {
  names: Ref<LogicRefName[]>
  /** A picked object's name, for the sentence and the chips. */
  remember: (kind: LogicReferenceKind, id: string, name: string, detail?: string | null) => void
  nameOf: (kind: LogicReferenceKind, id: string | null | undefined) => string
  canEdit: ComputedRef<boolean>
  mode: ComputedRef<LogicMode>
  errors: Ref<DraftErrors>
  logicName: ComputedRef<string>
  pickers: LogicPickers
}

const key: InjectionKey<EditorContext> = Symbol('logic-editor')

export function provideEditor(context: EditorContext) {
  provide(key, context)
}

export function useEditor(): EditorContext {
  const context = inject(key)
  if (!context) throw new Error('The logic editor’s cards need the editor.')
  return context
}

/** The context's names functions over a list of names. */
export function namesOf(names: Ref<LogicRefName[]>) {
  const remember = (kind: LogicReferenceKind, id: string, name: string, detail: string | null = null) => {
    const at = names.value.findIndex((n) => n.kind === kind && n.id === id)
    const entry: LogicRefName = { kind, id, name, exists: true, detail }
    if (at < 0) names.value = [...names.value, entry]
    else if (names.value[at]!.name !== name) names.value = names.value.map((n, i) => (i === at ? entry : n))
  }
  const nameOf = (kind: LogicReferenceKind, id: string | null | undefined) => {
    if (!id) return ''
    const n = names.value.find((x) => x.kind === kind && x.id === id)
    return n ? (n.exists ? n.name : `${n.name} (deleted)`) : '?'
  }
  return { remember, nameOf }
}
