import type { QueryClient } from '@tanstack/react-query';
import type { ApiClient } from '../../api/client';
import { itemChildrenQuery, itemDetailQuery } from '../../ui/itemDetail';

/** Loader `/item/$id` (D128): Detail, bei einer Serie die Staffeln und die Episoden der ersten, bei einer Staffel die Episoden. */
export async function preloadItem(client: QueryClient, api: ApiClient, id: string): Promise<void> {
  const item = await client.query({ ...itemDetailQuery(api, id), staleTime: 'static' });
  if (item.kind === 'season') {
    await client.query({ ...itemChildrenQuery(api, id), staleTime: 'static' });
    return;
  }
  if (item.kind !== 'show') return;
  const seasons = await client.query({ ...itemChildrenQuery(api, id), staleTime: 'static' });
  const first = seasons[0];
  if (first !== undefined) await client.query({ ...itemChildrenQuery(api, first.id), staleTime: 'static' });
}
