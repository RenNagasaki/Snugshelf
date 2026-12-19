import { keepPreviousData, queryOptions, useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import type { GridSearch } from '../browse/gridState';
import { itemKeys } from '../ui/items';

export type CollectionView = components['schemas']['CollectionView'];
export type CollectionPage = components['schemas']['CollectionPage'];
export type SmartCollectionFilter = components['schemas']['SmartCollectionFilter'];
export type PersonHit = components['schemas']['PersonHit'];

/** Query keys of collections (D155 (k)), all under `collections`. */
export const collectionKeys = {
  all: ['collections'] as const,
  library: (libraryId: string, itemId?: string) => ['collections', 'library', libraryId, itemId ?? 'all'] as const,
  detail: (id: string) => ['collections', 'detail', id] as const,
  people: (libraryId: string, query: object) => ['collections', 'people', libraryId, query] as const,
};

export const collectionPageSize = 100;

export function libraryCollectionsQuery(api: ApiClient, libraryId: string, itemId?: string) {
  return queryOptions({
    queryKey: collectionKeys.library(libraryId, itemId),
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/libraries/{id}/collections', { params: { path: { id: libraryId }, query: itemId === undefined ? {} : { itemId } } })),
  });
}

/** Collections of a library; with `itemId` manual ones report whether they hold that title. */
export function useLibraryCollections(libraryId: string | undefined, itemId?: string, enabled = true) {
  const { api } = useServices();
  return useQuery({ ...libraryCollectionsQuery(api, libraryId ?? '', itemId), enabled: enabled && libraryId !== undefined });
}

/** One collection with its titles, page by page in the collection's order. */
export function useCollection(id: string) {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: collectionKeys.detail(id),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(
        await api.GET('/api/v1/collections/{id}', {
          params: { path: { id }, query: { limit: collectionPageSize, ...(pageParam === null ? {} : { cursor: pageParam }) } },
        }),
      ),
    getNextPageParam: (last) => last.nextCursor ?? null,
  });
}

/** People of a library for the person filter: a search text (2 characters or more) or the ids of chosen chips. */
export function useLibraryPeople(libraryId: string, input: { readonly query?: string; readonly ids?: readonly string[]; readonly role?: string }) {
  const { api } = useServices();
  const query = (input.query ?? '').trim();
  const ids = input.ids ?? [];
  const params = ids.length > 0 ? { ids: [...ids] } : { query, ...(input.role === undefined ? {} : { role: input.role }) };
  return useQuery({
    queryKey: collectionKeys.people(libraryId, params),
    enabled: ids.length > 0 || query.length >= 2,
    placeholderData: keepPreviousData,
    queryFn: async () => unwrap(await api.GET('/api/v1/libraries/{id}/people', { params: { path: { id: libraryId }, query: params } })),
  });
}

/** Moves one id by `delta` places; at the edges or for an unknown id the order stays. */
export function moveId(ids: readonly string[], id: string, delta: number): string[] {
  const next = [...ids];
  const from = next.indexOf(id);
  const to = from + delta;
  if (from < 0 || to < 0 || to >= next.length) return next;
  next.splice(from, 1);
  next.splice(to, 0, id);
  return next;
}

/**
 * The grid filters a smart collection can keep (genre, years, resolution, people with role); `null` without any. The
 * watched filter and the sorting depend on the viewer and stay out (`SmartCollectionFilter` on the server).
 */
export function smartFilterOf(search: GridSearch): SmartCollectionFilter | null {
  const people = search.personId ?? [];
  const filter: SmartCollectionFilter = {
    ...(search.genre === undefined ? {} : { genre: search.genre }),
    ...(search.yearFrom === undefined ? {} : { yearFrom: search.yearFrom }),
    ...(search.yearTo === undefined ? {} : { yearTo: search.yearTo }),
    ...(search.resolution === undefined ? {} : { resolution: search.resolution }),
    ...(people.length === 0 ? {} : { personIds: [...people], ...(search.role === undefined ? {} : { role: search.role }) }),
  };
  return Object.keys(filter).length === 0 ? null : filter;
}

/** Writing calls; each refreshes the collection lists, the changed collection and the grid facets. */
export function useCollectionActions() {
  const { api } = useServices();
  const client = useQueryClient();
  const refresh = async (id?: string) => {
    await Promise.all([
      client.invalidateQueries({ queryKey: collectionKeys.all }),
      client.invalidateQueries({ queryKey: itemKeys.all }),
      ...(id === undefined ? [] : [client.invalidateQueries({ queryKey: collectionKeys.detail(id) })]),
    ]);
  };
  return {
    create: useMutation({
      mutationFn: async (body: components['schemas']['CollectionCreate']) => {
        const view = unwrap(await api.POST('/api/v1/collections', { body }));
        await refresh();
        return view;
      },
    }),
    rename: useMutation({
      mutationFn: async (input: { id: string; name: string }) => {
        const view = unwrap(await api.PATCH('/api/v1/collections/{id}', { params: { path: { id: input.id } }, body: { name: input.name } }));
        await refresh(input.id);
        return view;
      },
    }),
    change: useMutation({
      mutationFn: async (input: { id: string; add?: string[]; remove?: string[]; order?: string[] }) => {
        const view = unwrap(
          await api.PUT('/api/v1/collections/{id}/items', {
            params: { path: { id: input.id } },
            body: { add: input.add ?? null, remove: input.remove ?? null, order: input.order ?? null },
          }),
        );
        await refresh(input.id);
        return view;
      },
    }),
    destroy: useMutation({
      mutationFn: async (id: string) => {
        unwrap(await api.DELETE('/api/v1/collections/{id}', { params: { path: { id } } }));
        client.removeQueries({ queryKey: collectionKeys.detail(id) });
        await refresh();
      },
    }),
  };
}
