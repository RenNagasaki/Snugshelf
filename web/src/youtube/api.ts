import { useInfiniteQuery, useMutation, useQuery, useQueryClient, type InfiniteData } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import type { VideoSource } from './model';

export type YouTubeAccountView = components['schemas']['YouTubeAccountView'];
export type YouTubeLibraryView = components['schemas']['YouTubeLibraryView'];
export type YouTubeSubscriptionView = components['schemas']['YouTubeSubscriptionView'];
export type YouTubeSubscriptionPage = components['schemas']['YouTubeSubscriptionPage'];
export type YouTubeVideoView = components['schemas']['YouTubeVideoView'];
export type YouTubeFeedPage = components['schemas']['YouTubeFeedPage'];
export type YouTubeChannelUploads = components['schemas']['YouTubeChannelUploads'];
export type YouTubePlaylistSummary = components['schemas']['YouTubePlaylistSummary'];
export type YouTubePlaylistDetail = components['schemas']['YouTubePlaylistDetail'];
export type YouTubeVideoStateView = components['schemas']['YouTubeVideoStateView'];

export const youTubeKeys = {
  all: ['youtube'] as const,
  account: ['youtube', 'account'] as const,
  library: (libraryId: string) => ['youtube', libraryId, 'library'] as const,
  subscriptions: (libraryId: string) => ['youtube', libraryId, 'subscriptions'] as const,
  lists: (libraryId: string) => ['youtube', libraryId, 'list'] as const,
  feed: (libraryId: string) => ['youtube', libraryId, 'list', 'feed'] as const,
  uploads: (libraryId: string, channelId: string) => ['youtube', libraryId, 'list', 'channel', channelId] as const,
  playlists: (libraryId: string) => ['youtube', libraryId, 'playlists'] as const,
  playlist: (libraryId: string, playlistId: string) => ['youtube', libraryId, 'list', 'playlist', playlistId] as const,
  video: (libraryId: string, videoId: string) => ['youtube', libraryId, 'video', videoId] as const,
};

const libraryPath = (libraryId: string) => ({ params: { path: { libraryId } } });

export function useYouTubeAccount() {
  const { api } = useServices();
  return useQuery({ queryKey: youTubeKeys.account, queryFn: async () => unwrap(await api.GET('/api/v1/youtube/account')) });
}

/** Starts the Google consent: the server answers the consent URL, the browser leaves for it. */
export function useStartYouTubeLink() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/youtube/account/link')),
    onSuccess: (start) => {
      window.location.assign(start.url);
    },
  });
}

export function useUnlinkYouTube() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/youtube/account'));
    },
    onSettled: async () => {
      await queries.invalidateQueries({ queryKey: youTubeKeys.all });
    },
  });
}

export function useYouTubeLibrary(libraryId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.library(libraryId),
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}', libraryPath(libraryId))),
  });
}

export function useYouTubeSubscriptions(libraryId: string, enabled = true) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.subscriptions(libraryId),
    enabled,
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}/channels', libraryPath(libraryId))),
  });
}

/** Switches the bell of one channel and puts the answer into the cached subscriptions and the channel page. */
export function useSetBell(libraryId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ channelId, on }: { channelId: string; on: boolean }) =>
      unwrap(
        await api.PUT('/api/v1/youtube/libraries/{libraryId}/channels/{channelId}/bell', {
          params: { path: { libraryId, channelId } },
          body: { on },
        }),
      ),
    onSuccess: (view) => {
      queries.setQueryData<YouTubeSubscriptionPage>(youTubeKeys.subscriptions(libraryId), (page) =>
        page === undefined ? page : { ...page, items: page.items.map((c) => (c.channelId === view.channelId ? { ...c, bell: view.bell } : c)) },
      );
      queries.setQueryData<InfiniteData<YouTubeChannelUploads>>(youTubeKeys.uploads(libraryId, view.channelId), (data) =>
        data === undefined ? data : { ...data, pages: data.pages.map((p) => ({ ...p, bell: view.bell })) },
      );
    },
  });
}

export const feedPageSize = 30;

export function useYouTubeFeed(libraryId: string, enabled = true) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: youTubeKeys.feed(libraryId),
    enabled,
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(
        await api.GET('/api/v1/youtube/libraries/{libraryId}/videos', {
          params: { path: { libraryId }, query: { limit: feedPageSize, ...(pageParam === null ? {} : { before: pageParam }) } },
        }),
      ),
    getNextPageParam: (last) => last.nextBefore,
  });
}

export function useChannelUploads(libraryId: string, channelId: string) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: youTubeKeys.uploads(libraryId, channelId),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(
        await api.GET('/api/v1/youtube/libraries/{libraryId}/channels/{channelId}/videos', {
          params: { path: { libraryId, channelId }, query: pageParam === null ? {} : { page: pageParam } },
        }),
      ),
    getNextPageParam: (last) => last.nextPage,
  });
}

export function useYouTubePlaylists(libraryId: string, enabled = true) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.playlists(libraryId),
    enabled,
    queryFn: async () => unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}/playlists', libraryPath(libraryId))),
  });
}

export function useYouTubePlaylist(libraryId: string, playlistId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.playlist(libraryId, playlistId),
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/youtube/libraries/{libraryId}/playlists/{playlistId}', { params: { path: { libraryId, playlistId } } })),
  });
}

const sourceQuery = (source: VideoSource | undefined) =>
  source === undefined ? {} : { from: source.from, ...(source.position === undefined ? {} : { position: source.position }) };

export function useYouTubeVideo(libraryId: string, videoId: string, source: VideoSource | undefined) {
  const { api } = useServices();
  return useQuery({
    queryKey: youTubeKeys.video(libraryId, videoId),
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/youtube/libraries/{libraryId}/videos/{videoId}', {
          params: { path: { libraryId, videoId }, query: sourceQuery(source) },
        }),
      ),
    // The page owns the position while it plays: a refetch would restart the frame at an older position.
    refetchOnWindowFocus: false,
  });
}

/** The next video of the list the video was opened from; null at the end of the list (204). */
export function useNextVideo(libraryId: string) {
  const { api } = useServices();
  return useMutation({
    mutationFn: async ({ videoId, source }: { videoId: string; source: VideoSource }): Promise<YouTubeVideoView | null> => {
      const answer = await api.GET('/api/v1/youtube/libraries/{libraryId}/videos/{videoId}/next', {
        params: { path: { libraryId, videoId }, query: sourceQuery(source) },
      });
      if (answer.response.status === 204) return null;
      return unwrap(answer) ?? null;
    },
  });
}

function withState<T extends { readonly videoId: string; readonly watched: boolean; readonly positionSeconds: number | string | null }>(
  video: T,
  state: YouTubeVideoStateView,
): T {
  return video.videoId === state.videoId ? { ...video, watched: state.watched, positionSeconds: state.positionSeconds } : video;
}

/** Stores watched or the position and puts the answer into every cached list of the library and the video. */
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
    onSuccess: (state) => {
      queries.setQueryData<YouTubeVideoView>(youTubeKeys.video(libraryId, state.videoId), (video) => (video === undefined ? video : withState(video, state)));
      queries.setQueriesData<InfiniteData<{ items: YouTubeVideoView[] }> | { items: YouTubeVideoView[] }>({ queryKey: youTubeKeys.lists(libraryId) }, (data) => {
        if (data === undefined) return data;
        if ('pages' in data) return { ...data, pages: data.pages.map((p) => ({ ...p, items: p.items.map((v) => withState(v, state)) })) };
        return { ...data, items: data.items.map((v) => withState(v, state)) };
      });
    },
  });
}
