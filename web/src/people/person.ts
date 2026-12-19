import { queryOptions } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';

/** `GET /people/{id}` (D124) für Seite und Loader (D128). */
export function personQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: ['people', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/people/{id}', { params: { path: { id } } })),
  });
}

/**
 * `GET /people/{id}/titles` (D149) for the page and its loader (D128). The key sits below `['discover']`, so the
 * watchlist toggle and request changes reload it like every other Discover list.
 */
export function personTitlesQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: ['discover', 'person', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/people/{id}/titles', { params: { path: { id } } })),
    retry: false,
  });
}
