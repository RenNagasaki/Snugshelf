import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { PersonPage } from '../pages/people';
import { rootRoute, type NavEntry } from './root';

/** Bereich `people` (D124): Personenseite `/person/$id`, Texte `locales/<sprache>/people.json`. */
const personRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/person/$id',
  component: function PersonRoute() {
    const { id } = personRoute.useParams();
    return (
      <RequireAuth>
        <PersonPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [personRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
