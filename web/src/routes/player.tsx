import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { PlayerPage } from '../pages/player';
import { PlayAction } from '../player/PlayAction';
import { ShowPrefsPanel } from '../player/ShowPrefsPanel';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `player` (ROADMAP M3 0c): Route `/play/$id`, Knopf „Abspielen“ im Slot `actions` (order 5, vor `item-state`
 * 10 und `item-edit` 20), Slot `panels` order 30 = Spurwahl je Serie, Bausteine in `src/player/` (`progress.ts`), Texte `locales/<sprache>/player.json`.
 */
const playerRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/play/$id',
  component: function PlayerRoute() {
    const { id } = playerRoute.useParams();
    return (
      <RequireAuth>
        <PlayerPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [playerRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 5, Component: PlayAction }],
  // Spurwahl je Serie (D83): nur Serien und angemeldet (prüft die Komponente).
  panels: [{ order: 30, Component: ShowPrefsPanel }],
};
