import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { chunk, maxFollowInputs } from './model';

export type YouTubeLibraryView = components['schemas']['YouTubeLibraryView'];
export type YouTubeChannelView = components['schemas']['YouTubeChannelView'];
export type YouTubeVideoView = components['schemas']['YouTubeVideoView'];
export type YouTubeFeedPage = components['schemas']['YouTubeFeedPage'];
export type YouTubeFollowResult = components['schemas']['YouTubeFollowResult'];
export type YouTubeImportView = components['schemas']['YouTubeImportView'];

export const youTubeKeys = {
  all: ['youtube'] as const,
  library: (libraryId: string) => ['youtube', libraryId, 'library'] as const,
  channels: (libraryId: string) => ['youtube', libraryId, 'channels'] as const,
  feeds: (libraryId: string) => ['youtube', libraryId, 'feed'] as const,
  feed: (libraryId: string, channel: string | null) => ['youtube', libraryId, 'feed', channel ?? ''] as const,
  video: (libraryId: string, videoId: string) => ['youtube', libraryId, 'video', videoId] as const,
  import: (importId: string) => ['youtube', 'import', importId] as const,
};

const libraryPath = (libraryId: string) => ({ params: { path: { libraryId } } });

export function useYouTubeLibrary(libraryId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.library(libraryId),
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}', libraryPath(libraryId))),
  });
}

export function useYouTubeChannels(libraryId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.channels(libraryId),
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}/channels', libraryPath(libraryId))),
  });
}

export const feedPageSize = 30;

export function useYouTubeFeed(libraryId: string, channel: string | null) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: youTubeKeys.feed(libraryId, channel),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(
        await api.GET('/api/v1/youtube/libraries/{libraryId}/videos', {
          params: {
            path: { libraryId },
            query: { limit: feedPageSize, ...(channel === null ? {} : { channel }), ...(pageParam === null ? {} : { before: pageParam }) },
          },
        }),
      ),
    getNextPageParam: (last) => last.nextBefore,
  });
}

export function useYouTubeVideo(libraryId: string, videoId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.video(libraryId, videoId),
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}/videos/{videoId}', { params: { path: { libraryId, videoId } } })),
    // The page owns the position while it plays: a refetch would restart the frame at an older position.
    refetchOnWindowFocus: false,
  });
}

/** Follows the inputs in calls of at most {@link maxFollowInputs}; the answers in input order. */
export function useFollowChannels(libraryId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (inputs: readonly string[]) => {
      const results: YouTubeFollowResult[] = [];
      for (const part of chunk(inputs, maxFollowInputs)) {
        const answer = unwrap(
          await api.POST('/api/v1/youtube/libraries/{libraryId}/channels', { ...libraryPath(libraryId), body: { channels: part } }),
        );
        results.push(...answer.results);
      }
      return results;
    },
    onSettled: async () => {
      await queries.invalidateQueries({ queryKey: youTubeKeys.channels(libraryId) });
      await queries.invalidateQueries({ queryKey: youTubeKeys.feeds(libraryId) });
    },
  });
}

export function useUnfollowChannel(libraryId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (channelId: string) => {
      unwrap(await api.DELETE('/api/v1/youtube/libraries/{libraryId}/channels/{channelId}', { params: { path: { libraryId, channelId } } }));
    },
    onSettled: async () => {
      await queries.invalidateQueries({ queryKey: youTubeKeys.channels(libraryId) });
      await queries.invalidateQueries({ queryKey: youTubeKeys.feeds(libraryId) });
    },
  });
}

/** Stores watched or the position and puts the answer into the cached feed pages and the video. */
export function useSetVideoState(libraryId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ videoId, watched, positionSeconds }: { videoId: string; watched?: boolean; positionSeconds?: number }) =>
      unwrap(
        await api.PUT('/api/v1/youtube/libraries/{libraryId}/videos/{videoId}/state', {
          params: { path: { libraryId, videoId } },
          body: { ...(watched === undefined ? {} : { watched }), ...(positionSeconds === undefined ? {} : { positionSeconds }) },
        }),
      ),
    onSuccess: (view) => {
      queries.setQueryData(youTubeKeys.video(libraryId, view.videoId), view);
      queries.setQueriesData<{ pages: YouTubeFeedPage[]; pageParams: unknown[] }>({ queryKey: youTubeKeys.feeds(libraryId) }, (data) =>
        data === undefined
          ? data
          : { ...data, pages: data.pages.map((page) => ({ ...page, items: page.items.map((v) => (v.videoId === view.videoId ? view : v)) })) },
      );
    },
  });
}

export function useMarkUnavailable(libraryId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (videoId: string) => {
      unwrap(await api.POST('/api/v1/youtube/libraries/{libraryId}/videos/{videoId}/unavailable', { params: { path: { libraryId, videoId } } }));
    },
    onSuccess: async () => {
      await queries.invalidateQueries({ queryKey: youTubeKeys.feeds(libraryId) });
    },
  });
}

/** The subscription list of one Google sign-in: the server hands it out once, so it is never fetched again. */
export function useYouTubeImport(importId: string | undefined) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.import(importId ?? ''),
    enabled: importId !== undefined,
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/oauth/import/{id}', { params: { path: { id: importId ?? '' } } })),
    staleTime: Infinity,
    gcTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
  });
}

export function useStartImport() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async (libraryId: string) => unwrap(await api.GET('/api/v1/youtube/oauth/start', { params: { query: { libraryId } } })),
    onSuccess: (start) => {
      window.location.assign(start.url);
    },
  });
}
