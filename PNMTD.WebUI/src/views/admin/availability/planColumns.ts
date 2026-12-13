/**
 * The plan's columns and their default widths, in one place (docs/more-features-2-plan.md §4): the `<col>`s take them, and the table
 * takes their sum as its width. A table of `table-layout: fixed` that is wider than its columns hands the surplus to them, and
 * `width: max-content` made it as wide as the longest comment or note: the column grew with its text. Now the text is cut off.
 */
export const PLAN_WIDTHS = {
  day: '2.6rem',
  date: '7.6rem',
  staff: '5.6rem',
  comment: '12rem',
  notes: '12rem',
  count: '5.4rem',
  person: '4.2rem',
} as const

export interface PlanColumn {
  /** The key of useColumnWidths, as ColumnEdge drags it. */
  key: string
  /** Its width while nobody has dragged it. */
  base: string
}

/** Day, date, the responsible and the fallback, the comment and the notes, then a count per column, then a column per person. */
export function planColumns(countIds: readonly string[], personIds: readonly string[]): PlanColumn[] {
  return [
    { key: 'day', base: PLAN_WIDTHS.day },
    { key: 'date', base: PLAN_WIDTHS.date },
    { key: 'responsible', base: PLAN_WIDTHS.staff },
    { key: 'fallback', base: PLAN_WIDTHS.staff },
    { key: 'comment', base: PLAN_WIDTHS.comment },
    { key: 'notes', base: PLAN_WIDTHS.notes },
    ...countIds.map((id) => ({ key: `count:${id}`, base: PLAN_WIDTHS.count })),
    ...personIds.map((id) => ({ key: `person:${id}`, base: PLAN_WIDTHS.person })),
  ]
}

/** A column's width: the one dragged in this browser, or its default. */
export function columnWidth(column: PlanColumn, dragged: (key: string) => string | undefined): string {
  return dragged(column.key) ?? column.base
}

/** The table's width: exactly its columns', so none gets more than its own. */
export function tableWidth(columns: readonly PlanColumn[], dragged: (key: string) => string | undefined): string {
  return `calc(${columns.map((c) => columnWidth(c, dragged)).join(' + ')})`
}
