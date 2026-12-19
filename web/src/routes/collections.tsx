import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import { AddToCollectionButton } from '../collections/AddToCollectionButton';
import { CollectionPage } from '../collections/CollectionPage';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `collections` (D155 (k)): `/collections/$id` and "add to collection" in slot `actions` (40); the Kollektionen
 * tab of a library is part of `browse`. Building blocks in `src/collections/`, texts `locales/<language>/collections.json`.
 */
const collectionRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/collections/$id',
  component: function CollectionRoute() {
    const { id } = collectionRoute.useParams();
    return (
      <RequireAuth>
        <CollectionPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [collectionRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = { actions: [{ order: 40, Component: AddToCollectionButton }] };
