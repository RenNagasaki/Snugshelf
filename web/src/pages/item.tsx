import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { ItemDetailView } from '../item/detail/ItemDetailView';
import { useItemSlots } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { ItemEventTypes, itemKeys } from '../ui/items';

/** Leitet um, wenn das Item in ein anderes zusammengeführt wurde (`item-merged`, D67 Punkt 7). */
function useItemMerged(id: string, onMerged: (into: string) => void): void {
  useServerEvent(
    ItemEventTypes.itemMerged,
    useCallback(
      (event: ServerEvent) => {
        try {
          const data = JSON.parse(event.data) as { fromItemId?: unknown; itemId?: unknown };
          if (data.fromItemId === id && typeof data.itemId === 'string') onMerged(data.itemId);
        } catch {
          // unlesbares Event: nichts tun
        }
      },
      [id, onMerged],
    ),
  );
}

/**
 * Detailseite `/item/$id` (Plan `m2-browse`): lädt `GET /items/{id}` (Schlüssel `itemKeys.detail`, `item`-Events laden
 * sie neu), zeigt Film, Serie mit Staffel-Tabs, Staffel mit Episodenliste oder Episode (`item/detail/`) und rendert die
 * Slots `actions` und `panels` (`item/slots.ts`) für `m2-state`, `m2-metadata-editor`, M3 und M4.
 */
export function ItemPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const { actions, panels } = useItemSlots();
  const item = useQuery({
    queryKey: itemKeys.detail(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}', { params: { path: { id } } })),
  });
  useItemMerged(
    id,
    useCallback(
      (into: string) => {
        void navigate({ to: '/item/$id', params: { id: into }, replace: true });
      },
      [navigate],
    ),
  );

  if (item.isPending) return <p>{t('app.loading')}</p>;
  if (item.isError) return <ErrorText error={item.error} />;
  const data = item.data;
  return (
    <ItemDetailView
      item={data}
      actions={
        actions.length > 0 && (
          <div className="actions">
            {actions.map((entry) => (
              <entry.Component key={entry.order} item={data} />
            ))}
          </div>
        )
      }
      panels={panels.map((entry) => (
        <entry.Component key={entry.order} item={data} />
      ))}
    />
  );
}
