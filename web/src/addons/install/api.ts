import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '../../api/client';
import { useServices } from '../../app/context';
import { addonsKey } from '../model';
import type { InspectSource } from './model';

/** `POST /addons/install/inspect`: fetches, checks and stages a package; nothing is installed yet. */
export function useInspectPackage() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async (source: InspectSource) => {
      const body =
        'url' in source
          ? { url: source.url.trim(), sha256: source.sha256.trim().toLowerCase(), repositoryId: null, addonId: null, version: null }
          : { url: null, sha256: null, repositoryId: source.repositoryId, addonId: source.addonId, version: source.version };
      return unwrap(await api.POST('/api/v1/addons/install/inspect', { body }));
    },
  });
}

/** `POST /addons/{id}/update`: inspects the update the update check found, like an install inspection. */
export function useInspectUpdate(addonId: string) {
  const { api } = useServices();
  return useMutation({ mutationFn: async () => unwrap(await api.POST('/api/v1/addons/{id}/update', { params: { path: { id: addonId } } })) });
}

/** `POST /addons/install`: commits an inspection with the password; every outcome reloads the list. */
export function useCommitInstall() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ token, confirmUnsigned, password }: { readonly token: string; readonly confirmUnsigned: boolean; readonly password: string }) =>
      unwrap(await api.POST('/api/v1/addons/install', { body: { token, confirmUnsigned, password } })),
    onSettled: () => queries.invalidateQueries({ queryKey: addonsKey }),
  });
}

/** The live entries of one repository index (`GET /addons/repositories/{id}/addons`), read while the install dialog shows them. */
export function useRepositoryEntries(repositoryId: string | null) {
  const { api } = useServices();
  return useQuery({
    queryKey: ['addon-repository-entries', repositoryId],
    enabled: repositoryId !== null,
    staleTime: 0,
    gcTime: 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/addons/repositories/{id}/addons', { params: { path: { id: repositoryId ?? '' } } })),
  });
}
