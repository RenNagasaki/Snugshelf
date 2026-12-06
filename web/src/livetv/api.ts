import { keepPreviousData, useInfiniteQuery, useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import type { ChannelAudioPinInput, ChannelCreate, ChannelPatch, ClipPage, FillerPresetInput, ScheduleView } from './model';

export interface ClipFilter {
  readonly libraryId?: string;
  readonly tag?: string;
  readonly q?: string;
}

/**
 * Query keys of the area. The cached value of every key is the unwrapped API response unchanged (no `select` in the
 * cache): other areas (`m6-stitch`) read `channels` and `channel` with their own `queryFn`.
 */
export const liveTvKeys = {
  all: ['livetv'] as const,
  channels: ['livetv', 'channels'] as const,
  channel: (id: string) => ['livetv', 'channel', id] as const,
  schedule: (id: string) => ['livetv', 'schedule', id] as const,
  guidePrefix: ['livetv', 'guide'] as const,
  guide: (from: string, to: string, channelIds?: readonly string[]) => ['livetv', 'guide', from, to, channelIds ?? 'all'] as const,
  presets: ['livetv', 'presets'] as const,
  clipsPrefix: ['livetv', 'clips'] as const,
  clips: (filter: ClipFilter) => ['livetv', 'clips', filter] as const,
  clipTagsPrefix: ['livetv', 'clipTags'] as const,
  clipTags: (libraryId?: string) => ['livetv', 'clipTags', libraryId] as const,
  options: ['livetv', 'options'] as const,
  users: ['livetv', 'users'] as const,
  audioPins: (id: string) => ['livetv', 'audioPins', id] as const,
  audioTracksOf: (id: string) => ['livetv', 'audioTracks', id] as const,
  audioTracks: (id: string, itemId: string, versionId?: string) => ['livetv', 'audioTracks', id, itemId, versionId ?? 'default'] as const,
};

export function useChannels() {
  const { api } = useServices();
  return useQuery({ queryKey: liveTvKeys.channels, queryFn: async () => unwrap(await api.GET('/api/v1/channels')) });
}

export function useChannel(id: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.channel(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/channels/{id}', { params: { path: { id } } })),
  });
}

export function useSchedule(id: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.schedule(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/channels/{id}/schedule', { params: { path: { id } } })),
  });
}

/** Programs of all (or the given) channels between `from` and `to` (ISO, at most 24 h apart); paging keeps the rows. */
export function useGuide(from: string, to: string, channelIds?: readonly string[]) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.guide(from, to, channelIds),
    placeholderData: keepPreviousData,
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/guide', {
          params: { query: channelIds === undefined ? { from, to } : { from, to, channelIds: [...channelIds] } },
        }),
      ),
  });
}

export function useFillerPresets() {
  const { api } = useServices();
  return useQuery({ queryKey: liveTvKeys.presets, queryFn: async () => unwrap(await api.GET('/api/v1/filler-presets')) });
}

export function useClips(filter: ClipFilter) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: liveTvKeys.clips(filter),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (page: ClipPage) => page.nextCursor ?? undefined,
    queryFn: async ({ pageParam, signal }) =>
      unwrap(
        await api.GET('/api/v1/clips', {
          params: { query: { ...filter, ...(pageParam === undefined ? {} : { cursor: pageParam }) } },
          signal,
        }),
      ),
  });
}

/** Tag counts for suggestions; creators only, so a 403 is final (no retry). */
export function useClipTags(libraryId?: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.clipTags(libraryId),
    retry: false,
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/clips/tags', { params: { query: libraryId === undefined ? {} : { libraryId } } })),
  });
}

export function useLiveTvOptions() {
  const { api } = useServices();
  return useQuery({ queryKey: liveTvKeys.options, queryFn: async () => unwrap(await api.GET('/api/v1/livetv/options')) });
}

/** Editor user directory; callers without editor rights get 403 `channel.edit_forbidden`, so no retry. */
export function useLiveTvUsers(enabled: boolean) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.users,
    enabled,
    retry: false,
    queryFn: async () => unwrap(await api.GET('/api/v1/livetv/users')),
  });
}

function channelChanged(client: QueryClient, id: string) {
  void client.invalidateQueries({ queryKey: liveTvKeys.channels });
  void client.invalidateQueries({ queryKey: liveTvKeys.channel(id) });
  void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
}

export function useCreateChannel() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (body: ChannelCreate) => unwrap(await api.POST('/api/v1/channels', { body })),
    onSuccess: (view) => {
      client.setQueryData(liveTvKeys.channel(view.id), view);
      void client.invalidateQueries({ queryKey: liveTvKeys.channels });
    },
  });
}

export function usePatchChannel() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, body }: { id: string; body: ChannelPatch }) =>
      unwrap(await api.PATCH('/api/v1/channels/{id}', { params: { path: { id } }, body })),
    onSuccess: (view) => {
      client.setQueryData(liveTvKeys.channel(view.id), view);
      void client.invalidateQueries({ queryKey: liveTvKeys.channels });
      void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
    },
  });
}

export function useDeleteChannel() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/channels/{id}', { params: { path: { id } } }));
      return id;
    },
    onSuccess: (id) => {
      client.removeQueries({ queryKey: liveTvKeys.channel(id) });
      client.removeQueries({ queryKey: liveTvKeys.schedule(id) });
      void client.invalidateQueries({ queryKey: liveTvKeys.channels });
      void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
    },
  });
}

export function useResetChannel() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => unwrap(await api.POST('/api/v1/channels/{id}/reset', { params: { path: { id } } })),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
    },
  });
}

/** Sends the file itself as the body with its own type (`image/png` or `image/webp`), not as JSON or a form. */
export function usePutLogo() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, file }: { id: string; file: Blob }) =>
      unwrap(
        await api.PUT('/api/v1/channels/{id}/logo', {
          params: { path: { id } },
          body: file as unknown as string,
          bodySerializer: (body: unknown) => body as Blob,
          headers: { 'Content-Type': file.type },
        }),
      ),
    onSuccess: (_, { id }) => {
      channelChanged(client, id);
    },
  });
}

export function useDeleteLogo() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/channels/{id}/logo', { params: { path: { id } } }));
      return id;
    },
    onSuccess: (id) => {
      channelChanged(client, id);
    },
  });
}

export function usePutSchedule() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, body }: { id: string; body: ScheduleView }) =>
      unwrap(await api.PUT('/api/v1/channels/{id}/schedule', { params: { path: { id } }, body })),
    onSuccess: (view, { id }) => {
      client.setQueryData(liveTvKeys.schedule(id), view);
      void client.invalidateQueries({ queryKey: liveTvKeys.channels });
      void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
    },
  });
}

export function useCreatePreset() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (body: FillerPresetInput) => unwrap(await api.POST('/api/v1/filler-presets', { body })),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: liveTvKeys.presets });
    },
  });
}

export function usePutPreset() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, body }: { id: string; body: FillerPresetInput }) =>
      unwrap(await api.PUT('/api/v1/filler-presets/{id}', { params: { path: { id } }, body })),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: liveTvKeys.presets });
    },
  });
}

export function useDeletePreset() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/filler-presets/{id}', { params: { path: { id } } }));
      return id;
    },
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: liveTvKeys.presets });
    },
  });
}

/** Replaces the manual tags of a clip; the clip lists and tag counts reload, the response is not shown. */
export function usePutClipTags() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ itemId, tags }: { itemId: string; tags: readonly string[] }) =>
      unwrap(await api.PUT('/api/v1/clips/{itemId}/tags', { params: { path: { itemId } }, body: [...tags] })),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: liveTvKeys.clipsPrefix });
      void client.invalidateQueries({ queryKey: liveTvKeys.clipTagsPrefix });
    },
  });
}

/** Audio track pins of a channel (editors only: a 403 or 404 is final). */
export function useAudioPins(id: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.audioPins(id),
    retry: false,
    queryFn: async () => unwrap(await api.GET('/api/v1/channels/{id}/audio-pins', { params: { path: { id } } })),
  });
}

/** Versions and embedded audio tracks of an item for a pin; without `versionId` the default version. */
export function useAudioTracks(id: string, itemId: string, versionId?: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: liveTvKeys.audioTracks(id, itemId, versionId),
    retry: false,
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/channels/{id}/audio-pins/{itemId}', {
          params: { path: { id, itemId }, query: versionId === undefined ? {} : { mediaVersionId: versionId } },
        }),
      ),
  });
}

export function audioPinsChanged(client: QueryClient, id: string) {
  void client.invalidateQueries({ queryKey: liveTvKeys.audioPins(id) });
  void client.invalidateQueries({ queryKey: liveTvKeys.audioTracksOf(id) });
}

export function usePutAudioPin() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, itemId, body }: { id: string; itemId: string; body: ChannelAudioPinInput }) =>
      unwrap(await api.PUT('/api/v1/channels/{id}/audio-pins/{itemId}', { params: { path: { id, itemId } }, body })),
    onSuccess: (_, { id }) => {
      audioPinsChanged(client, id);
    },
  });
}

export function useDeleteAudioPin() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ id, itemId }: { id: string; itemId: string }) => {
      unwrap(await api.DELETE('/api/v1/channels/{id}/audio-pins/{itemId}', { params: { path: { id, itemId } } }));
    },
    onSuccess: (_, { id }) => {
      audioPinsChanged(client, id);
    },
  });
}
