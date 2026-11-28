import { ticksPerSecond } from '../ui/format';
import type { HomeView, ItemCard } from '../ui/items';

type Hub = HomeView['hubs'][number];

export const recentlyAddedKey = 'recently-added';
export const continueWatchingKey = 'continue-watching';
export const featuredKey = 'featured';

/** Hubs „Zuletzt hinzugefügt“, einer je Bibliothek, in der Reihenfolge des Servers (D121). */
export function freshHubs(hubs: readonly Hub[]): Hub[] {
  return hubs.filter((h) => h.key === recentlyAddedKey && h.items.length > 0);
}

/** Karussell „Neu auf deinem Regal“: die Karten des Hubs `featured` (D121). */
export function featuredCards(hubs: readonly Hub[]): ItemCard[] {
  return hubs.find((h) => h.key === featuredKey)?.items ?? [];
}

/** Nächster Platz im Karussell, rundherum. */
export function carouselStep(index: number, delta: number, count: number): number {
  if (count <= 0) return 0;
  return (((index + delta) % count) + count) % count;
}

export function continueCards(hubs: readonly Hub[]): ItemCard[] {
  return hubs.find((h) => h.key === continueWatchingKey)?.items ?? [];
}

/** Hubs, die keinen eigenen Block haben, bleiben Reihen. */
export function otherHubs(hubs: readonly Hub[]): Hub[] {
  return hubs.filter((h) => h.key !== recentlyAddedKey && h.key !== continueWatchingKey && h.key !== featuredKey);
}

/** Verbleibende ganze Minuten (aufgerundet, mindestens 1), ohne Laufzeit oder am Ende `null`. */
export function remainingMinutes(positionTicks: number | string, runtimeSeconds: number | string | null | undefined): number | null {
  const runtime = runtimeSeconds == null ? 0 : Number(runtimeSeconds);
  if (!(runtime > 0)) return null;
  const left = runtime - Number(positionTicks) / ticksPerSecond;
  if (!(left > 0)) return null;
  return Math.max(1, Math.ceil(left / 60));
}
