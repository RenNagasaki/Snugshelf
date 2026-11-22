import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { SearchPage } from '../pages/search';
import { rootRoute, type NavEntry } from './root';

/** Bereich `search`: Suchseite, später Suchfeld im Slot `header` (Plan `m2-search`, Texte `locales/<sprache>/search.json`). */
const searchRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/search',
  component: () => (
    <RequireAuth>
      <SearchPage />
    </RequireAuth>
  ),
});

export const routes = [searchRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
