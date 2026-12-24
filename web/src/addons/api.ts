import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { addonsKey, type AddonView } from './model';

export function useAddons() {
  const { api } = useServices();
  return useQuery({
    queryKey: addonsKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/addons')),
  });
}

export type AddonCommand =
  | { readonly action: 'enable' | 'disable' | 'remove' | 'undoRemoval'; readonly id: string }
  | { readonly action: 'confirm'; readonly id: string; readonly password: string };

/** Enable, disable, remove, undo removal and confirm; every outcome reloads the list. */
export function useAddonCommand() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (command: AddonCommand): Promise<unknown> => {
      const path = { params: { path: { id: command.id } } };
      switch (command.action) {
        case 'enable':
        case 'disable':
          return unwrap(await api.PUT('/api/v1/addons/{id}/enabled', { ...path, body: { enabled: command.action === 'enable' } }));
        case 'remove':
          return unwrap(await api.DELETE('/api/v1/addons/{id}', path));
        case 'undoRemoval':
          return unwrap(await api.DELETE('/api/v1/addons/{id}/removal', path));
        case 'confirm':
          return unwrap(await api.POST('/api/v1/addons/{id}/confirm', { ...path, body: { password: command.password } }));
      }
    },
    onSettled: () => queries.invalidateQueries({ queryKey: addonsKey }),
  });
}

/** `POST /addons/{id}/delete-data` with the password; answers the job id (also of a job queued already). */
export function useDeleteAddonData(addon: AddonView) {
  const { api } = useServices();
  return useMutation({
    mutationFn: async (password: string) =>
      unwrap(await api.POST('/api/v1/addons/{id}/delete-data', { params: { path: { id: addon.id } }, body: { password } })),
  });
}

export function useRestartServer() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async (password: string) => {
      unwrap(await api.POST('/api/v1/admin/restart', { body: { password } }));
    },
  });
}

export function useUpdateCheck() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/addons/update-check')),
  });
}
