import { useInfiniteQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { animeKinds, discoverCategories, discoverKeys, discoverLists, type DiscoverSearch } from '../discover/discover';
import { DiscoverCard } from '../discover/DiscoverCard';
import { ErrorText } from '../ui/forms';
import { keepScroll } from '../ui/scroll';

/** `/discover` (D127): aktuelle Filme, Serien und Anime von TMDB durchstöbern und auf die Merkliste setzen. */
export function DiscoverPage({ search }: { readonly search: DiscoverSearch }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const category = search.category ?? 'movies';
  const list = search.list ?? 'trending';
  const kind = category === 'movies' ? 'movie' : category === 'shows' ? 'show' : (search.kind ?? 'show');
  const go = (next: DiscoverSearch) => {
    void navigate({ to: '/discover', search: next, ...keepScroll });
  };
  const pages = useInfiniteQuery({
    queryKey: discoverKeys.list(category, list, kind),
    initialPageParam: 1,
    queryFn: async ({ pageParam }) =>
      unwrap(await api.GET('/api/v1/discover', { params: { query: { category, list, kind, page: pageParam } } })),
    getNextPageParam: (last) => (Number(last.page) < Number(last.totalPages) ? Number(last.page) + 1 : undefined),
    retry: false,
  });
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
      <h2 id="discover-title">{t('discover.title')}</h2>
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
      {pages.isPending && <p>{t('app.loading')}</p>}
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
        <button type="button" className="discover-more" disabled={pages.isFetchingNextPage} onClick={() => { void pages.fetchNextPage(); }}>
          {pages.isFetchingNextPage ? t('discover.loadingMore') : t('discover.more')}
        </button>
      )}
      <p className="discover-source">{t('discover.source')}</p>
    </section>
  );
}
