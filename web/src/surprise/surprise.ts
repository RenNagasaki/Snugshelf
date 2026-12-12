import { useCallback, useMemo, useState } from 'react';
import { browserStorage } from '../ui/storage';

/** Filters of "Überrasch mich" (D155) as the block keeps them; `undefined` = no limit. */
export interface SurpriseFilters {
  readonly libraryId?: string | undefined;
  readonly genre?: string | undefined;
  readonly maxRuntime?: number | undefined;
  readonly maxAgeRating?: number | undefined;
  readonly unwatched?: boolean | undefined;
  readonly minRating?: number | undefined;
}

export const runtimeOptions = [30, 45, 60, 90, 120, 150] as const;
export const ageRatingOptions = [0, 6, 12, 16, 18] as const;
export const ratingOptions = [5, 6, 7, 8, 9] as const;

const storagePrefix = 'snugshelf-surprise-';

/** Where the block stands: For you or the Start tab of one library; each remembers its own filters. */
export function surpriseContext(libraryId: string | undefined): string {
  return libraryId === undefined ? 'home' : `library:${libraryId}`;
}

function storageKey(userId: string, context: string): string {
  return `${storagePrefix}${userId}-${context}`;
}

function pick<T>(value: unknown, allowed: readonly T[]): T | undefined {
  return allowed.includes(value as T) ? (value as T) : undefined;
}

function text(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() !== '' ? value : undefined;
}

/** Remembered filters; unknown keys, values outside the options and unreadable entries fall away. */
export function readSurpriseFilters(userId: string, context: string, storage: Pick<Storage, 'getItem'> | null = browserStorage()): SurpriseFilters {
  try {
    const raw = storage?.getItem(storageKey(userId, context)) ?? null;
    if (raw === null) return {};
    const value: unknown = JSON.parse(raw);
    if (typeof value !== 'object' || value === null) return {};
    const v = value as Record<string, unknown>;
    return {
      libraryId: text(v.libraryId),
      genre: text(v.genre),
      maxRuntime: pick(v.maxRuntime, runtimeOptions),
      maxAgeRating: pick(v.maxAgeRating, ageRatingOptions),
      unwatched: v.unwatched === true ? true : undefined,
      minRating: pick(v.minRating, ratingOptions),
    };
  } catch {
    return {};
  }
}

export function writeSurpriseFilters(
  userId: string,
  context: string,
  filters: SurpriseFilters,
  storage: Pick<Storage, 'setItem'> | null = browserStorage(),
): void {
  try {
    storage?.setItem(storageKey(userId, context), JSON.stringify(filters));
  } catch {
    // Private mode or a full storage: the filters then hold until the next reload.
  }
}

export interface SurpriseQuery {
  libraryId?: string;
  genre?: string;
  maxRuntime?: number;
  maxAgeRating?: number;
  unwatched?: boolean;
  minRating?: number;
}

/**
 * Query of `GET /surprise`: a fixed library (Start tab) wins over the remembered choice; a remembered library that is no
 * longer selectable is dropped, so the block never asks for a shelf the person cannot pick.
 */
export function surpriseQuery(filters: SurpriseFilters, fixedLibraryId: string | undefined, selectable: readonly string[]): SurpriseQuery {
  const query: SurpriseQuery = {};
  const library = fixedLibraryId ?? (filters.libraryId !== undefined && selectable.includes(filters.libraryId) ? filters.libraryId : undefined);
  if (library !== undefined) query.libraryId = library;
  if (filters.genre !== undefined) query.genre = filters.genre;
  if (filters.maxRuntime !== undefined) query.maxRuntime = filters.maxRuntime;
  if (filters.maxAgeRating !== undefined) query.maxAgeRating = filters.maxAgeRating;
  if (filters.unwatched === true) query.unwatched = true;
  if (filters.minRating !== undefined) query.minRating = filters.minRating;
  return query;
}

/** Filters of the signed-in person in `context`; without `userId` (not loaded yet) changes hold only in memory. */
export function useSurpriseFilters(userId: string | undefined, context: string) {
  const [saved, setSaved] = useState<{ readonly slot: string; readonly filters: SurpriseFilters } | null>(null);
  const slot = userId === undefined ? `-${context}` : storageKey(userId, context);
  const filters = useMemo(
    () => (saved !== null && saved.slot === slot ? saved.filters : userId === undefined ? {} : readSurpriseFilters(userId, context)),
    [userId, context, slot, saved],
  );
  const set = useCallback(
    (change: Partial<SurpriseFilters>) => {
      const next = { ...filters, ...change };
      if (userId !== undefined) writeSurpriseFilters(userId, context, next);
      setSaved({ slot, filters: next });
    },
    [filters, userId, context, slot],
  );
  return { filters, set };
}
