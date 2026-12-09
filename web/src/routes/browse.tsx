import { createRoute, Link, useMatchRoute } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { RequireAuth } from '../app/guards';
import { parseGridSearch } from '../browse/gridState';
import { HomeRouteSkeleton } from '../browse/HomeSkeleton';
import { useLibraryLinks } from '../browse/LibraryNav';
import { preloadGrid, preloadHome } from '../browse/queries';
import { preload } from '../app/preload';
import type { ItemSlots } from '../item/slots';
import { BrowseHomePage, LibraryPage } from '../pages/browse';
import { SectionsPage } from '../pages/sections';
import { GridSkeleton } from '../browse/LibraryGrid';
import { rootRoute, type NavEntry } from './root';

/** Bereich `browse`: Startseite mit Hubs und Bibliotheksraster (Plan `m2-browse`, Texte `locales/<sprache>/browse.json`). */
const homeRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/',
  loader: ({ context, cause }) => preload(context, cause, preloadHome),
  component: () => (
    <RequireAuth skeleton={<HomeRouteSkeleton />}>
      <BrowseHomePage />
    </RequireAuth>
  ),
});

/** Raster einer Bibliothek, Filter und Sortierung als Suchparameter (Zurück-Taste stellt den Zustand her). */
const libraryRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/library/$id',
  validateSearch: parseGridSearch,
  loaderDeps: ({ search }) => search,
  loader: ({ context, cause, params, deps }) => preload(context, cause, (client, api) => preloadGrid(client, api, params.id, deps)),
  component: function LibraryRoute() {
    const { id } = libraryRoute.useParams();
    const search = libraryRoute.useSearch();
    return (
      <RequireAuth skeleton={<GridSkeleton />}>
        <LibraryPage key={id} id={id} search={search} />
      </RequireAuth>
    );
  },
});

/** Fächer der Startseite je Person (D129). */
const sectionsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/sections',
  component: () => (
    <RequireAuth>
      <SectionsPage />
    </RequireAuth>
  ),
});

export const routes = [homeRoute, libraryRoute, sectionsRoute] as const;

/** Sidebar list (D150): "For you" `home` (5), "Sections" `sections` (7), one `library:<id>` link per visible library (10). */
export const nav: readonly NavEntry[] = [
  {
    order: 5,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useHomeLinks() {
      const { t } = useTranslation();
      const label = t('nav.home');
      return [
        {
          key: 'home',
          label,
          link: (
            <Link to="/" activeOptions={{ exact: true }}>
              {label}
            </Link>
          ),
        },
      ];
    },
  },
  {
    order: 7,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useSectionsLinks() {
      const { t } = useTranslation();
      const label = t('nav.sections');
      return [{ key: 'sections', label, link: <Link to="/sections">{label}</Link> }];
    },
  },
  {
    order: 10,
    group: 'main',
    visible: 'signedIn',
    useLinks: useLibraryLinks,
  },
];

/** „Regal umräumen“ in der Leiste oben, außerhalb der Verwaltung (Vorlage App-Shell). */
function RearrangeLink() {
  const { t } = useTranslation();
  const auth = useAuth();
  const matchRoute = useMatchRoute();
  if (auth.status !== 'signedIn' || matchRoute({ to: '/admin', fuzzy: true }) !== false) return null;
  return (
    <nav aria-label={t('sections.title')} className="rearrange-nav">
      <Link to="/sections" className="button rearrange">
        {t('sections.rearrange')}
      </Link>
    </nav>
  );
}

export const slots: ItemSlots = { header: [{ order: 20, Component: RearrangeLink }] };
