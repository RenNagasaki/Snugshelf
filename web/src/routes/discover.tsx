import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { discoverDetailsQuery, discoverListQuery, discoverSelection, isDiscoverKind, parseDiscoverSearch } from '../discover/discover';
import { DiscoverDetailPage, DiscoverDetailSkeleton } from '../discover/DiscoverDetailPage';
import { preload } from '../app/preload';
import type { ItemSlots } from '../item/slots';
import { DiscoverPage } from '../pages/discover';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `discover` (D127): `/discover?category=&list=&kind=`, Seitenleiste (Liste) order 6, Bausteine in `src/discover/`
 * (auch der Abschnitt „Noch nicht im Regal“ der Merkliste), Texte `locales/<sprache>/discover.json`. Detailseite
 * `/discover/$kind/$catalogueId` (D149).
 */
const discoverRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/discover',
  validateSearch: parseDiscoverSearch,
  loaderDeps: ({ search }) => search,
  loader: ({ context, cause, deps }) =>
    preload(context, cause, (client, api) => {
      const { category, list, kind } = discoverSelection(deps);
      return client.infiniteQuery({ ...discoverListQuery(api, category, list, kind), staleTime: 'static' });
    }),
  component: function DiscoverRoute() {
    const search = discoverRoute.useSearch();
    return (
      <RequireAuth>
        <DiscoverPage search={search} />
      </RequireAuth>
    );
  },
});

/** Detail page of a catalogue title (D149, D166), `kind` movie or show; any other kind is the 404 state of the page. */
const discoverDetailRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/discover/$kind/$catalogueId',
  loader: ({ context, cause, params: { kind, catalogueId } }) =>
    isDiscoverKind(kind)
      ? preload(context, cause, (client, api) => client.query({ ...discoverDetailsQuery(api, kind, catalogueId), staleTime: 'static' }))
      : undefined,
  component: function DiscoverDetailRoute() {
    const { kind, catalogueId } = discoverDetailRoute.useParams();
    return (
      <RequireAuth skeleton={<DiscoverDetailSkeleton />}>
        <DiscoverDetailPage key={`${kind}-${catalogueId}`} kind={kind} catalogueId={catalogueId} />
      </RequireAuth>
    );
  },
});

export const routes = [discoverRoute, discoverDetailRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 6,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useDiscoverLinks() {
      const { t } = useTranslation();
      const label = t('nav.discover');
      return [{ key: 'discover', label, link: <Link to="/discover">{label}</Link> }];
    },
  },
];

export const slots: ItemSlots = {};
