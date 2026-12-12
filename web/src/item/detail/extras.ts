import { queryOptions, useQuery } from '@tanstack/react-query';
import type { ApiClient } from '../../api/client';
import { unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { useServices } from '../../app/context';
import { itemKeys, type ItemDetail } from '../../ui/items';

export type ItemExtras = components['schemas']['ItemExtrasView'];

export const itemExtrasKey = (id: string) => [...itemKeys.all, 'extras', id] as const;

/** `GET /items/{id}/extras` (D155 (11)): trailers, gallery and TMDB rating of a movie or show with a TMDB id. */
export function itemExtrasQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: itemExtrasKey(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/extras', { params: { path: { id } } })),
    staleTime: 5 * 60_000,
    retry: false,
  });
}

/** Whether the server can have extras for the item: a movie or show with a TMDB id. Others never ask. */
export function hasExtras(item: ItemDetail): boolean {
  const tmdb = item.externalIds.tmdb;
  return (item.kind === 'movie' || item.kind === 'show') && tmdb !== undefined && tmdb !== '';
}

export function useItemExtras(item: ItemDetail) {
  const { api } = useServices();
  return useQuery({ ...itemExtrasQuery(api, item.id), enabled: hasExtras(item) });
}
