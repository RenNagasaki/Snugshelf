import type { TFunction } from 'i18next';
import type { ReactNode } from 'react';
import { Navigate, useNavigate, useSearch } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import {
  allLists,
  groupLabel,
  groupOf,
  libraryPlaceLists,
  searchOf,
  selectList,
  useDiscoverLists,
  type CatalogueProvider,
  type ListRef,
  type ListSearch,
} from '../discover/catalogueLists';
import { DiscoverResults } from '../discover/DiscoverResults';
import { Segmented } from '../discover/Segmented';
import { useMetadataProviders } from '../metadata/providers';
import { ErrorText } from '../ui/forms';
import { useLibraryTypes, type LibraryView } from '../ui/libraries';
import { keepScroll } from '../ui/scroll';
import { LibraryFrame } from './LibraryTabs';

/** Label of a list on the tab: "<group>: <list>" once the tab mixes groups or providers (D169 (6)). */
export function libraryListLabel(t: TFunction, ref: ListRef, withGroup: boolean): string {
  return withGroup && ref.list.group !== null ? t('discover.listTitle', { group: groupLabel(ref), list: ref.list.label }) : ref.list.label;
}

function LibraryDiscover({
  library,
  providers,
  search,
}: {
  readonly library: LibraryView;
  readonly providers: readonly CatalogueProvider[];
  readonly search: ListSearch;
}) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const selection = selectList(providers, search);
  if (selection === null) return null;
  const { selected, replaceWith } = selection;
  const shown = providers.find((p) => p.id === selected.provider.id) ?? selected.provider;
  const refs = allLists([shown]);
  const withGroup = new Set(refs.map((r) => groupOf(r.list))).size > 1;
  const go = (ref: ListRef | undefined) => {
    if (ref !== undefined) void navigate({ to: '/library/$id/browse', params: { id: library.id }, search: searchOf(providers, ref), ...keepScroll });
  };
  return (
    <section aria-label={t('library.tabs.browse')}>
      {replaceWith !== null && <Navigate to="/library/$id/browse" params={{ id: library.id }} search={replaceWith} replace {...keepScroll} />}
      <div className="discover-filters library-discover-filters">
        {providers.length > 1 && (
          <Segmented
            label={t('discover.provider')}
            options={providers.map((p) => ({ key: p.id, label: p.label, pressed: p.id === shown.id, onSelect: () => { go(allLists([p])[0]); } }))}
          />
        )}
        <Segmented
          label={t('discover.list')}
          options={refs.map((r) => ({
            key: r.list.key,
            label: libraryListLabel(t, r, withGroup),
            pressed: r.list.key === selected.list.key,
            onSelect: () => { go(r); },
          }))}
        />
      </div>
      <DiscoverResults source={selected} />
    </section>
  );
}

function BrowseBody({ library, list }: { readonly library: LibraryView; readonly list: string | undefined }) {
  const types = useLibraryTypes();
  const lists = useDiscoverLists();
  const metadataProviders = useMetadataProviders();
  const search: { provider?: string } = useSearch({ strict: false });
  if (lists.isError) return <ErrorText error={lists.error} />;
  if (metadataProviders.isError) return <ErrorText error={metadataProviders.error} />;
  if (types.isPending || lists.isPending || metadataProviders.isPending) return <p className="sr-only" role="status" />;
  const providers = libraryPlaceLists(lists.data, library, types.data?.get(library.type), metadataProviders.data);
  if (providers.length === 0) return <Navigate to="/library/$id" params={{ id: library.id }} search={{}} replace />;
  const chosen = { ...(search.provider === undefined ? {} : { provider: search.provider }), ...(list === undefined ? {} : { list }) };
  return <LibraryDiscover library={library} providers={providers} search={chosen} />;
}

/**
 * Library tab Stoebern `/library/$id/browse?provider=&list=` (D155, D169 (6)): the lists of `libraryPlaceLists`; an old `?list=<legacy list>` link is mapped through the legacy triples.
 * Without such a list (no active catalogue provider) the tab sends to Start.
 */
export const LibraryBrowseTab: (props: { readonly id: string; readonly list?: string | undefined }) => ReactNode = ({ id, list }) => (
  <LibraryFrame id={id}>{(library) => <BrowseBody library={library} list={list} />}</LibraryFrame>
);
