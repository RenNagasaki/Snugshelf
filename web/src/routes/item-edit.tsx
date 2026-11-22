import type { ItemSlots } from '../item/slots';
import type { NavEntry } from './root';

/**
 * Bereich `item-edit`: trägt nur Slots bei (`item/slots.ts`), Bausteine in `src/item-edit/`, Texte
 * `locales/<sprache>/item-edit.json` (Plan `m2-metadata-editor`).
 */
export const routes = [] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
