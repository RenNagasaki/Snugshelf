import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { preloadItem } from '../item/detail/preload';
import { ItemPage, ItemSkeleton } from '../pages/item';
import { preload } from '../app/preload';
import { rootRoute, type NavEntry } from './root';

/** Bereich `item`: Detailseite `/item/$id` (Plan `m2-browse`, Texte `locales/<sprache>/item.json`). */
const itemRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/item/$id',
  loader: ({ context, cause, params }) => preload(context, cause, (client, api) => preloadItem(client, api, params.id)),
  component: function ItemRoute() {
    const { id } = itemRoute.useParams();
    return (
      <RequireAuth skeleton={<ItemSkeleton />}>
        <ItemPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [itemRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
