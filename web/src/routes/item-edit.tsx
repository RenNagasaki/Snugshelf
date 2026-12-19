import { ItemEditAction } from '../item-edit/ItemEditor';
import type { ItemSlots } from '../item/slots';
import type { NavEntry } from './root';

/**
 * Bereich `item-edit`: trägt nur Slots bei (`item/slots.ts`), Bausteine in `src/item-edit/`, Texte
 * `locales/<sprache>/item-edit.json` (Plan `m2-metadata-editor`). `actions` order 20, 10 hat `item-state`.
 */
export const routes = [] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 20, Component: ItemEditAction }],
};
