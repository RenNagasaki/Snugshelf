import { infiniteQueryOptions, queryOptions, type QueryClient } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import { itemKeys } from '../ui/items';
import i18n from 'i18next';
import { libraryQuery, librariesQuery, libraryTypesQuery } from '../ui/libraries';
import { meQuery } from '../ui/me';
import { facetQuery, pageSize, topKind, type GridSearch } from './gridState';
import { homeSeed } from './homeSeed';

/**
 * Abfragen der Startseite und des Rasters für Hook und Loader (D128), Schlüssel aus `itemKeys`. The home seed (D152)
 * stays out of the key, so the item events still invalidate it.
 */
export function homeQuery(api: ApiClient) {
  return queryOptions({
    queryKey: itemKeys.home(),
    queryFn: async () => unwrap(await api.GET('/api/v1/home', { params: { query: { seed: homeSeed() } } })),
  });
}

/**
 * `GET /home?libraryId=` for the library Start tab (D155). The key sits below `itemKeys.home()`, so the item events that
 * invalidate the home page reach it too; the seed is the same per document as on the home page.
 */
export function libraryHomeQuery(api: ApiClient, libraryId: string) {
  return queryOptions({
    queryKey: [...itemKeys.home(), 'library', libraryId] as const,
    queryFn: async () => unwrap(await api.GET('/api/v1/home', { params: { query: { seed: homeSeed(), libraryId } } })),
  });
}

type GridKind = ReturnType<typeof topKind> | undefined;

function kindParam(kind: GridKind) {
  return kind === undefined ? {} : { kind };
}

export function gridFacetsQuery(api: ApiClient, libraryId: string, search: GridSearch, kind: GridKind) {
  const filters = { ...kindParam(kind), ...facetQuery(search) };
  return queryOptions({
    queryKey: itemKeys.facets(libraryId, filters),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/facets', { params: { query: { libraryId, ...filters } } })),
  });
}

export function gridItemsQuery(api: ApiClient, libraryId: string, search: GridSearch, kind: GridKind) {
  const query = { ...kindParam(kind), ...search };
  return infiniteQueryOptions({
    queryKey: itemKeys.list(libraryId, query),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(
        await api.GET('/api/v1/items', {
          params: { query: { libraryId, limit: pageSize, ...query, ...(pageParam === null ? {} : { cursor: pageParam }) } },
        }),
      ),
    getNextPageParam: (last) => last.nextCursor ?? null,
  });
}

/** Loader `/`: Begrüßung, Bibliotheken und Hubs. */
export async function preloadHome(client: QueryClient, api: ApiClient): Promise<void> {
  await Promise.all([
    client.query({ ...homeQuery(api), staleTime: 'static' }),
    client.query({ ...meQuery(api), staleTime: 'static' }),
    client.query({ ...librariesQuery(api), staleTime: 'static' }),
    client.query(libraryTypesQuery(api, i18n.language)).catch(() => []),
  ]);
}

/** Loader `/library/$id`: Bibliothek (bestimmt die Art), dann die erste Seite und die Facetten. */
export async function preloadGrid(client: QueryClient, api: ApiClient, libraryId: string, search: GridSearch): Promise<void> {
  const [library, types] = await Promise.all([
    client.query({ ...libraryQuery(api, libraryId), staleTime: 'static' }),
    client.query(libraryTypesQuery(api, i18n.language)).catch(() => []),
  ]);
  const kind = topKind(types.find((t) => t.name === library.type));
  await Promise.all([
    client.infiniteQuery({ ...gridItemsQuery(api, libraryId, search, kind), staleTime: 'static' }),
    client.query({ ...gridFacetsQuery(api, libraryId, search, kind), staleTime: 'static' }),
  ]);
}

/** Loader of the library Start tab `/library/$id`: the library (name and tabs) and its hubs. */
export async function preloadLibraryHome(client: QueryClient, api: ApiClient, libraryId: string): Promise<void> {
  await Promise.all([
    client.query({ ...libraryQuery(api, libraryId), staleTime: 'static' }),
    client.query({ ...libraryHomeQuery(api, libraryId), staleTime: 'static' }),
  ]);
}
