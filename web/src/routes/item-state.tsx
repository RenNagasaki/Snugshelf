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

/** Seitenleiste, Gruppe „Meine Medien“: nach „Stöbern“ (6), vor „Playlists“ (9). */
export const nav: readonly NavEntry[] = [
  {
    order: 7,
    group: 'mine',
    visible: 'signedIn',
    Link: function WatchlistLink() {
      const { t } = useTranslation();
      return <Link to="/watchlist">{t('itemState.lists.watchlist.title')}</Link>;
    },
  },
  {
    order: 8,
    group: 'mine',
    visible: 'signedIn',
    Link: function FavoritesLink() {
      const { t } = useTranslation();
      return <Link to="/favorites">{t('itemState.lists.favorites.title')}</Link>;
    },
  },
];

export const slots: ItemSlots = {
  actions: [{ order: 10, Component: ItemStateActions }],
  cardActions: [{ order: 10, Component: CardWatchlistAction }],
};
