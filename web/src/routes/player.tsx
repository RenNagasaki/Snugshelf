import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { PlayerPage } from '../pages/player';
import { CardPlayAction, PlayAction } from '../player/PlayAction';
import { ShowPrefsPanel } from '../player/ShowPrefsPanel';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `player` (ROADMAP M3 0c): Route `/play/$id`, Knopf „Abspielen“ im Slot `actions` (order 5, vor `item-state`
 * 10 und `item-edit` 20), Slot `panels` order 30 = Spurwahl je Serie, Bausteine in `src/player/` (`progress.ts`), Texte `locales/<sprache>/player.json`.
 */
/** `playlist`: the next entry follows at the end (D123); `start=0`: "From start", play from 0 instead of the position. */
export interface PlayerSearch {
  readonly playlist?: string;
  readonly start?: 0;
}

export function validatePlayerSearch(search: Record<string, unknown>): PlayerSearch {
  return {
    ...(typeof search.playlist === 'string' && search.playlist !== '' ? { playlist: search.playlist } : {}),
    ...(search.start === 0 || search.start === '0' ? { start: 0 } : {}),
  };
}

const playerRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/play/$id',
  validateSearch: validatePlayerSearch,
  component: function PlayerRoute() {
    const { id } = playerRoute.useParams();
    const { playlist, start } = playerRoute.useSearch();
    return (
      <RequireAuth>
        <PlayerPage id={id} fromStart={start === 0} {...(playlist === undefined ? {} : { playlist })} />
      </RequireAuth>
    );
  },
});

export const routes = [playerRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 5, Component: PlayAction }],
  cardActions: [{ order: 5, Component: CardPlayAction }],
  // Spurwahl je Serie (D83): nur Serien und angemeldet (prüft die Komponente).
  panels: [{ order: 30, Component: ShowPrefsPanel }],
};
