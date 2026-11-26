import { ticksPerSecond } from '../ui/format';
import type { HomeView, ItemCard } from '../ui/items';

type Hub = HomeView['hubs'][number];

export const recentlyAddedKey = 'recently-added';
export const continueWatchingKey = 'continue-watching';

/** Filter von „Frisch eingeräumt“: Filme, Serien (samt Staffeln und Episoden) oder alles. */
export type FreshFilter = 'all' | 'movies' | 'shows';

const isShowKind = (card: ItemCard) => card.kind === 'show' || card.kind === 'season' || card.kind === 'episode';

/** Alle Karten der Hubs „Zuletzt hinzugefügt“ über alle Bibliotheken, jedes Item einmal, in der Reihenfolge des Servers. */
export function freshCards(hubs: readonly Hub[]): ItemCard[] {
  const seen = new Set<string>();
  const cards: ItemCard[] = [];
  for (const hub of hubs.filter((h) => h.key === recentlyAddedKey))
    for (const card of hub.items)
      if (!seen.has(card.id)) {
        seen.add(card.id);
        cards.push(card);
      }
  return cards;
}

/** Der Filter lohnt erst, wenn Filme und Serien vorkommen; sonst keiner. */
export function freshFilters(cards: readonly ItemCard[]): readonly FreshFilter[] {
  const movies = cards.some((c) => c.kind === 'movie');
  const shows = cards.some(isShowKind);
  return movies && shows ? ['all', 'movies', 'shows'] : [];
}

export function filterFresh(cards: readonly ItemCard[], filter: FreshFilter): ItemCard[] {
  if (filter === 'movies') return cards.filter((c) => c.kind === 'movie');
  if (filter === 'shows') return cards.filter(isShowKind);
  return [...cards];
}

/** Bühne: das neueste Film- oder Serien-Item, sonst nichts (Staffeln und Episoden taugen nicht als Empfehlung). */
export function pickStageCard(hubs: readonly Hub[]): ItemCard | null {
  return freshCards(hubs).find((c) => c.kind === 'movie' || c.kind === 'show') ?? null;
}

export function continueCards(hubs: readonly Hub[]): ItemCard[] {
  return hubs.find((h) => h.key === continueWatchingKey)?.items ?? [];
}

/** Hubs, die keinen eigenen Block haben, bleiben Reihen. */
export function otherHubs(hubs: readonly Hub[]): Hub[] {
  return hubs.filter((h) => h.key !== recentlyAddedKey && h.key !== continueWatchingKey);
}

/** Verbleibende ganze Minuten (aufgerundet, mindestens 1), ohne Laufzeit oder am Ende `null`. */
export function remainingMinutes(positionTicks: number | string, runtimeSeconds: number | string | null | undefined): number | null {
  const runtime = runtimeSeconds == null ? 0 : Number(runtimeSeconds);
  if (!(runtime > 0)) return null;
  const left = runtime - Number(positionTicks) / ticksPerSecond;
  if (!(left > 0)) return null;
  return Math.max(1, Math.ceil(left / 60));
}
