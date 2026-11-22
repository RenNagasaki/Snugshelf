import type { components } from '../api/schema.gen';

/**
 * Zustand der Rasterseite in der URL (Suchparameter von `/library/$id`, Plan `m2-browse`): Filter, Sortierung und der
 * Sprung der A–Z-Leiste. Die Zurück-Taste stellt so jeden Zustand wieder her. Werte, die die API nicht kennt, fallen weg.
 */
export type ItemFacets = components['schemas']['ItemFacets'];

export const gridSorts = ['title', 'addedAt', 'year', 'rating', 'userRating', 'releaseDate'] as const;
export type GridSort = (typeof gridSorts)[number];

export const resolutions = ['sd', 'hd', 'uhd'] as const;
export type Resolution = (typeof resolutions)[number];

/** Buchstaben der A–Z-Leiste, `#` für Ziffern und Sonstiges (wie `ItemQueries.OtherLetter`). */
export const otherLetter = '#';
export const letters: readonly string[] = [otherLetter, ...Array.from({ length: 26 }, (_, i) => String.fromCharCode(65 + i))];

/** Seitengröße beim Nachladen. */
export const pageSize = 100;

export interface GridSearch {
  readonly genre?: string;
  readonly yearFrom?: number;
  readonly yearTo?: number;
  readonly watched?: boolean;
  readonly resolution?: Resolution;
  /** Fehlt = `title`. */
  readonly sort?: GridSort;
  readonly desc?: boolean;
  /** Buchstabe der A–Z-Leiste, nur mit Sortierung `title`. */
  readonly startAt?: string;
}

const isOneOf = <T extends string>(list: readonly T[], value: unknown): value is T => typeof value === 'string' && (list as readonly string[]).includes(value);

function year(value: unknown): number | undefined {
  const n = typeof value === 'string' && value.trim() !== '' ? Number(value) : value;
  return typeof n === 'number' && Number.isInteger(n) && n >= 1800 && n <= 3000 ? n : undefined;
}

function flag(value: unknown): boolean | undefined {
  if (value === true || value === 'true') return true;
  if (value === false || value === 'false') return false;
  return undefined;
}

/** Ohne `undefined`-Felder, damit URL und Query-Schlüssel gleich bleiben. */
function compact(search: { readonly [K in keyof GridSearch]?: GridSearch[K] | undefined }): GridSearch {
  return Object.fromEntries(Object.entries(search).filter(([, v]) => v !== undefined));
}

/** `validateSearch` der Route: nur bekannte Werte, Standards (`title`, aufsteigend) fallen weg. */
export function parseGridSearch(raw: Record<string, unknown>): GridSearch {
  const sort = isOneOf(gridSorts, raw.sort) && raw.sort !== 'title' ? raw.sort : undefined;
  const startAt = typeof raw.startAt === 'string' ? raw.startAt.toUpperCase() : undefined;
  return compact({
    genre: typeof raw.genre === 'string' && raw.genre.trim() !== '' ? raw.genre : undefined,
    yearFrom: year(raw.yearFrom),
    yearTo: year(raw.yearTo),
    watched: flag(raw.watched),
    resolution: isOneOf(resolutions, raw.resolution) ? raw.resolution : undefined,
    sort,
    desc: flag(raw.desc) === true ? true : undefined,
    startAt: sort === undefined && startAt !== undefined && letters.includes(startAt) ? startAt : undefined,
  });
}

/** Neuer Zustand nach einer Änderung von Filter oder Sortierung. Ein Wechsel weg von `title` verwirft den Sprung. */
export function updateGridSearch(search: GridSearch, patch: { readonly [K in keyof GridSearch]?: GridSearch[K] | undefined }): GridSearch {
  const next = { ...search, ...patch };
  return parseGridSearch(next);
}

/** Sprung der A–Z-Leiste: Sortierung `title`, Richtung und Filter bleiben. */
export function jumpTo(search: GridSearch, letter: string): GridSearch {
  return updateGridSearch(search, { sort: undefined, startAt: letter });
}

/** Parameter für `GET /items/facets`: dieselben Filter ohne Sortierung, Richtung und Sprung. */
export function facetQuery(search: GridSearch): GridSearch {
  return compact({ ...search, sort: undefined, desc: undefined, startAt: undefined });
}

/** Art der obersten Ebene je Bibliothekstyp (`LibraryTypeNames`, die API hat keine Liste dazu). */
export function topKind(libraryType: string): 'movie' | 'show' | undefined {
  if (libraryType === 'movies') return 'movie';
  if (libraryType === 'shows') return 'show';
  return undefined;
}

/** Anzahl je Buchstabe aus den Facetten, fehlende = 0. */
export function letterCounts(facets: ItemFacets | undefined): ReadonlyMap<string, number> {
  return new Map((facets?.letters ?? []).map((f) => [f.value, Number(f.count)]));
}

/** Bei Serien gibt es keine Versionen: der Auflösungsfilter blendet sie aus und erscheint dort nicht. */
export function showsResolutionFilter(kind: 'movie' | 'show' | undefined): boolean {
  return kind !== 'show';
}
