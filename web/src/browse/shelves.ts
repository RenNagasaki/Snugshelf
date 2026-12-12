import { useCallback, useMemo, useState } from 'react';
import type { HomeView } from '../ui/items';
import { browserStorage } from '../ui/storage';
import { continueWatchingKey, featuredKey, recentlyAddedKey } from './home';

/** Blocks of the home page without a hub of their own (D155): switched like the hub sections. */
export const recommendationsKey = 'recommendations';
export const surpriseKey = 'surprise';

type Hub = HomeView['hubs'][number];

/**
 * Fächer der Startseite (D129): je Hub-Art eins, in der Reihenfolge der Startseite. Jede Person schaltet sie für sich,
 * gemerkt im Browser (`localStorage`), nicht auf dem Server. Hubs, die hier fehlen, stehen immer da.
 */
export const shelfKeys = [featuredKey, continueWatchingKey, recommendationsKey, recentlyAddedKey, surpriseKey, 'next-up', 'watchlist', 'soon-deleted'] as const;
export type ShelfKey = (typeof shelfKeys)[number];
export type ShelfChoice = Readonly<Partial<Record<ShelfKey, boolean>>>;

const storagePrefix = 'snugshelf-shelves-';

export function isShelfOn(choice: ShelfChoice, key: string): boolean {
  return (choice as Readonly<Record<string, boolean | undefined>>)[key] !== false;
}

/** Nur die Hubs eingeschalteter Fächer. */
export function shelfHubs(hubs: readonly Hub[], choice: ShelfChoice): Hub[] {
  return hubs.filter((h) => isShelfOn(choice, h.key));
}

/** Gemerkte Wahl der Person; fremde Schlüssel und Werte fallen weg, unlesbar = alles an. */
export function readShelves(userId: string, storage: Pick<Storage, 'getItem'> | null = browserStorage()): ShelfChoice {
  try {
    const raw = storage?.getItem(storagePrefix + userId) ?? null;
    if (raw === null) return {};
    const value: unknown = JSON.parse(raw);
    if (typeof value !== 'object' || value === null) return {};
    const entries = Object.entries(value).filter(([key, on]) => (shelfKeys as readonly string[]).includes(key) && typeof on === 'boolean');
    return Object.fromEntries(entries);
  } catch {
    return {};
  }
}

export function writeShelves(userId: string, choice: ShelfChoice, storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(storagePrefix + userId, JSON.stringify(choice));
  } catch {
    // Privater Modus oder voller Speicher: die Wahl gilt dann nur bis zum Neuladen.
  }
}

/** Wahl der angemeldeten Person (ohne `userId` noch nicht geladen: alles an, nichts gespeichert). */
export function useShelves(userId: string | undefined) {
  const [saved, setSaved] = useState<{ readonly userId: string; readonly choice: ShelfChoice } | null>(null);
  const choice = useMemo(
    () => (userId === undefined ? {} : saved?.userId === userId ? saved.choice : readShelves(userId)),
    [userId, saved],
  );
  const set = useCallback(
    (key: ShelfKey, on: boolean) => {
      if (userId === undefined) return;
      const next = { ...readShelves(userId), [key]: on };
      writeShelves(userId, next);
      setSaved({ userId, choice: next });
    },
    [userId],
  );
  return { choice, set };
}
