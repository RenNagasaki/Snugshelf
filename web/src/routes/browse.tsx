import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { parseGridSearch } from '../browse/gridState';
import type { ItemSlots } from '../item/slots';
import { BrowseHomePage, LibraryPage } from '../pages/browse';
import { useLibraries } from '../ui/libraries';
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

/** Raster einer Bibliothek, Filter und Sortierung als Suchparameter (Zurück-Taste stellt den Zustand her). */
const libraryRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/library/$id',
  validateSearch: parseGridSearch,
  component: function LibraryRoute() {
    const { id } = libraryRoute.useParams();
    const search = libraryRoute.useSearch();
    return (
      <RequireAuth>
        <LibraryPage key={id} id={id} search={search} />
      </RequireAuth>
    );
  },
});

export const routes = [homeRoute, libraryRoute] as const;

/** Hauptnavigation: „Start“, danach je sichtbarer Bibliothek ein Link (Bibliotheken im Löschen nicht). */
export const nav: readonly NavEntry[] = [
  {
    order: 5,
    group: 'main',
    visible: 'signedIn',
    Link: function HomeLink() {
      const { t } = useTranslation();
      return (
        <Link to="/" activeOptions={{ exact: true }}>
          {t('nav.home')}
        </Link>
      );
    },
  },
  {
    order: 6,
    group: 'main',
    visible: 'signedIn',
    Link: function LibraryLinks() {
      const libraries = useLibraries();
      return (libraries.data ?? [])
        .filter((l) => l.deletingAt === null)
        .map((l) => (
          <Link key={l.id} to="/library/$id" params={{ id: l.id }} search={{}}>
            {l.name}
          </Link>
        ));
    },
  },
];

export const slots: ItemSlots = {};
