import type { S } from '@/api/resources'

/** The types a person may set to be acknowledgeable (docs/fix-run1-plan.md §4.1), as the server's SensorTypeRules.CanAcknowledge. */
export const ACKNOWLEDGEABLE_TYPES: readonly S['SensorType'][] = [
  'SIMPLE',
  'VALUECHECK',
  'HEARTBEAT',
  'HEARTBEAT_VALUECHECK',
]

export const canAcknowledgeType = (type: S['SensorType']) => ACKNOWLEDGEABLE_TYPES.includes(type)
