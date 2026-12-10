import { useInfiniteQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { animeKinds, discoverCategories, discoverListQuery, discoverLists, discoverSelection, type DiscoverSearch } from '../discover/discover';
import { DiscoverCard } from '../discover/DiscoverCard';
import { useRequestEvents } from '../requests/api';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { keepScroll } from '../ui/scroll';
import { PosterGridBones, Skeleton } from '../ui/Skeleton';

/** `/discover` (D127, „Stöbern“): aktuelle Filme, Serien und Anime von TMDB durchstöbern und ins Merkregal stellen. */
export function DiscoverPage({ search }: { readonly search: DiscoverSearch }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const { category, list, kind } = discoverSelection(search);
  const go = (next: DiscoverSearch) => {
    void navigate({ to: '/discover', search: next, ...keepScroll });
  };
  const pages = useInfiniteQuery(discoverListQuery(api, category, list, kind));
  useRequestEvents();
  const entries = pages.data?.pages.flatMap((p) => p.items) ?? [];
  const seen = new Set<string>();
  const unique = entries.filter((e) => {
    const key = `${e.kind}-${e.tmdbId}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
  return (
    <section className="discover-page" aria-labelledby="discover-title">
      <PageHeader id="discover-title" title={t('discover.title')} lead={t('discover.lead')} />
      <div className="discover-filters">
        <div className="segmented" role="group" aria-label={t('discover.category')}>
          {discoverCategories.map((c) => (
            <button key={c} type="button" aria-pressed={c === category} onClick={() => { go({ category: c, ...(search.list === undefined ? {} : { list: search.list }) }); }}>
              {t(`discover.categories.${c}`)}
            </button>
          ))}
        </div>
        <div className="segmented" role="group" aria-label={t('discover.list')}>
          {discoverLists.map((l) => (
            <button key={l} type="button" aria-pressed={l === list} onClick={() => { go({ ...search, list: l }); }}>
              {t(`discover.lists.${l}.${kind}`)}
            </button>
          ))}
        </div>
        {category === 'anime' && (
          <div className="segmented" role="group" aria-label={t('discover.kind')}>
            {animeKinds.map((k) => (
              <button key={k} type="button" aria-pressed={k === kind} onClick={() => { go({ ...search, kind: k }); }}>
                {t(`discover.kinds.${k}`)}
              </button>
            ))}
          </div>
        )}
      </div>
      <ErrorText error={pages.error} />
      {pages.isPending && (
        <Skeleton>
          <PosterGridBones />
        </Skeleton>
      )}
      {pages.isSuccess && unique.length === 0 && <p>{t('discover.none')}</p>}
      {unique.length > 0 && (
        <ul className="discover-grid" aria-label={t('discover.results')}>
          {unique.map((entry) => (
            <li key={`${entry.kind}-${entry.tmdbId}`}>
              <DiscoverCard entry={entry} />
            </li>
          ))}
        </ul>
      )}
      {pages.hasNextPage && (
        <IconButton
          icon="chevronDown"
          className="discover-more"
          label={pages.isFetchingNextPage ? t('discover.loadingMore') : t('discover.more')}
          aria-busy={pages.isFetchingNextPage}
          disabled={pages.isFetchingNextPage}
          onClick={() => { void pages.fetchNextPage(); }}
        />
      )}
      <p className="discover-source">{t('discover.source')}</p>
    </section>
  );
}
