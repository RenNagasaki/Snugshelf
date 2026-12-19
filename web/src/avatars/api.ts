import { useMutation, useQueryClient } from '@tanstack/react-query';
import { unwrap, type UserView } from '../api/client';
import { useServices } from '../app/context';
import { appearanceKey, type AppearanceView } from '../ui/appearance';
import type { CropRect } from './crop';

/** Upload limit of the server (`AvatarRules.MaxBytes`): a larger file is refused before it is sent. */
export const maxUploadBytes = 10 * 1024 * 1024;

/** Types the server reads by their magic bytes; the file picker offers only these. */
export const acceptedTypes = 'image/gif,image/png,image/jpeg';

export interface Upload {
  readonly file: Blob;
  readonly crop: CropRect;
}

/** Multipart body of the upload routes: `file` plus the crop in source pixels. */
export function uploadForm({ file, crop }: Upload): FormData {
  const form = new FormData();
  form.append('file', file);
  form.append('x', String(crop.x));
  form.append('y', String(crop.y));
  form.append('width', String(crop.width));
  form.append('height', String(crop.height));
  return form;
}

const asForm = { bodySerializer: (body: unknown) => body as FormData } as const;

function useOwnAvatarChanged() {
  const client = useQueryClient();
  return (avatarUrl: string | null) => {
    client.setQueryData<UserView>(['users', 'me'], (me) => (me === undefined ? me : { ...me, avatarUrl }));
    void client.invalidateQueries({ queryKey: ['users'], exact: true });
  };
}

/** `PUT /users/me/avatar`; the profile button and the account page show the new URL at once. */
export function useSetOwnAvatar() {
  const { api } = useServices();
  const changed = useOwnAvatarChanged();
  return useMutation({
    mutationFn: async (upload: Upload) =>
      unwrap(
        await api.PUT('/api/v1/users/me/avatar', {
          body: uploadForm(upload) as never,
          ...asForm,
        }),
      ),
    onSuccess: (view) => {
      changed(view.avatarUrl);
    },
  });
}

export function useDeleteOwnAvatar() {
  const { api } = useServices();
  const changed = useOwnAvatarChanged();
  return useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/users/me/avatar'));
    },
    onSuccess: () => {
      changed(null);
    },
  });
}

/** `PUT /appearance/logo` (admins); the answer is the whole appearance and replaces the cached one. */
export function useSetLogo() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (upload: Upload) =>
      unwrap(
        await api.PUT('/api/v1/appearance/logo', {
          body: uploadForm(upload) as never,
          ...asForm,
        }),
      ),
    onSuccess: (view: AppearanceView) => {
      client.setQueryData(appearanceKey, view);
    },
  });
}

export function useDeleteLogo() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async () => unwrap(await api.DELETE('/api/v1/appearance/logo')),
    onSuccess: (view: AppearanceView) => {
      client.setQueryData(appearanceKey, view);
    },
  });
}
