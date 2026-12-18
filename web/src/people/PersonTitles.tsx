import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { DiscoverCard } from '../discover/DiscoverCard';
import { useRequestEvents } from '../requests/api';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { PosterRowBones, Skeleton } from '../ui/Skeleton';
import { personTitlesQuery } from './person';

/** So many cards show at first; every "Show more" adds as many again. */
export const titlesPageSize = 24;

/**
 * Section "Not on the shelf yet" of the person page (D149): the person's TMDB titles without an item as Discover cards.
 * Hidden when there are none; an error keeps the rest of the page.
 */
export function PersonTitles({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const titles = useQuery(personTitlesQuery(api, id));
  const [shown, setShown] = useState(titlesPageSize);
  useRequestEvents();
  if (titles.isPending)
    return (
      <Skeleton>
        <PosterRowBones />
      </Skeleton>
    );
  const heading = <h3 id="person-titles">{t('people.titles.title')}</h3>;
  if (titles.isError)
    return (
      <section className="person-titles" aria-labelledby="person-titles">
        {heading}
        {titles.error instanceof ApiError && titles.error.problem.status === 503 ? (
          <p>{t('people.titles.unavailable')}</p>
        ) : (
          <ErrorText error={titles.error} />
        )}
      </section>
    );
  const missing = titles.data.filter((entry) => entry.itemId === null);
  if (missing.length === 0) return null;
  return (
    <section className="person-titles" aria-labelledby="person-titles">
      {heading}
      <ul className="discover-grid" aria-labelledby="person-titles">
        {missing.slice(0, shown).map((entry) => (
          <li key={`${entry.kind}-${entry.catalogueId}`}>
            <DiscoverCard entry={entry} />
          </li>
        ))}
      </ul>
      {missing.length > shown && (
        <IconButton icon="chevronDown" label={t('people.titles.more')} tipAlign="start" onClick={() => { setShown(shown + titlesPageSize); }} />
      )}
    </section>
  );
}
