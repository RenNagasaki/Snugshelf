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

export const discoverKeys = {
  all: ['discover'] as const,
  list: (provider: string, list: string) => ['discover', 'list', provider, list] as const,
  wishes: () => ['discover', 'wishes'] as const,
  details: (kind: DiscoverKind, catalogueId: string) => ['discover', 'details', kind, catalogueId] as const,
};

/** `GET /discover?provider=&list=` page by page (D169 (6)), for the pages and their loaders (D128). */
export function discoverListQuery(api: ApiClient, provider: string, list: string) {
  return infiniteQueryOptions({
    queryKey: discoverKeys.list(provider, list),
    initialPageParam: 1,
    queryFn: async ({ pageParam }) =>
      unwrap(await api.GET('/api/v1/discover', { params: { query: { provider, list, page: pageParam } } })),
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

export { parseListSearch as parseLibraryBrowseSearch } from './catalogueLists';
