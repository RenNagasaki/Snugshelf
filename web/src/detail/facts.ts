import type { TFunction } from 'i18next';
import type { DetailFact } from './DetailLayout';

/** The TMDB rating (0 to 100) as `8.2 (25,123 votes)` in the UI language; `null` without a rating. */
export function tmdbRatingFact(
  t: TFunction,
  language: string,
  rating: number | string | null | undefined,
  voteCount: number | string,
): DetailFact | null {
  if (rating === null || rating === undefined) return null;
  const value = new Intl.NumberFormat(language, { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(Number(rating) / 10);
  const votes = Number(voteCount);
  return {
    label: t('discover.detail.tmdbRating'),
    value: t('discover.detail.ratingValue', { value, count: votes, votes: new Intl.NumberFormat(language).format(votes) }),
  };
}
