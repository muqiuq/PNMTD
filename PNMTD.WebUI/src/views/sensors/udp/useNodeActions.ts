import { api, keys } from '@/api/resources'
import { useActions } from '@/composables/useActions'

/**
 * A node's resets (docs/udp-iot-plan.md §3.7, §3.8) and forgetting what its device reported
 * (docs/udp-direct-events-plan.md §3.6), with the same confirmations on the sensor page and the
 * admin page. All are audit-logged by the server.
 */
export function useNodeActions() {
  const { ask, done } = useActions()

  async function resetCounter(sensorId: string, name: string) {
    const ok = await ask(
      `Reset the counter of ${name}?`,
      'Its next packet sets a new counter, whatever its value. For a device that lost its counter and cannot JOIN; until that packet arrives, nothing is rejected as a replay.',
      'Reset counter',
    )
    return (
      ok &&
      (await done(() => api.udp.resetCounter(sensorId), {
        success: `Counter of ${name} reset`,
        invalidate: [keys.sensor(sensorId), keys.udp],
      }))
    )
  }

  async function resetSession(sensorId: string, name: string) {
    const ok = await ask(
      `Reset the session of ${name}?`,
      'The active and the pending session are dropped: with JOIN required, the device must JOIN again before its packets are accepted.',
      'Reset session',
    )
    return (
      ok &&
      (await done(() => api.udp.resetSession(sensorId), {
        success: `Session of ${name} reset`,
        invalidate: [keys.sensor(sensorId), keys.udp],
      }))
    )
  }

  async function clearReported(sensorId: string, name: string, code: number) {
    const ok = await ask(
      `Forget the state ${name} reported (${code})?`,
      "No event is written: the node stays as it is until its next packet, which shows it alive (230), or until the device's next EVENT sets its own code.",
      'Clear reported state',
    )
    return (
      ok &&
      (await done(() => api.udp.clearReported(sensorId), {
        success: `Reported state of ${name} cleared`,
        invalidate: [keys.sensor(sensorId), keys.udp],
      }))
    )
  }

  return { resetCounter, resetSession, clearReported }
}
