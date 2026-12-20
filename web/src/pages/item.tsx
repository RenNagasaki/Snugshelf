import { useNavigate } from '@tanstack/react-router';
import { useCallback } from 'react';
import { useServerEvent } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { ItemDetailView } from '../item/detail/ItemDetailView';
import { ErrorText } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import { ItemEventTypes } from '../ui/items';
import { useHiddenLibraryIds } from '../ui/libraries';
import { OnlyInApp } from '../ui/OnlyInApp';
import { keepScroll } from '../ui/scroll';
import { DetailBones, Skeleton, TitleBones } from '../ui/Skeleton';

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

/** Skelett der Detailseite (D128 Stufe 3), auch solange die Anmeldung prüft. */
export function ItemSkeleton() {
  return (
    <Skeleton>
      <TitleBones size="line" />
      <DetailBones />
    </Skeleton>
  );
}

/**
 * Detailseite `/item/$id` (Plan `m2-browse`): lädt `GET /items/{id}` (Schlüssel `itemKeys.detail`, `item`-Events laden
 * sie neu), zeigt Film, Serie mit Staffel-Tabs, Staffel mit Episodenliste oder Episode auf dem gemeinsamen Detail-Layout
 * (`item/detail/`, `detail/DetailLayout`, das die Slots `banner`, `actions` und `panels` rendert, D155 (11)). An item
 * of a library this WebUI does not draw shows the app hint.
 */
export function ItemPage({ id }: { readonly id: string }) {
  const navigate = useNavigate();
  const item = useItemDetail(id);
  const hidden = useHiddenLibraryIds();
  useItemMerged(
    id,
    useCallback(
      (into: string) => {
        void navigate({ to: '/item/$id', params: { id: into }, replace: true, ...keepScroll });
      },
      [navigate],
    ),
  );

  if (item.isPending) return <ItemSkeleton />;
  if (item.isError) return <ErrorText error={item.error} />;
  if (hidden.has(item.data.libraryId)) return <OnlyInApp title={item.data.title} subject="item" />;
  return <ItemDetailView item={item.data} />;
}
