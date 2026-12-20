import type { HomeView } from '../ui/items';

type Hub = HomeView['hubs'][number];

export const nextUpKey = 'next-up';
export const soonDeletedKey = 'soon-deleted';
export const unwatchedKey = 'unwatched';

/**
 * Rows of the library Start tab below Griffbereit and Frisch eingeraeumt (D155), in this order: Naechste Folge (series
 * library types only), Bald geloescht, Ungesehen. Empty hubs and every other hub (the watchlist is not part of a library) drop.
 */
export function libraryRows(hubs: readonly Hub[], series: boolean): Hub[] {
  const keys = series ? [nextUpKey, soonDeletedKey, unwatchedKey] : [soonDeletedKey, unwatchedKey];
  return keys.flatMap((key) => hubs.filter((h) => h.key === key && h.items.length > 0));
}
