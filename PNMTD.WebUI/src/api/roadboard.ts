import { call, client, type Schemas } from './client'

/**
 * The roadboard's calls in the admin UI (docs/roadboard-plan.md §14.1): its configuration and preview, everyone's devices, the status line,
 * and one's own devices and links. The roadboard app has a client of its own (src/road-app/net.ts).
 */
type S = Schemas

export type RoadConfigDetail = S['RoadConfigDetail']
export type RoadConfig = S['RoadConfig']
export type RoadElement = S['RoadElement']
export type RoadDeviceAdminItem = S['RoadDeviceAdminItem']
export type RoadStatusDetail = S['RoadStatusDetail']
export type RoadAccount = S['RoadAccount']
export type RoadLinkCreated = S['RoadLinkCreated']

export const roadKeys = {
  all: ['roadboard'] as const,
  config: () => ['roadboard', 'config'] as const,
  devices: () => ['roadboard', 'devices'] as const,
  status: () => ['roadboard', 'status'] as const,
  account: () => ['roadboard', 'account'] as const,
}

export const roadApi = {
  config: () => call(client.GET('/api/v1/roadboard/config')),
  /** The whole configuration: 409 edit_conflict. */
  save: (body: S['RoadConfigRequest']) => call(client.PUT('/api/v1/roadboard/config', { body })),
  preview: (body: S['RoadPreviewRequest']) => call(client.POST('/api/v1/roadboard/preview', { body })),
  devices: () => call(client.GET('/api/v1/roadboard/devices')),
  removeDevice: (id: string) => call(client.DELETE('/api/v1/roadboard/devices/{id}', { params: { path: { id } } })),
  status: () => call(client.GET('/api/v1/roadboard/status')),
  setStatus: (body: S['RoadStatusRequest']) => call(client.PUT('/api/v1/roadboard/status', { body })),
  clearStatus: () => call(client.DELETE('/api/v1/roadboard/status')),
  account: () => call(client.GET('/api/v1/account/roadboard')),
  /** A one-time link, shown once; asks again for the password after 10 minutes, as for a passkey. */
  link: (body: S['PasskeyStepUpRequest']) => call(client.POST('/api/v1/account/roadboard/link', { body })),
  withdrawLink: () => call(client.DELETE('/api/v1/account/roadboard/link')),
  rename: (id: string, name: string) =>
    call(
      client.PUT('/api/v1/account/roadboard/devices/{deviceId}', {
        params: { path: { deviceId: id } },
        body: { name },
      }),
    ),
  removeOwn: (id: string) =>
    call(client.DELETE('/api/v1/account/roadboard/devices/{deviceId}', { params: { path: { deviceId: id } } })),
}
