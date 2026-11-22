import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { parseGridSearch } from '../browse/gridState';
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

/** „Start“ vor „Konto“ (10): Bibliotheken erreicht man über die Startseite, kein Eintrag je Bibliothek. */
export const nav: readonly NavEntry[] = [
  {
    order: 5,
    visible: 'signedIn',
    Link: function HomeLink() {
      const { t } = useTranslation();
      return <Link to="/">{t('nav.home')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
