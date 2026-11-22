import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { SearchBox, SearchPage } from '../pages/search';
import { rootRoute, type NavEntry } from './root';

/** Bereich `search`: Suchseite `/search?q=` und Suchfeld im Slot `header` (Plan `m2-search`, Texte `locales/<sprache>/search.json`). */
const searchRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/search',
  validateSearch: (search: Record<string, unknown>): { q?: string } =>
    typeof search.q === 'string' && search.q !== '' ? { q: search.q } : {},
  component: function SearchRoute() {
    const { q } = searchRoute.useSearch();
    return (
      <RequireAuth>
        <SearchPage {...(q === undefined ? {} : { q })} />
      </RequireAuth>
    );
  },
});

export const routes = [searchRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = { header: [{ order: 10, Component: SearchBox }] };
