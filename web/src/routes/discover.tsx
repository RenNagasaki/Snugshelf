import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { discoverListsQuery, discoverPlaceLists, hasDiscover, parseDiscoverSearch, selectList, useDiscoverLists } from '../discover/catalogueLists';
import { discoverDetailsQuery, discoverListQuery, isDiscoverKind } from '../discover/discover';
import { DiscoverDetailPage, DiscoverDetailSkeleton } from '../discover/DiscoverDetailPage';
import { preload } from '../app/preload';
import type { ItemSlots } from '../item/slots';
import { DiscoverPage } from '../pages/discover';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `discover` (D127, D169 (6)): `/discover?provider=&list=` (old `category/list/kind` links are mapped through the
 * legacy triples of `listDiscoverLists`), sidebar (list) order 6 only while a catalogue provider has a Discover list,
 * building blocks in `src/discover/`, texts `locales/<lang>/discover.json`. Detail page `/discover/$kind/$catalogueId` (D149).
 */
const discoverRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/discover',
  validateSearch: parseDiscoverSearch,
  loaderDeps: ({ search }) => search,
  loader: ({ context, cause, deps }) =>
    preload(context, cause, async (client, api) => {
      const selection = selectList(discoverPlaceLists(await client.query(discoverListsQuery(api))), deps);
      if (selection === null) return;
      const { provider, list } = selection.selected;
      await client.infiniteQuery({ ...discoverListQuery(api, provider.id, list.key), staleTime: 'static' });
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
      const lists = useDiscoverLists();
      if (lists.isPending) return [{ key: 'discover', label: '', placeholder: true, link: <span className="sidebar-slot" aria-hidden="true" /> }];
      if (!hasDiscover(lists.data)) return [];
      const label = t('nav.discover');
      return [{ key: 'discover', label, link: <Link to="/discover">{label}</Link> }];
    },
  },
];

export const slots: ItemSlots = {};
