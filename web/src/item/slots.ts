import { createContext, useContext, type ComponentType } from 'react';
import type { components } from '../api/schema.gen';
import type { ItemCard, ItemDetail } from '../ui/items';

/**
 * Slots der Item-Seiten (ROADMAP M2 „0c WebUI“, Review `2026-11-21-m2-plans` B-6, M-6): Bereiche tragen Knöpfe und
 * Abschnitte bei, ohne die Dateien eines anderen Bereichs zu ändern. Jeder Bereich exportiert `slots` aus
 * `routes/<bereich>.tsx`, `router.tsx` sammelt sie wie `nav` (nach `order`, Lücken lassen, 10er).
 *
 * - `actions`: Knöpfe der Detailseite (Status, Editor), `panels`: Abschnitte darunter, `banner`: Hinweise über der
 *   Detailseite (M4: „wird am … gelöscht“).
 * - `cardActions`: kleine Knöpfe auf einer `PosterCard`.
 * - `header`: Kopfzeile in `routes/root.tsx` (z. B. Suchfeld), vor der Navigation.
 *
 * Wer etwas nur für Admins oder Angemeldete zeigt, prüft das selbst (`useAuth`) und rendert sonst `null`.
 *
 * Since Feedback I (D155) the detail page serves library items and Discover titles: `item` is set only for library
 * items, `title` always (kind and TMDB id, `itemId` for library items). A slot user that needs the library item renders
 * `null` without it.
 */
export interface SlotEntry<P> {
  readonly order: number;
  readonly Component: ComponentType<P>;
}

export interface ItemSlotTitle {
  readonly kind: ItemDetail['kind'];
  readonly tmdbId?: string | undefined;
  readonly itemId?: string | undefined;
  /** Display title of a Discover title (library items carry it in `item`). */
  readonly name?: string | undefined;
  /** Request availability of a Discover title, as the Discover detail endpoint returns it. */
  readonly availability?: components['schemas']['Availability'] | null | undefined;
}

export interface ItemSlotProps {
  readonly item?: ItemDetail | undefined;
  readonly title: ItemSlotTitle;
}

/** Slot props of a library item. */
export function itemSlotProps(item: ItemDetail): ItemSlotProps {
  const tmdbId = item.externalIds.tmdb;
  return { item, title: { kind: item.kind, tmdbId: tmdbId === '' ? undefined : tmdbId, itemId: item.id, name: item.title } };
}

export interface CardSlotProps {
  readonly card: ItemCard;
}

export interface ItemSlots {
  readonly actions?: readonly SlotEntry<ItemSlotProps>[];
  readonly panels?: readonly SlotEntry<ItemSlotProps>[];
  readonly banner?: readonly SlotEntry<ItemSlotProps>[];
  readonly cardActions?: readonly SlotEntry<CardSlotProps>[];
  readonly header?: readonly SlotEntry<object>[];
}

export type CollectedSlots = { readonly [K in keyof ItemSlots]-?: NonNullable<ItemSlots[K]> };

export const noSlots: CollectedSlots = { actions: [], panels: [], banner: [], cardActions: [], header: [] };

const byOrder = <P>(entries: readonly SlotEntry<P>[]) => [...entries].sort((a, b) => a.order - b.order);

/** Führt die Slots aller Bereiche zusammen, je Slot nach `order`. Zwei Einträge mit derselben `order` sind ein Fehler. */
export function collectSlots(areas: readonly ItemSlots[]): CollectedSlots {
  const collected: CollectedSlots = {
    actions: byOrder(areas.flatMap((a) => a.actions ?? [])),
    panels: byOrder(areas.flatMap((a) => a.panels ?? [])),
    banner: byOrder(areas.flatMap((a) => a.banner ?? [])),
    cardActions: byOrder(areas.flatMap((a) => a.cardActions ?? [])),
    header: byOrder(areas.flatMap((a) => a.header ?? [])),
  };
  for (const [name, entries] of Object.entries(collected) as [string, readonly SlotEntry<never>[]][]) {
    const orders = entries.map((e) => e.order);
    if (new Set(orders).size !== orders.length) throw new Error(`Slot ${name}: order doppelt (${orders.join(', ')})`);
  }
  return collected;
}

export const ItemSlotsContext = createContext<CollectedSlots>(noSlots);

/** Gesammelte Slots, bereitgestellt von `routes/root.tsx` (in Tests direkt über `ItemSlotsContext`). */
export function useItemSlots(): CollectedSlots {
  return useContext(ItemSlotsContext);
}
