import type { components } from '../api/schema.gen';
import type { ItemDetail } from '../ui/items';

/** Body von `PATCH /items/{id}`: `null` = unverändert, gesetzte Felder werden fest (`lockedFields`). */
export type ItemPatch = components['schemas']['ItemPatch'];

/** Felder des Editors, Namen wie `LockedFields` im Server (ohne `externalIds`, die setzt der Fix-Match, D63). */
export const textFields = ['title', 'sortTitle', 'originalTitle', 'contentRating'] as const;
export const lockableFields = [...textFields, 'year', 'releaseDate', 'rating', 'summary', 'genres', 'tags'] as const;
export type LockableField = (typeof lockableFields)[number];

/** Eingaben als Text, so wie die Felder sie halten. Listen geordnet wie der Server sie liefert. */
export interface Draft {
  readonly title: string;
  readonly sortTitle: string;
  readonly originalTitle: string;
  readonly year: string;
  readonly releaseDate: string;
  readonly summary: string;
  readonly rating: string;
  readonly contentRating: string;
  readonly genres: readonly string[];
  readonly tags: readonly string[];
  readonly episodeOrdering: string;
}

const text = (value: string | number | null | undefined) => (value === null || value === undefined ? '' : String(value));

export function draftFromItem(item: ItemDetail): Draft {
  return {
    title: item.title,
    sortTitle: item.sortTitle,
    originalTitle: text(item.originalTitle),
    year: text(item.year),
    releaseDate: text(item.releaseDate),
    summary: text(item.summary),
    rating: text(item.rating),
    contentRating: text(item.contentRating),
    genres: listOf(item.genres),
    tags: listOf(item.tags),
    episodeOrdering: text(item.episodeOrdering),
  };
}

function listOf(value: readonly string[] | null | undefined): readonly string[] {
  return value ?? [];
}

/** Fügt einen Eintrag hinzu (getrimmt, ohne Doppel, Groß/Klein egal). Leer oder doppelt: unverändert. */
export function addTerm(list: readonly string[], value: string): readonly string[] {
  const term = value.trim();
  if (term.length === 0 || list.some((x) => x.toLowerCase() === term.toLowerCase())) return list;
  return [...list, term];
}

/**
 * Nach „neu laden“ (409): unberührte Felder (gleich dem alten Stand) übernehmen den frischen Wert, eigene Eingaben
 * bleiben. Sonst schriebe das nächste Speichern den alten Stand über die Änderung des anderen Clients.
 */
export function rebaseDraft(oldBase: ItemDetail, fresh: ItemDetail, draft: Draft): Draft {
  const before = draftFromItem(oldBase);
  const after = draftFromItem(fresh);
  const pick = <K extends keyof Draft>(key: K): Draft[K] => (same(draft[key], before[key]) ? after[key] : draft[key]);
  return {
    title: pick('title'),
    sortTitle: pick('sortTitle'),
    originalTitle: pick('originalTitle'),
    year: pick('year'),
    releaseDate: pick('releaseDate'),
    summary: pick('summary'),
    rating: pick('rating'),
    contentRating: pick('contentRating'),
    genres: pick('genres'),
    tags: pick('tags'),
    episodeOrdering: pick('episodeOrdering'),
  };
}

const same = (a: string | readonly string[], b: string | readonly string[]) =>
  typeof a === 'string' || typeof b === 'string' ? a === b : sameList(a, b);

const sameList = (a: readonly string[], b: readonly string[]) => {
  const sort = (l: readonly string[]) => [...l].sort().join('\u0000');
  return sort(a) === sort(b);
};

export const minYear = 1800;
export const maxYear = 2200;

/** Feld, das sich nicht leeren lässt (`null` heißt im Patch „unverändert“), oder ein Wert außerhalb der Grenzen. */
export type DraftError = { readonly field: LockableField; readonly reason: 'required' | 'range' };

/**
 * Patch aus den geänderten Feldern gegenüber `base` (dem zuletzt geladenen Stand): nur die werden gesendet und damit
 * fest (M1-Verhalten). `unlock` gibt Felder frei, `version` sichert gegen zwischenzeitliche Änderungen (409).
 */
export function patchFromDraft(base: ItemDetail, draft: Draft, unlock: ReadonlySet<LockableField>): { patch: ItemPatch; errors: DraftError[] } {
  const before = draftFromItem(base);
  const errors: DraftError[] = [];
  const changed = (key: keyof Draft) => draft[key] !== before[key];
  const trimmedChanged = (key: (typeof textFields)[number]) => draft[key].trim() !== before[key].trim();

  const required = (key: 'title' | 'sortTitle') => {
    if (!trimmedChanged(key)) return null;
    if (draft[key].trim().length === 0) {
      errors.push({ field: key, reason: 'required' });
      return null;
    }
    return draft[key].trim();
  };
  const optionalText = (key: 'originalTitle' | 'contentRating') => (trimmedChanged(key) ? draft[key].trim() : null);
  const integer = (key: 'year' | 'rating', min: number, max: number) => {
    if (draft[key].trim() === before[key]) return null;
    if (draft[key].trim().length === 0) {
      errors.push({ field: key, reason: 'required' });
      return null;
    }
    const value = Number(draft[key]);
    if (!Number.isInteger(value) || value < min || value > max) {
      errors.push({ field: key, reason: 'range' });
      return null;
    }
    return value;
  };
  let releaseDate: string | null = null;
  if (changed('releaseDate')) {
    if (draft.releaseDate.length === 0) errors.push({ field: 'releaseDate', reason: 'required' });
    else releaseDate = draft.releaseDate;
  }

  const patch: ItemPatch = {
    title: required('title'),
    sortTitle: required('sortTitle'),
    originalTitle: optionalText('originalTitle'),
    year: integer('year', minYear, maxYear),
    releaseDate,
    summary: changed('summary') ? draft.summary : null,
    rating: integer('rating', 0, 100),
    contentRating: optionalText('contentRating'),
    genres: sameList(draft.genres, before.genres) ? null : [...draft.genres],
    tags: sameList(draft.tags, before.tags) ? null : [...draft.tags],
    episodeOrdering: base.kind === 'show' && changed('episodeOrdering') ? draft.episodeOrdering : null,
    unlock: unlock.size > 0 ? [...unlock] : null,
    version: base.version,
  };
  return { patch, errors };
}

/** Ob der Patch etwas ändert (sonst schließt Speichern nur den Dialog). */
export function isEmptyPatch(patch: ItemPatch): boolean {
  return Object.entries(patch).every(([key, value]) => key === 'version' || value === null);
}

export function lockedSet(item: ItemDetail): ReadonlySet<string> {
  return new Set(item.lockedFields ?? []);
}
