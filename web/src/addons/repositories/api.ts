import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '../../api/client';
import { useServices } from '../../app/context';

/** Own keys, not below `addonsKey`: `addons-changed` reloads the addon list, not the repositories. */
export const repositoriesKey = ['addon-repositories'] as const;
export const keysKey = ['addon-keys'] as const;

export function useRepositories() {
  const { api } = useServices();
  return useQuery({ queryKey: repositoriesKey, queryFn: async () => unwrap(await api.GET('/api/v1/addons/repositories')) });
}

/** `POST /addons/repositories`: answers the repository and its index keys with fingerprints (none trusted by adding). */
export function useAddRepository() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (url: string) => unwrap(await api.POST('/api/v1/addons/repositories', { body: { url: url.trim() } })),
    onSettled: () => queries.invalidateQueries({ queryKey: repositoriesKey }),
  });
}

export function useRemoveRepository() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/addons/repositories/{id}', { params: { path: { id } } }));
    },
    onSettled: () => queries.invalidateQueries({ queryKey: repositoriesKey }),
  });
}

export function useKeys() {
  const { api } = useServices();
  return useQuery({ queryKey: keysKey, queryFn: async () => unwrap(await api.GET('/api/v1/addons/keys')) });
}

export type TrustKeyInput = { readonly publicKey: string; readonly name: string; readonly password: string };

/** `POST /addons/keys` with the password; an empty name is sent as `null`. */
export function useTrustKey() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ publicKey, name, password }: TrustKeyInput) =>
      unwrap(await api.POST('/api/v1/addons/keys', { body: { publicKey: publicKey.trim(), name: name.trim() === '' ? null : name.trim(), password } })),
    onSettled: () => queries.invalidateQueries({ queryKey: keysKey }),
  });
}

export function useUntrustKey() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (fingerprint: string) => {
      unwrap(await api.DELETE('/api/v1/addons/keys/{fingerprint}', { params: { path: { fingerprint } } }));
    },
    onSettled: () => queries.invalidateQueries({ queryKey: keysKey }),
  });
}
