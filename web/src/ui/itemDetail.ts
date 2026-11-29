import { queryOptions, useQuery } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import { useServices } from '../app/context';
import { itemKeys } from './items';

/** `GET /items/{id}` unter `itemKeys.detail`, für Hook und Loader (D128). */
export function itemDetailQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: itemKeys.detail(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}', { params: { path: { id } } })),
  });
}

/** Kinder eines Items (`GET /items/{id}/children`) unter dem gemeinsamen Schlüssel, damit Events sie treffen. */
export function itemChildrenQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: itemKeys.children(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/children', { params: { path: { id } } })),
  });
}

/**
 * `GET /items/{id}` unter `itemKeys.detail` (Detailseite, Brotkrumen, Player teilen den Eintrag, `item`-Events laden
 * ihn neu). Ohne `id` (z. B. kein Elternteil) läuft keine Abfrage.
 */
export function useItemDetail(id: string | null | undefined) {
  const { api } = useServices();
  return useQuery({ ...itemDetailQuery(api, id ?? ''), enabled: typeof id === 'string' });
}
