import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { WatchlistWishes } from '../discover/WatchlistWishes';
import { CardWatchlistAction, ItemStateActions } from '../item-state/ItemStateActions';
import { StateListPage } from '../item-state/StateList';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `item-state`: Slots (`item/slots.ts`) und die Seiten `/watchlist` und `/favorites` (D127), Bausteine in
 * `src/item-state/`, Texte `locales/<sprache>/item-state.json` (Plan `m2-state`).
 */
const watchlistRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/watchlist',
  component: () => (
    <RequireAuth>
      <StateListPage list="watchlist">
        <WatchlistWishes />
      </StateListPage>
    </RequireAuth>
  ),
});

const favoritesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/favorites',
  component: () => (
    <RequireAuth>
      <StateListPage list="favorites" />
    </RequireAuth>
  ),
});

export const routes = [watchlistRoute, favoritesRoute] as const;

/** Sidebar list (D150): `watchlist` (20) and `favorites` (21), before `playlists` (22). */
export const nav: readonly NavEntry[] = [
  {
    order: 20,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useWatchlistLinks() {
      const { t } = useTranslation();
      const label = t('itemState.lists.watchlist.title');
      return [{ key: 'watchlist', label, link: <Link to="/watchlist">{label}</Link> }];
    },
  },
  {
    order: 21,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useFavoritesLinks() {
      const { t } = useTranslation();
      const label = t('itemState.lists.favorites.title');
      return [{ key: 'favorites', label, link: <Link to="/favorites">{label}</Link> }];
    },
  },
];

export const slots: ItemSlots = {
  actions: [{ order: 10, Component: ItemStateActions }],
  cardActions: [{ order: 10, Component: CardWatchlistAction }],
};
