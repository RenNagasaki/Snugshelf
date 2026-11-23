import { useQuery } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { itemKeys } from './items';

/**
 * `GET /items/{id}` unter `itemKeys.detail` (Detailseite, Brotkrumen, Player teilen den Eintrag, `item`-Events laden
 * ihn neu). Ohne `id` (z. B. kein Elternteil) läuft keine Abfrage.
 */
export function useItemDetail(id: string | null | undefined) {
  const { api } = useServices();
  return useQuery({
    queryKey: itemKeys.detail(id ?? ''),
    enabled: typeof id === 'string',
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}', { params: { path: { id: id ?? '' } } })),
  });
}
