import { CardWatchlistAction, ItemStateActions } from '../item-state/ItemStateActions';
import type { ItemSlots } from '../item/slots';
import type { NavEntry } from './root';

/**
 * Bereich `item-state`: trägt nur Slots bei (`item/slots.ts`), Bausteine in `src/item-state/`, Texte
 * `locales/<sprache>/item-state.json` (Plan `m2-state`).
 */
export const routes = [] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 10, Component: ItemStateActions }],
  cardActions: [{ order: 10, Component: CardWatchlistAction }],
};
