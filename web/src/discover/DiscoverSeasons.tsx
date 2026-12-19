import { useTranslation } from 'react-i18next';
import { useDiscoverTitle } from '../requests/api';
import { ErrorText } from '../ui/forms';
import { Skeleton, TileBones } from '../ui/Skeleton';

/**
 * Seasons of a Discover show from `GET /discover/{kind}/{catalogueId}` (D149 (1), the same answer as the request dialog):
 * name, episode count and the year of the first air date, in TMDB order.
 */
export function DiscoverSeasons({ catalogueId }: { readonly catalogueId: string }) {
  const { t } = useTranslation();
  const title = useDiscoverTitle('show', catalogueId);
  if (title.isPending) {
    return (
      <Skeleton>
        <TileBones />
      </Skeleton>
    );
  }
  if (title.isError) return <ErrorText error={title.error} />;
  const seasons = title.data.seasons;
  if (seasons.length === 0) return null;
  return (
    <section aria-labelledby="discover-seasons">
      <h3 id="discover-seasons">{t('item.seasons')}</h3>
      <ul className="discover-seasons">
        {seasons.map((s) => {
          const year = s.airDate === null ? null : s.airDate.slice(0, 4);
          return (
            <li key={String(s.number)}>
              <span className="discover-season-name">{s.name ?? t('item.seasonLabel', { n: s.number })}</span>
              <span className="discover-season-meta">
                {t('item.episodeCount', { count: Number(s.episodeCount) })}
                {year !== null && ` · ${year}`}
              </span>
            </li>
          );
        })}
      </ul>
    </section>
  );
}
