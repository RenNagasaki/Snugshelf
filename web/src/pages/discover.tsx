import { Navigate, useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import {
  allLists,
  discoverControls,
  discoverPlaceLists,
  groupLabel,
  groupOf,
  isFeatureUnavailable,
  sameOrFirst,
  searchOf,
  selectList,
  useDiscoverLists,
  type CatalogueProvider,
  type DiscoverSearch,
  type ListRef,
} from '../discover/catalogueLists';
import { DiscoverResults } from '../discover/DiscoverResults';
import { Segmented } from '../discover/Segmented';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { PosterGridBones, Skeleton } from '../ui/Skeleton';
import { keepScroll } from '../ui/scroll';

/**
 * `/discover` (D127, D169 (6), "Stöbern"): the `discover` lists of the active catalogue providers. Provider pills only
 * with more than one provider, group pills ("Filme", "Serien", "Anime") with more than one group, kind pills when a
 * group holds movies and series. Without an active provider the page says so (ADDONS.md 9.2).
 */
export function DiscoverPage({ search }: { readonly search: DiscoverSearch }) {
  const { t } = useTranslation();
  const lists = useDiscoverLists();
  return (
    <section className="discover-page" aria-labelledby="discover-title">
      <PageHeader id="discover-title" title={t('discover.title')} lead={t('discover.lead')} />
      {lists.isPending ? (
        <Skeleton>
          <PosterGridBones />
        </Skeleton>
      ) : lists.isError ? (
        isFeatureUnavailable(lists.error) ? <p>{t('discover.unavailable')}</p> : <ErrorText error={lists.error} />
      ) : (
        <DiscoverBody providers={discoverPlaceLists(lists.data)} search={search} />
      )}
    </section>
  );
}

function DiscoverBody({ providers, search }: { readonly providers: readonly CatalogueProvider[]; readonly search: DiscoverSearch }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const selection = selectList(providers, search);
  if (selection === null) return <p>{t('discover.unavailable')}</p>;
  const { selected, replaceWith } = selection;
  const controls = discoverControls(providers, selected);
  const go = (ref: ListRef | undefined) => {
    if (ref !== undefined) void navigate({ to: '/discover', search: searchOf(providers, ref), ...keepScroll });
  };
  const firstKindOf = (group: string) => {
    const inGroup = controls.refs.filter((r) => groupOf(r.list) === group);
    return inGroup.filter((r) => r.list.contentKind === inGroup[0]?.list.contentKind);
  };
  return (
    <>
      {replaceWith !== null && <Navigate to="/discover" search={replaceWith} replace {...keepScroll} />}
      <div className="discover-filters">
        {providers.length > 1 && (
          <Segmented
            label={t('discover.provider')}
            options={providers.map((p) => ({ key: p.id, label: p.label, pressed: p.id === selected.provider.id, onSelect: () => { go(allLists([p])[0]); } }))}
          />
        )}
        {controls.groups.length > 1 && (
          <Segmented
            label={t('discover.category')}
            options={controls.groups.map((g) => ({
              key: groupOf(g.list),
              label: groupLabel(g),
              pressed: groupOf(g.list) === groupOf(selected.list),
              onSelect: () => { go(sameOrFirst(firstKindOf(groupOf(g.list)), selected.list.label)); },
            }))}
          />
        )}
        <Segmented
          label={t('discover.list')}
          options={controls.lists.map((r) => ({ key: r.list.key, label: r.list.label, pressed: r.list.key === selected.list.key, onSelect: () => { go(r); } }))}
        />
        {controls.kinds.length > 1 && (
          <Segmented
            label={t('discover.kind')}
            options={controls.kinds.map((kind) => ({
              key: kind,
              label: t(`discover.kinds.${kind}`, { defaultValue: kind }),
              pressed: kind === selected.list.contentKind,
              onSelect: () => { go(sameOrFirst(controls.inGroup.filter((r) => r.list.contentKind === kind), selected.list.label)); },
            }))}
          />
        )}
      </div>
      <DiscoverResults source={selected} />
    </>
  );
}
