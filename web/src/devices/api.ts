import { useQuery } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';

export type DeviceView = components['schemas']['DeviceView'];
export type AdminDeviceView = components['schemas']['AdminDeviceView'];
export type ApiKeyView = components['schemas']['ApiKeyView'];
export type ApiKeyCreated = components['schemas']['ApiKeyCreated'];
export type DeviceCodeLookup = components['schemas']['DeviceCodeLookup'];

/** Query keys of the area; every change invalidates the prefix `devices`, keys and devices belong together (D138). */
export const deviceKeys = {
  all: ['devices'] as const,
  mine: ['devices', 'mine'] as const,
  apiKeys: ['devices', 'api-keys'] as const,
  admin: (userId: string, includeRevoked: boolean) => ['devices', 'admin', userId, includeRevoked] as const,
};

export function useMyDevices() {
  const { api } = useServices();
  return useQuery({ queryKey: deviceKeys.mine, queryFn: async () => unwrap(await api.GET('/api/v1/users/me/devices')), staleTime: 0 });
}

export function useApiKeys() {
  const { api } = useServices();
  return useQuery({ queryKey: deviceKeys.apiKeys, queryFn: async () => unwrap(await api.GET('/api/v1/users/me/api-keys')), staleTime: 0 });
}
