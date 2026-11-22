import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { BrowseHomePage } from '../pages/browse';
import { rootRoute, type NavEntry } from './root';

/** Bereich `browse`: Startseite mit Hubs und Bibliotheksraster (Plan `m2-browse`, Texte `locales/<sprache>/browse.json`). */
const homeRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  component: () => (
    <RequireAuth>
      <BrowseHomePage />
    </RequireAuth>
  ),
});

export const routes = [homeRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
