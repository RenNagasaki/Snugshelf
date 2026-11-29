import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { discoverListQuery, discoverSelection, parseDiscoverSearch } from '../discover/discover';
import { preload } from '../app/preload';
import type { ItemSlots } from '../item/slots';
import { DiscoverPage } from '../pages/discover';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `discover` (D127): `/discover?category=&list=&kind=`, Seitenleiste „Meine Medien“ order 6, Bausteine in `src/discover/`
 * (auch der Abschnitt „Noch nicht im Regal“ der Merkliste), Texte `locales/<sprache>/discover.json`.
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

export const routes = [discoverRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 6,
    group: 'mine',
    visible: 'signedIn',
    Link: function DiscoverLink() {
      const { t } = useTranslation();
      return <Link to="/discover">{t('nav.discover')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
