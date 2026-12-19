import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { PlaylistPage, PlaylistsPage } from '../pages/playlists';
import { playlistQuery } from '../playlists/api';
import { CardPlaylistAction, PlaylistAction } from '../playlists/AddToPlaylist';
import { preload } from '../app/preload';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `playlists` (D123): `/playlists` und `/playlists/$id`, Seitenleiste (Liste) order 22, Knopf „Zur Playlist“ im Slot
 * `actions` (order 15) und `cardActions` (order 20), Bausteine in `src/playlists/`, Texte `locales/<sprache>/playlists.json`.
 */
const listRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/playlists',
  component: () => (
    <RequireAuth>
      <PlaylistsPage />
    </RequireAuth>
  ),
});

const detailRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/playlists/$id',
  loader: ({ context, cause, params }) => preload(context, cause, (client, api) => client.query({ ...playlistQuery(api, params.id), staleTime: 'static' })),
  component: function PlaylistRoute() {
    const { id } = detailRoute.useParams();
    return (
      <RequireAuth>
        <PlaylistPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [listRoute, detailRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 22,
    group: 'main',
    visible: 'signedIn',
    useLinks: function usePlaylistsLinks() {
      const { t } = useTranslation();
      const label = t('nav.playlists');
      return [{ key: 'playlists', label, link: <Link to="/playlists">{label}</Link> }];
    },
  },
];

export const slots: ItemSlots = {
  actions: [{ order: 15, Component: PlaylistAction }],
  cardActions: [{ order: 20, Component: CardPlaylistAction }],
};
