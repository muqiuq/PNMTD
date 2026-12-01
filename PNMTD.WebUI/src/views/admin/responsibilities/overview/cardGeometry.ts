import type { Point } from '@/components/graph/forceLayout'

export interface Size {
  w: number
  h: number
}

export interface Rect extends Point, Size {}

export interface ResponsibilityCard extends Size {
  title: string[]
  summary: string[]
}

export const CARD_WIDTH = 176
export const PADDING = 10
export const TITLE_STEP = 17
export const SUMMARY_STEP = 15
export const TITLE_FONT = '600 13px Arial, sans-serif'
export const SUMMARY_FONT = '400 12px Arial, sans-serif'

let context: CanvasRenderingContext2D | null = null

function wrap(text: string, width: number, font: string): string[] {
  if (typeof CanvasRenderingContext2D !== 'undefined') context ??= document.createElement('canvas').getContext('2d')
  if (context) context.font = font
  const measure = (s: string) => context?.measureText(s).width ?? Array.from(s).length * 7
  const lines: string[] = []
  let line = ''
  for (const word of text.trim().split(/\s+/u)) {
    const joined = line ? line + ' ' + word : word
    if (measure(joined) <= width) {
      line = joined
      continue
    }
    if (line) lines.push(line)
    line = ''
    for (const char of word) {
      if (line && measure(line + char) > width) {
        lines.push(line)
        line = ''
      }
      line += char
    }
  }
  if (line) lines.push(line)
  return lines
}

export function measureCard(
  name: string,
  summary?: string | null,
  attention = false,
  standsIn = false,
): ResponsibilityCard {
  const inner = CARD_WIDTH - 2 * PADDING
  const title = wrap(name, inner - 18 * (Number(attention) + Number(standsIn)), TITLE_FONT)
  const lines = wrap(summary ?? '', inner, SUMMARY_FONT)
  if (lines.length > 2) {
    lines.length = 2
    let last = Array.from(lines[1]!)
    while (last.length && wrap(last.join('') + '…', inner, SUMMARY_FONT).length > 1) last = last.slice(0, -1)
    lines[1] = last.join('').trimEnd() + '…'
  }
  return {
    w: CARD_WIDTH,
    h: 2 * PADDING + title.length * TITLE_STEP + (lines.length ? 4 + lines.length * SUMMARY_STEP : 0),
    title,
    summary: lines,
  }
}

export function boxAt(p: Point, size: Size): Rect {
  return { x: p.x - size.w / 2, y: p.y - size.h / 2, w: size.w, h: size.h }
}

export function overlaps(a: Rect, b: Rect, gap = 0): boolean {
  return a.x < b.x + b.w + gap && b.x < a.x + a.w + gap && a.y < b.y + b.h + gap && b.y < a.y + a.h + gap
}

/** Intersection of a ray from the card centre with its rectangular outline. */
export function cardPort(centre: Point, toward: Point, size: Size): Point {
  const dx = toward.x - centre.x
  const dy = toward.y - centre.y
  const scale = Math.max(Math.abs(dx) / (size.w / 2), Math.abs(dy) / (size.h / 2))
  return scale ? { x: centre.x + dx / scale, y: centre.y + dy / scale } : centre
}
