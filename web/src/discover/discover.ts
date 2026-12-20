import { infiniteQueryOptions, queryOptions, useMutation, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { itemKeys } from '../ui/items';

export type DiscoverEntry = components['schemas']['DiscoverEntry'];
export type DiscoverKind = components['schemas']['DiscoverKind'];
export type DiscoverView = components['schemas']['DiscoverView'];
export type DiscoverDetails = components['schemas']['DiscoverDetailsView'];
export type DiscoverImage = components['schemas']['DiscoverImageView'];
export type DiscoverVideo = components['schemas']['DiscoverVideoView'];
export type DiscoverCredit = components['schemas']['DiscoverCreditView'];

export const discoverKinds = ['movie', 'show'] as const satisfies readonly DiscoverKind[];

export function isDiscoverKind(value: string): value is DiscoverKind {
  return discoverKinds.some((k) => k === value);
}

/** Werte von `GET /discover` (D127, `DiscoverCategory`/`DiscoverList` im Server). Die API hat keine Liste dazu. */
export const discoverCategories = ['movies', 'shows', 'anime'] as const;
export const discoverLists = ['trending', 'popular', 'nowPlaying', 'upcoming', 'topRated'] as const;
export const animeKinds = ['show', 'movie'] as const;

/** Lists only a library's Stoebern tab offers (D155): shows add on-the-air and airing-today, anime the current season. */
export const libraryOnlyLists = ['onTheAir', 'airingToday', 'currentSeason'] as const;

export type DiscoverCategory = (typeof discoverCategories)[number];
export type DiscoverList = (typeof discoverLists)[number] | (typeof libraryOnlyLists)[number];

/** Library types with a Stoebern tab; the other types have no Discover area. */
export type DiscoverLibraryType = 'movies' | 'shows';

/** The Discover area of a library type by its content kind (`LibraryTypeView.contentKind`); `null` has none. */
export function discoverLibraryType(contentKind: components['schemas']['ContentKind'] | undefined): DiscoverLibraryType | null {
  if (contentKind === 'movie') return 'movies';
  if (contentKind === 'series') return 'shows';
  return null;
}

/** Discover area of a library (D155): its kind, the anime switch picks the anime category. */
export function libraryDiscoverArea(type: DiscoverLibraryType, anime: boolean) {
  const kind: DiscoverKind = type === 'movies' ? 'movie' : 'show';
  const category: DiscoverCategory = anime ? 'anime' : type;
  const base: readonly DiscoverList[] =
    type === 'shows' ? ['trending', 'popular', 'topRated', 'onTheAir', 'airingToday', 'upcoming'] : ['trending', 'popular', 'topRated', 'nowPlaying', 'upcoming'];
  const lists: readonly DiscoverList[] = anime ? [...base, 'currentSeason'] : base;
  return { category, kind, lists };
}

export type DiscoverSearch = { category?: DiscoverCategory; list?: DiscoverList; kind?: DiscoverKind };

function pick<T extends string>(values: readonly T[], value: unknown): T | undefined {
  return values.find((v) => v === value);
}

/** `validateSearch` von `/discover`: nur bekannte Werte, Standards (Filme, Trends, Serien) fallen weg. */
export function parseDiscoverSearch(search: Record<string, unknown>): DiscoverSearch {
  const category = pick(discoverCategories, search.category);
  const list = pick<DiscoverList>(discoverLists, search.list);
  const kind = pick(animeKinds, search.kind);
  return {
    ...(category === undefined || category === 'movies' ? {} : { category }),
    ...(list === undefined || list === 'trending' ? {} : { list }),
    ...(kind === undefined || kind === 'show' || category !== 'anime' ? {} : { kind }),
  };
}

export type LibraryBrowseSearch = { list?: DiscoverList };

/**
 * `validateSearch` of `/library/$id/browse` (D155): only known lists, the default (trends) drops out. Whether the
 * library offers the list is decided by the tab, which falls back to trends.
 */
export function parseLibraryBrowseSearch(search: Record<string, unknown>): LibraryBrowseSearch {
  const list = pick<DiscoverList>([...discoverLists, ...libraryOnlyLists], search.list);
  return list === undefined || list === 'trending' ? {} : { list };
}

export const discoverKeys = {
  all: ['discover'] as const,
  list: (category: DiscoverCategory, list: DiscoverList, kind: DiscoverKind) => ['discover', 'list', category, list, kind] as const,
  wishes: () => ['discover', 'wishes'] as const,
  details: (kind: DiscoverKind, catalogueId: string) => ['discover', 'details', kind, catalogueId] as const,
};

/** Werte einer Discover-Ansicht aus den Suchparametern (Standard: Filme, Trends). */
export function discoverSelection(search: DiscoverSearch) {
  const category = search.category ?? 'movies';
  const list = search.list ?? 'trending';
  const kind: DiscoverKind = category === 'movies' ? 'movie' : category === 'shows' ? 'show' : (search.kind ?? 'show');
  return { category, list, kind };
}

/** `GET /discover` seitenweise, für Seite und Loader (D128). */
export function discoverListQuery(api: ApiClient, category: DiscoverCategory, list: DiscoverList, kind: DiscoverKind) {
  return infiniteQueryOptions({
    queryKey: discoverKeys.list(category, list, kind),
    initialPageParam: 1,
    queryFn: async ({ pageParam }) =>
      unwrap(await api.GET('/api/v1/discover', { params: { query: { category, list, kind, page: pageParam } } })),
    getNextPageParam: (last) => (Number(last.page) < Number(last.totalPages) ? Number(last.page) + 1 : undefined),
    retry: false,
  });
}

/** `GET /discover/{kind}/{catalogueId}/details` (D149), for the detail page and its loader (D128). */
export function discoverDetailsQuery(api: ApiClient, kind: DiscoverKind, catalogueId: string) {
  return queryOptions({
    queryKey: discoverKeys.details(kind, catalogueId),
    queryFn: async () => unwrap(await api.GET('/api/v1/discover/{kind}/{catalogueId}/details', { params: { path: { kind, catalogueId } } })),
    retry: false,
  });
}

/** The detail page as a Discover entry, for the watchlist toggle and the request button. */
export function entryOfDetails(details: DiscoverDetails): DiscoverEntry {
  return {
    kind: details.kind,
    catalogueId: details.catalogueId,
    title: details.title,
    year: details.year,
    overview: details.overview,
    posterUrl: details.posterUrl,
    rating: details.rating,
    itemId: details.itemId,
    watchlist: details.watchlist,
    availability: details.availability,
  };
}

/** Eigene Einträge ohne Item (`GET /discover/watchlist`). */
export function useWishes() {
  const { api } = useServices();
  return useQuery({
    queryKey: discoverKeys.wishes(),
    queryFn: async () => unwrap(await api.GET('/api/v1/discover/watchlist')),
  });
}

type Pages = { pages: DiscoverView[]; pageParams: unknown[] };

function same(entry: DiscoverEntry, target: DiscoverEntry): boolean {
  return entry.kind === target.kind && entry.catalogueId === target.catalogueId;
}

/** Vermuteter Stand sofort in allen geladenen Discover-Listen; die Merkliste ohne Item verliert einen entfernten Eintrag. */
export function applyWatchlist(queries: QueryClient, target: DiscoverEntry, on: boolean) {
  queries.setQueriesData<Pages>({ queryKey: ['discover', 'list'] }, (old) =>
    old === undefined
      ? old
      : { ...old, pages: old.pages.map((p) => ({ ...p, items: p.items.map((e) => (same(e, target) ? { ...e, watchlist: on } : e)) })) },
  );
  if (!on) queries.setQueryData<DiscoverEntry[]>(discoverKeys.wishes(), (old) => old?.filter((e) => !same(e, target)));
  queries.setQueryData<DiscoverDetails>(discoverKeys.details(target.kind, target.catalogueId), (old) => (old === undefined ? old : { ...old, watchlist: on }));
}

/**
 * Merken und Entfernen (D127): mit `itemId` über den Status des Items (wie überall sonst), sonst über `/discover/watchlist`.
 * Danach lädt jede Discover-Abfrage und die Merkliste neu, bei Fehlern kommt so auch der alte Stand zurück.
 */
export function useToggleWatchlist() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ entry, on }: { entry: DiscoverEntry; on: boolean }) => {
      if (entry.itemId !== null) {
        unwrap(await api.PUT('/api/v1/items/{id}/state', { params: { path: { id: entry.itemId } }, body: { watched: null, favorite: null, rating: null, clearRating: null, watchlist: on } }));
      } else if (on) {
        unwrap(await api.PUT('/api/v1/discover/watchlist', { body: { kind: entry.kind, catalogueId: entry.catalogueId } }));
      } else {
        unwrap(await api.DELETE('/api/v1/discover/watchlist/{kind}/{catalogueId}', { params: { path: { kind: entry.kind, catalogueId: entry.catalogueId } } }));
      }
    },
    onMutate: ({ entry, on }) => {
      applyWatchlist(queries, entry, on);
    },
    onSettled: async (_data, _error, { entry }) => {
      await queries.invalidateQueries({ queryKey: discoverKeys.all });
      if (entry.itemId !== null) await queries.invalidateQueries({ queryKey: itemKeys.all });
    },
  });
}
