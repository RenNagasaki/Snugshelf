import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import { WatchlistWishes } from '../discover/WatchlistWishes';
import { CardWatchlistAction, ItemStateActions } from '../item-state/ItemStateActions';
import { StateListLinks, StateListPage } from '../item-state/StateList';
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

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 10, Component: ItemStateActions }],
  cardActions: [{ order: 10, Component: CardWatchlistAction }],
  header: [{ order: 20, Component: StateListLinks }],
};
