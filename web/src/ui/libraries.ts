import { queryOptions, useQuery } from '@tanstack/react-query';
import { useMemo } from 'react';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';

export type LibraryView = components['schemas']['LibraryView'];
export type LibraryInput = components['schemas']['LibraryInput'];

/** Alle Bibliotheken (Admins sehen auch die im Löschen, mit `deletingAt`/`deleteJobId`). */
export function librariesQuery(api: ApiClient) {
  return queryOptions({ queryKey: ['libraries'], queryFn: async () => unwrap(await api.GET('/api/v1/libraries')) });
}

/** Eine Bibliothek (`GET /libraries/{id}`), Kopf des Rasters. */
export function libraryQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: ['libraries', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/libraries/{id}', { params: { path: { id } } })),
  });
}

export function useLibraries() {
  const { api } = useServices();
  return useQuery(librariesQuery(api));
}

export type ArrLibraryCoverageView = components['schemas']['ArrLibraryCoverageView'];

/** Coverage per library id (`GET /integrations/arr/libraries`, D145). */
export type ArrCoverage = ReadonlyMap<string, ArrLibraryCoverageView>;

/** Below the key of the instance list: invalidating the instances also refreshes the coverage. */
export const arrCoverageKey = ['integrations', 'arr', 'libraries'] as const;

/** Coverage follows instance mappings and library folders, both changed elsewhere, so it is never fresh. */
export function arrCoverageQuery(api: ApiClient) {
  return queryOptions({
    queryKey: arrCoverageKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/integrations/arr/libraries')),
    staleTime: 0,
  });
}

/** `undefined` while loading or after an error: then nothing is known about *arr. */
export function useArrCoverage(): ArrCoverage | undefined {
  const { api } = useServices();
  const coverage = useQuery(arrCoverageQuery(api));
  return useMemo(() => (coverage.data === undefined ? undefined : new Map(coverage.data.map((c) => [c.libraryId, c]))), [coverage.data]);
}

export type ArrManaged = 'managed' | 'unmanaged' | 'unknown';

/**
 * Whether *arr manages a library for its kind: an instance of the kind covers it. Without a covering instance it is
 * `unknown` when an instance did not answer (`complete` false), when the coverage is missing or not loaded.
 */
export function arrManaged(libraryId: string, coverage: ArrCoverage | undefined): ArrManaged {
  const entry = coverage?.get(libraryId);
  if (entry === undefined) return 'unknown';
  if (entry.instanceIds.length > 0) return 'managed';
  return entry.complete ? 'unmanaged' : 'unknown';
}

/** Typen aus `LibraryTypeNames` (Core). Die API hat keine Liste dazu. */
export const libraryTypes = ['movies', 'shows', 'clips', 'youtube'] as const;

/**
 * Clips libraries hold filler for Live TV only, YouTube libraries (D155) hold no items: no browse, hubs, featured,
 * import, deletion rules or unmatched list.
 */
export function isBrowsableLibrary(library: Pick<LibraryView, 'type'>): boolean {
  return library.type !== 'clips' && library.type !== 'youtube';
}

/** Libraries with an own page in the sidebar: every type except clips (YouTube opens its channel feed). */
export function hasLibraryPage(library: Pick<LibraryView, 'type'>): boolean {
  return library.type !== 'clips';
}

/** Libraries without folders and items (D155): no folder field, no scan, refresh or previews. */
export function hasLibraryFolders(type: string): boolean {
  return type !== 'youtube';
}

export type LibraryHome =
  | { readonly to: '/youtube/$libraryId'; readonly params: { readonly libraryId: string } }
  | { readonly to: '/library/$id'; readonly params: { readonly id: string } };

/** Where a library opens: its YouTube feed or its library page. */
export function libraryHome(library: Pick<LibraryView, 'id' | 'type'>): LibraryHome {
  return library.type === 'youtube'
    ? { to: '/youtube/$libraryId', params: { libraryId: library.id } }
    : { to: '/library/$id', params: { id: library.id } };
}

/** Age stages of `AgeRatingStages.All` (Core). The API has no list for them. */
export const ageStages = ['0', '6', '12', '16', '18'] as const;

/** Standard von `POST /libraries` ohne `ratingCountry` (LibraryService). */
export const defaultRatingCountry = 'US';

/** Episodenordnungen ohne TVDB-Provider (D48, `EpisodeOrderings` im Metadaten-Modul). Die API hat keine Liste dazu. */
export const episodeOrderings = ['tmdb.aired', 'file'] as const;

/** Schlüssel in `Library.Settings` (PascalCase, DATA_MODEL, D48). */
const orderingKey = 'EpisodeOrdering';
const numberingKey = 'FileNumbering';
/** Sprache der Metadaten der Bibliothek (D120), leer = Sprache des Servers. */
const languageKey = 'Language';
/** Default age rating of a clips library (`ClipRules.DefaultAgeRatingKey`), absent = not rated. */
const defaultAgeRatingKey = 'DefaultAgeRating';

/** Formularstand einer Bibliothek. Leere Texte heißen „nicht gesetzt“. */
export interface LibraryDraft {
  readonly name: string;
  readonly type: string;
  /** Ein absoluter Pfad je Zeile. */
  readonly folders: string;
  readonly ratingCountry: string;
  readonly scanSchedule: string;
  readonly episodeOrdering: string;
  readonly fileNumbering: string;
  /** Leer = Sprache des Servers. */
  readonly language: string;
  /** Clips only: '' = not rated, otherwise one of `ageStages`. */
  readonly defaultAgeRating: string;
}

function settingText(settings: LibraryView['settings'] | undefined, key: string): string {
  const value = (settings as Record<string, unknown> | undefined)?.[key];
  return typeof value === 'string' ? value : '';
}

function settingNumber(settings: LibraryView['settings'] | undefined, key: string): string {
  const value = (settings as Record<string, unknown> | undefined)?.[key];
  return typeof value === 'number' ? String(value) : '';
}

export function draftFrom(library?: LibraryView): LibraryDraft {
  return {
    name: library?.name ?? '',
    type: library?.type ?? 'movies',
    folders: library?.folders.map((f) => f.path).join('\n') ?? '',
    ratingCountry: library?.ratingCountry ?? defaultRatingCountry,
    scanSchedule: library?.scanSchedule ?? '',
    episodeOrdering: settingText(library?.settings, orderingKey),
    fileNumbering: settingText(library?.settings, numberingKey),
    language: settingText(library?.settings, languageKey),
    defaultAgeRating: settingNumber(library?.settings, defaultAgeRatingKey),
  };
}

/** Ordner aus dem Textfeld: getrimmt, ohne Leerzeilen und Doppelte. */
export function parseFolders(text: string): string[] {
  return [...new Set(text.split(/\r?\n/).map((line) => line.trim()).filter((line) => line !== ''))];
}

/** Gleiche Einstellungen, unabhängig von der Reihenfolge der Schlüssel (oberste Ebene). */
function sameSettings(a: Record<string, unknown>, b: Record<string, unknown>): boolean {
  const sorted = (o: Record<string, unknown>) => JSON.stringify(Object.entries(o).sort(([x], [y]) => (x < y ? -1 : x > y ? 1 : 0)));
  return sorted(a) === sorted(b);
}

/**
 * Body für `POST`/`PUT /libraries`. `ratingCountry` nur, wenn der Admin es geändert hat (Plan `m1-web-admin`, Re-Review
 * M-1: ein gespeichertes Land ohne Tabelle bleibt so), sonst `null` (= bisheriger Wert bzw. Standard). `settings` nur bei
 * einer Änderung, auf Basis der vorhandenen Einstellungen (unbekannte Schlüssel bleiben erhalten).
 */
export function toLibraryInput(draft: LibraryDraft, original?: LibraryView): LibraryInput {
  const baseCountry = original?.ratingCountry ?? defaultRatingCountry;
  const country = draft.ratingCountry.trim().toUpperCase();
  const before = { ...((original?.settings ?? {}) as Record<string, unknown>) };
  const shows = draft.type === 'shows';
  const clips = draft.type === 'clips';
  const set = (value: string) => (shows && value.trim() !== '' ? value.trim() : undefined);
  const changes: Record<string, string | number | undefined> = {
    [orderingKey]: set(draft.episodeOrdering),
    [numberingKey]: set(draft.fileNumbering),
    [languageKey]: clips || !hasLibraryFolders(draft.type) || draft.language.trim() === '' ? undefined : draft.language.trim(),
    [defaultAgeRatingKey]: clips && draft.defaultAgeRating !== '' ? Number(draft.defaultAgeRating) : undefined,
  };
  const after = Object.fromEntries(
    [...Object.entries(before).filter(([key]) => !(key in changes)), ...Object.entries(changes)].filter(([, value]) => value !== undefined),
  );
  const folders = hasLibraryFolders(draft.type);
  return {
    name: draft.name.trim(),
    type: draft.type,
    folders: folders ? parseFolders(draft.folders) : [],
    ratingCountry: country !== '' && country !== baseCountry ? country : null,
    scanSchedule: !folders || draft.scanSchedule.trim() === '' ? null : draft.scanSchedule.trim(),
    // JsonObject erzeugt openapi-typescript als Record<string, never> (Schema ohne properties).
    settings: sameSettings(before, after) ? null : (after as NonNullable<LibraryInput['settings']>),
  };
}

export interface CountryOption {
  readonly code: string;
  /** false: das gespeicherte Land hat (noch) keine Tabelle der Altersfreigaben. */
  readonly supported: boolean;
}

/**
 * Auswahl für `RatingCountry` (D66 Punkt 10): Länder aus `GET /libraries/rating-countries`, nach Code sortiert. Fehlt
 * der aktuelle Wert in der Liste, steht er zusätzlich darin (markiert), damit ein Speichern ihn nicht still ersetzt.
 * Leere Liste → leeres Ergebnis, die Seite zeigt dann nur den aktuellen Wert.
 */
export function countryOptions(countries: readonly string[], current: string): CountryOption[] {
  if (countries.length === 0) return [];
  const options = [...new Set(countries)].map((code) => ({ code, supported: true }));
  if (current !== '' && !options.some((o) => o.code === current)) options.push({ code: current, supported: false });
  return options.sort((a, b) => (a.code < b.code ? -1 : a.code > b.code ? 1 : 0));
}

/** Anzeigename eines Ländercodes per `Intl.DisplayNames`, sonst der Code. */
export function countryName(code: string, locale: string): string {
  try {
    return new Intl.DisplayNames([locale], { type: 'region' }).of(code) ?? code;
  } catch {
    return code;
  }
}

/**
 * Neue Liste für `PUT /users/{id}/libraries` aus dem frisch gelesenen Stand (Re-Review N-12: zwei Admins sollen sich
 * nicht mit einem alten Stand überschreiben). Bibliotheken im Löschen fallen heraus, die API lehnt sie ab.
 */
export function toggleAccess(current: readonly string[], libraryId: string, granted: boolean, deleting: ReadonlySet<string>): string[] {
  const next = new Set(current.filter((id) => !deleting.has(id)));
  if (granted) next.add(libraryId);
  else next.delete(libraryId);
  return [...next].sort();
}
