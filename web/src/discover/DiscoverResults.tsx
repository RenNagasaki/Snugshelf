import { useInfiniteQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { useRequestEvents } from '../requests/api';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { PosterGridBones, Skeleton } from '../ui/Skeleton';
import { isFeatureUnavailable, type ListRef } from './catalogueLists';
import { discoverListQuery, type DiscoverEntry } from './discover';
import { DiscoverCard } from './DiscoverCard';
import './discover.css';

/** Entries of all loaded pages without repeats; TMDB pages shift while paging, so a title can come twice. */
export function uniqueEntries(entries: readonly DiscoverEntry[]): DiscoverEntry[] {
  const seen = new Set<string>();
  return entries.filter((e) => {
    const key = `${e.kind}-${e.catalogueId}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

/**
 * One catalogue list as a grid of cards with "more" (D127, D169 (6)), shared by `/discover` and the library Stoebern tab
 * (D155). 409 `feature.unavailable` is the absent feature (ADDONS.md 9.2), not an error.
 */
export function DiscoverResults({ source }: { readonly source: ListRef }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const pages = useInfiniteQuery(discoverListQuery(api, source.provider.id, source.list.key));
  useRequestEvents();
  if (isFeatureUnavailable(pages.error)) return <p>{t('discover.unavailable')}</p>;
  const unique = uniqueEntries(pages.data?.pages.flatMap((p) => p.items) ?? []);
  return (
    <>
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
            <li key={`${entry.kind}-${entry.catalogueId}`}>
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
          onClick={() => {
            void pages.fetchNextPage();
          }}
        />
      )}
      <p className="discover-source">
        {source.list.legacy?.list === 'currentSeason' ? t('discover.sourceAnime') : t('discover.source', { provider: source.provider.label })}
      </p>
    </>
  );
}
