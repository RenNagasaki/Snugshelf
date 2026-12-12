import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { YouTubeLibraryPage } from '../youtube/YouTubeLibraryPage';
import { YouTubeWatchPage } from '../youtube/YouTubeWatchPage';
import { parseYouTubeLibrarySearch } from '../youtube/search';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `youtube` (D155 (i)): channel feed of a YouTube library and the embedded player; the sidebar link comes with the
 * library links (`browse/LibraryNav.tsx`). Building blocks in `src/youtube/`, texts `locales/<language>/youtube.json`.
 */
const libraryRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId',
  validateSearch: parseYouTubeLibrarySearch,
  component: function YouTubeLibraryRoute() {
    const { libraryId } = libraryRoute.useParams();
    const search = libraryRoute.useSearch();
    return (
      <RequireAuth>
        <YouTubeLibraryPage key={libraryId} libraryId={libraryId} search={search} />
      </RequireAuth>
    );
  },
});

const watchRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/youtube/$libraryId/watch/$videoId',
  component: function YouTubeWatchRoute() {
    const { libraryId, videoId } = watchRoute.useParams();
    return (
      <RequireAuth>
        <YouTubeWatchPage key={videoId} libraryId={libraryId} videoId={videoId} />
      </RequireAuth>
    );
  },
});

export const routes = [libraryRoute, watchRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
