import { queryOptions } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';

/** `GET /people/{id}` (D124) für Seite und Loader (D128). */
export function personQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: ['people', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/people/{id}', { params: { path: { id } } })),
  });
}
