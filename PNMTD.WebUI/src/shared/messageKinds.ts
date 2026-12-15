import type { components } from '@/api/schema'

/** The kinds of a board message (docs/board-messages-plan.md §5): their order and names, for the board, the admin and the roadboard. */
export type BoardMessageKind = components['schemas']['BoardMessageKind']

export const kindOrder: BoardMessageKind[] = ['Alert', 'Warning', 'Maintenance', 'Information', 'Success']

export const kindNames: Record<BoardMessageKind, string> = {
  Alert: 'Alert',
  Warning: 'Warning',
  Maintenance: 'Maintenance',
  Information: 'Information',
  Success: 'All clear',
}
