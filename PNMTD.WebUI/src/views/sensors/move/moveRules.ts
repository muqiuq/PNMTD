import type { S } from '@/api/resources'

/**
 * Why a sensor can't move to another host (docs/more-features-2-plan.md §1), or null when it can: the server's
 * SensorService.MoveRefusal, said before the click. Something else places these, and would move them back.
 */
export function moveRefusal(type: S['SensorType'] | undefined, isChild: boolean): string | null {
  if (isChild) return 'It belongs to its ENCAPSULADED sensor and moves with it.'
  switch (type) {
    case 'CHECKLIST':
      return "It follows its checklist assignment: change the assignment's host."
    case 'LICENSE':
      return 'It follows its licence or service assignment: assign the item to the other host.'
    case 'DNS':
      return "It follows its DNS zone: change the zone's host."
    case 'SYSTEM':
      return "PNMT's own sensors stay together on PNMT's host."
    case 'DIAGNOSTICS':
      return "It follows its server: move the server's sensor."
    default:
      return null
  }
}

/** What goes along (§1): an ENCAPSULADED sensor's children, a server's diagnostics sensors. */
export function movesAlong(sensor: Pick<S['SensorDetail'], 'type' | 'children'>): string | null {
  if (sensor.type === 'ENCAPSULADED' && sensor.children.length) {
    const n = sensor.children.length
    return `Its ${n} sensor${n === 1 ? '' : 's'} go${n === 1 ? 'es' : ''} with it.`
  }
  if (sensor.type === 'WINDOWS' || sensor.type === 'LINUX') return 'Its diagnostics sensors go with it.'
  return null
}
