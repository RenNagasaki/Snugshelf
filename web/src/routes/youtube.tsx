import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { YouTubeAccountPage } from '../youtube/YouTubeAccountPage';
import { YouTubeLibraryPage } from '../youtube/YouTubeLibraryPage';
import { YouTubeChannelPage, YouTubePlaylistPage } from '../youtube/YouTubeListPages';
import { YouTubeWatchPage } from '../youtube/YouTubeWatchPage';
import { parseYouTubeAccountSearch, parseYouTubeWatchSearch } from '../youtube/search';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `youtube` (D155 (i), D164): a YouTube library from the caller's linked account (subscriptions, new videos,
 * playlists, channel uploads, playlist entries), the embedded player and the own account link `/account/youtube`;
 * the library link comes with the library links (`browse/LibraryNav.tsx`). Building blocks in `src/youtube/`,
 * texts `locales/<language>/youtube.json`.
 */
const libraryRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId',
  component: function YouTubeLibraryRoute() {
    const { libraryId } = libraryRoute.useParams();
    return (
      <RequireAuth>
        <YouTubeLibraryPage key={libraryId} libraryId={libraryId} />
      </RequireAuth>
    );
  },
});

const channelRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId/channel/$channelId',
  component: function YouTubeChannelRoute() {
    const { libraryId, channelId } = channelRoute.useParams();
    return (
      <RequireAuth>
        <YouTubeChannelPage key={`${libraryId}:${channelId}`} libraryId={libraryId} channelId={channelId} />
      </RequireAuth>
    );
  },
});

const playlistRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId/playlist/$playlistId',
  component: function YouTubePlaylistRoute() {
    const { libraryId, playlistId } = playlistRoute.useParams();
    return (
      <RequireAuth>
        <YouTubePlaylistPage key={`${libraryId}:${playlistId}`} libraryId={libraryId} playlistId={playlistId} />
      </RequireAuth>
    );
  },
});

const watchRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId/watch/$videoId',
  validateSearch: parseYouTubeWatchSearch,
  component: function YouTubeWatchRoute() {
    const { libraryId, videoId } = watchRoute.useParams();
    const search = watchRoute.useSearch();
    return (
      <RequireAuth>
        <YouTubeWatchPage key={videoId} libraryId={libraryId} videoId={videoId} search={search} />
      </RequireAuth>
    );
  },
});

const accountRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/account/youtube',
  validateSearch: parseYouTubeAccountSearch,
  component: function YouTubeAccountRoute() {
    const search = accountRoute.useSearch();
    return (
      <RequireAuth>
        <YouTubeAccountPage search={search} />
      </RequireAuth>
    );
  },
});

export const routes = [libraryRoute, channelRoute, playlistRoute, watchRoute, accountRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 29,
    group: 'settings',
    visible: 'signedIn',
    paths: ['/account/youtube'],
    Link: function YouTubeAccountLink() {
      const { t } = useTranslation();
      return <Link to="/account/youtube">{t('nav.youTubeAccount')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
