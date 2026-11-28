import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { parseGridSearch } from '../browse/gridState';
import { LibraryNav } from '../browse/LibraryNav';
import type { ItemSlots } from '../item/slots';
import { BrowseHomePage, LibraryPage } from '../pages/browse';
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

/** Hauptnavigation: „Start“ (5), „Entdecken“ (6, Bereich `discover`), dann je sichtbarer Bibliothek ein Link (Bibliotheken im Löschen nicht), bei Platzmangel als Aufklappmenü. */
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
    order: 7,
    group: 'main',
    visible: 'signedIn',
    Link: LibraryNav,
  },
];

export const slots: ItemSlots = {};
