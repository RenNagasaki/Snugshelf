import { ticksPerSecond } from '../ui/format';
import type { HomeView, ItemCard } from '../ui/items';
import { browserStorage } from '../ui/storage';

type Hub = HomeView['hubs'][number];

export const recentlyAddedKey = 'recently-added';
export const continueWatchingKey = 'continue-watching';
export const featuredKey = 'featured';

/** Hubs „Zuletzt hinzugefügt“, einer je Bibliothek, in der Reihenfolge des Servers (D121). */
export function freshHubs(hubs: readonly Hub[]): Hub[] {
  return hubs.filter((h) => h.key === recentlyAddedKey && h.items.length > 0);
}

/** Hubs whose library the page can name; a library-scoped row without its name would repeat the section title. */
export function namedHubs(hubs: readonly Hub[], libraries: ReadonlyMap<string, string>): Hub[] {
  return hubs.filter((h) => h.libraryId === null || libraries.has(h.libraryId));
}

/** Karussell „Neu auf deinem Regal“: die Karten des Hubs `featured` (D121). */
export function featuredCards(hubs: readonly Hub[]): ItemCard[] {
  return hubs.find((h) => h.key === featuredKey)?.items ?? [];
}

export type CarouselMode = 'newest' | 'random';

/** How the server picked the carousel (D152, `mode` of the hub `featured`); a server without it picks the newest. */
export function featuredMode(hubs: readonly Hub[]): CarouselMode {
  return hubs.find((h) => h.key === featuredKey)?.mode === 'random' ? 'random' : 'newest';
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

/** Form der Startseite beim letzten Laden: das Skelett reserviert danach die optionalen Blöcke (D128 Stufe 3). */
export interface HomeShape {
  readonly carousel: boolean;
  readonly continue: boolean;
  readonly fresh: number;
  readonly rows: number;
}

const shapeKey = 'snugshelf-home-shape';
const maxRememberedRows = 12;

export function homeShape(hubs: readonly Hub[], homeHero: boolean): HomeShape {
  return {
    carousel: homeHero && featuredCards(hubs).length > 0,
    continue: continueCards(hubs).length > 0,
    fresh: freshHubs(hubs).length,
    rows: otherHubs(hubs).length,
  };
}

const count = (value: unknown) => (typeof value === 'number' && Number.isInteger(value) && value >= 0 ? Math.min(value, maxRememberedRows) : 0);

/** Zuletzt gemerkte Form, ohne (oder unlesbar) die Annahme „Karussell laut Erscheinungsbild, eine Reihe Neues“. */
export function readHomeShape(homeHero: boolean, storage: Pick<Storage, 'getItem'> | null = browserStorage()): HomeShape {
  try {
    const raw = storage?.getItem(shapeKey) ?? null;
    if (raw !== null) {
      const value = JSON.parse(raw) as Partial<Record<keyof HomeShape, unknown>>;
      return { carousel: homeHero && value.carousel === true, continue: value.continue === true, fresh: count(value.fresh), rows: count(value.rows) };
    }
  } catch {
    // unlesbar: Annahme unten
  }
  return { carousel: homeHero, continue: false, fresh: 1, rows: 0 };
}

export function rememberHomeShape(shape: HomeShape, storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(shapeKey, JSON.stringify(shape));
  } catch {
    // Privater Modus oder voller Speicher: dann mit der Annahme.
  }
}
