import { useMutation, useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useId, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { shelfLibraries } from '../browse/carouselChoice';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { itemKeys } from '../ui/items';
import { useLibraries } from '../ui/libraries';
import { useMe } from '../ui/me';
import {
  ageRatingOptions,
  ratingOptions,
  runtimeOptions,
  surpriseContext,
  surpriseQuery,
  useSurpriseFilters,
  type SurpriseFilters,
} from './surprise';
import './surprise.css';

function numberOrUndefined(value: string): number | undefined {
  return value === '' ? undefined : Number(value);
}

/**
 * "Überrasch mich" on For you and on a library Start tab (D155): a filter row (library only without `libraryId`), the
 * dice button asks `GET /surprise` and opens the detail page of the title; no match says so inline. The filters are
 * remembered per person and place (`surprise.ts`). Without a selectable shelf (or before they load) it stays away.
 */
export function SurpriseBlock({ libraryId }: { readonly libraryId?: string | undefined }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const id = useId();
  const me = useMe();
  const libraries = useLibraries();
  const selectable = useMemo(() => shelfLibraries(libraries.data ?? []), [libraries.data]);
  const { filters, set } = useSurpriseFilters(me.data?.id, surpriseContext(libraryId));
  const query = surpriseQuery(filters, libraryId, selectable.map((l) => l.id));
  const facetLibrary = query.libraryId ?? null;
  const facets = useQuery({
    queryKey: itemKeys.facets(facetLibrary),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/facets', { params: { query: facetLibrary === null ? {} : { libraryId: facetLibrary } } })),
  });
  const genres = facets.data?.genres.map((g) => g.value) ?? [];
  const draw = useMutation({
    mutationFn: async () => {
      const result = await api.GET('/api/v1/surprise', { params: { query } });
      if (result.response.status === 204) return null;
      return unwrap(result) ?? null;
    },
    onSuccess: (card) => {
      if (card !== null) void navigate({ to: '/item/$id', params: { id: card.id } });
    },
  });
  const change = (next: Partial<SurpriseFilters>) => {
    draw.reset();
    set(next);
  };
  const headingId = `${id}-title`;
  if (selectable.length === 0) return null;
  return (
    <section className="hub surprise" aria-labelledby={headingId}>
      <div className="hub-head">
        <h2 id={headingId}>{t('surprise.title')}</h2>
      </div>
      <form
        className="grid-filters surprise-filters"
        aria-label={t('surprise.filters')}
        onSubmit={(e) => {
          e.preventDefault();
          draw.mutate();
        }}
      >
        {libraryId === undefined && (
          <div className="grid-field">
            <label htmlFor={`${id}-library`}>{t('surprise.library')}</label>
            <select id={`${id}-library`} value={query.libraryId ?? ''} onChange={(e) => {
              change({ libraryId: e.target.value || undefined, genre: undefined });
            }}>
              <option value="">{t('surprise.allLibraries')}</option>
              {selectable.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                </option>
              ))}
            </select>
          </div>
        )}
        <div className="grid-field">
          <label htmlFor={`${id}-genre`}>{t('surprise.genre')}</label>
          <select id={`${id}-genre`} value={filters.genre ?? ''} onChange={(e) => {
            change({ genre: e.target.value || undefined });
          }}>
            <option value="">{t('surprise.allGenres')}</option>
            {filters.genre !== undefined && !genres.includes(filters.genre) && <option value={filters.genre}>{filters.genre}</option>}
            {genres.map((g) => (
              <option key={g} value={g}>
                {g}
              </option>
            ))}
          </select>
        </div>
        <div className="grid-field">
          <label htmlFor={`${id}-runtime`}>{t('surprise.runtime')}</label>
          <select id={`${id}-runtime`} value={filters.maxRuntime ?? ''} onChange={(e) => {
            change({ maxRuntime: numberOrUndefined(e.target.value) });
          }}>
            <option value="">{t('surprise.anyRuntime')}</option>
            {runtimeOptions.map((m) => (
              <option key={m} value={m}>
                {t('surprise.runtimeValue', { count: m })}
              </option>
            ))}
          </select>
        </div>
        <div className="grid-field">
          <label htmlFor={`${id}-age`}>{t('surprise.ageRating')}</label>
          <select id={`${id}-age`} value={filters.maxAgeRating ?? ''} onChange={(e) => {
            change({ maxAgeRating: numberOrUndefined(e.target.value) });
          }}>
            <option value="">{t('surprise.anyAgeRating')}</option>
            {ageRatingOptions.map((a) => (
              <option key={a} value={a}>
                {t('surprise.ageRatingValue', { age: a })}
              </option>
            ))}
          </select>
        </div>
        <div className="grid-field">
          <label htmlFor={`${id}-rating`}>{t('surprise.rating')}</label>
          <select id={`${id}-rating`} value={filters.minRating ?? ''} onChange={(e) => {
            change({ minRating: numberOrUndefined(e.target.value) });
          }}>
            <option value="">{t('surprise.anyRating')}</option>
            {ratingOptions.map((r) => (
              <option key={r} value={r}>
                {t('surprise.ratingValue', { rating: r })}
              </option>
            ))}
          </select>
        </div>
        <label className="grid-check">
          <input type="checkbox" checked={filters.unwatched === true} onChange={(e) => {
            change({ unwatched: e.target.checked || undefined });
          }} />
          {t('surprise.unwatched')}
        </label>
        <IconButton icon="dice" label={t('surprise.go')} className="surprise-go" disabled={draw.isPending} onClick={() => {
          draw.mutate();
        }} />
      </form>
      {draw.data === null && <p role="status">{t('surprise.empty')}</p>}
      {draw.isError && <ErrorText error={draw.error} />}
    </section>
  );
}
