import { useMutation, useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useEffect, useId, useMemo, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { shelfLibraries } from '../browse/carouselChoice';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { itemKeys } from '../ui/items';
import { useLibraries, useLibraryTypes } from '../ui/libraries';
import { useMe } from '../ui/me';
import { usePopover } from './popover';
import {
  ageRatingOptions,
  ratingOptions,
  runtimeOptions,
  surpriseContext,
  surpriseQuery,
  useSurpriseFilters,
  type SurpriseFilters,
  type SurpriseQuery,
} from './surprise';
import './surprise.css';

function numberOrUndefined(value: string): number | undefined {
  return value === '' ? undefined : Number(value);
}

interface Chip {
  readonly key: keyof SurpriseFilters;
  readonly text: string;
}

function useChips(query: SurpriseQuery, fixedLibrary: boolean, shelfName: (id: string) => string): Chip[] {
  const { t } = useTranslation();
  const chip = (key: keyof SurpriseFilters, name: string, value: string): Chip => ({ key, text: t('surprise.chip', { name, value }) });
  const chips: Chip[] = [];
  if (!fixedLibrary && query.libraryId !== undefined) chips.push(chip('libraryId', t('surprise.library'), shelfName(query.libraryId)));
  if (query.genre !== undefined) chips.push(chip('genre', t('surprise.genre'), query.genre));
  if (query.maxRuntime !== undefined) chips.push(chip('maxRuntime', t('surprise.runtime'), t('surprise.runtimeValue', { count: query.maxRuntime })));
  if (query.maxAgeRating !== undefined) chips.push(chip('maxAgeRating', t('surprise.ageRating'), t('surprise.ageRatingValue', { age: query.maxAgeRating })));
  if (query.minRating !== undefined) chips.push(chip('minRating', t('surprise.rating'), t('surprise.ratingValue', { rating: query.minRating })));
  if (query.unwatched === true) chips.push({ key: 'unwatched', text: t('surprise.unwatched') });
  return chips;
}

/**
 * "Überrasch mich" on For you and on a library Start tab (D155, Feedback J): a tile with title, hint, the filter button
 * (popover with the filters, the shelf only without `libraryId`) and the dice button that asks `GET /surprise` and opens
 * the detail page of the title; no match says so inline. Active filters stand as removable chips. The filters are
 * remembered per person and place (`surprise.ts`). Without a selectable shelf (or before they load) it stays away.
 */
export function SurpriseBlock({ libraryId }: { readonly libraryId?: string | undefined }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const navigate = useNavigate();
  const id = useId();
  const me = useMe();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const selectable = useMemo(() => shelfLibraries(libraries.data ?? [], types.data), [libraries.data, types.data]);
  const { filters, set } = useSurpriseFilters(me.data?.id, surpriseContext(libraryId));
  const query = surpriseQuery(filters, libraryId, selectable.map((l) => l.id));
  const { open, panelId, boxRef, panelRef, toggleRef, onKeyDown, onBlur, onToggle } = usePopover();
  const facetLibrary = query.libraryId ?? null;
  const facets = useQuery({
    queryKey: itemKeys.facets(facetLibrary),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/facets', { params: { query: facetLibrary === null ? {} : { libraryId: facetLibrary } } })),
    enabled: open,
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
  const shelfName = (shelfId: string) => selectable.find((l) => l.id === shelfId)?.name ?? shelfId;
  const chips = useChips(query, libraryId !== undefined, shelfName);
  const chipList = useRef<HTMLUListElement>(null);
  const removedAt = useRef<number | null>(null);
  // The removed chip took the focus with it: hand it to the chip now at its place, or to the filter button.
  useEffect(() => {
    const at = removedAt.current;
    if (at === null) return;
    removedAt.current = null;
    const buttons = chipList.current?.querySelectorAll('button') ?? [];
    (buttons[Math.min(at, buttons.length - 1)] ?? toggleRef.current)?.focus();
  }, [chips.length, toggleRef]);
  const headingId = `${id}-title`;
  if (selectable.length === 0) return null;
  return (
    <section className="surprise" aria-labelledby={headingId}>
      <div className="surprise-text">
        <h2 id={headingId}>{t('surprise.title')}</h2>
        <p className="surprise-hint">{t('surprise.hint')}</p>
      </div>
      <div className="surprise-controls" ref={boxRef} onKeyDown={onKeyDown} onBlur={onBlur}>
        <IconButton
          ref={toggleRef}
          icon="filter"
          label={t('surprise.chooseFilters')}
          className="surprise-button"
          aria-expanded={open}
          aria-controls={panelId}
          aria-haspopup="dialog"
          onClick={onToggle}
        />
        <IconButton icon="dice" label={t('surprise.go')} className="surprise-button" tipAlign="end" disabled={draw.isPending} onClick={() => {
          draw.mutate();
        }} />
        {open && (
          <div id={panelId} ref={panelRef} className="surprise-popover" role="dialog" aria-label={t('surprise.filters')} tabIndex={-1}>
            <form
              className="surprise-fields"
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
            </form>
          </div>
        )}
      </div>
      {chips.length > 0 && (
        <ul className="surprise-chips" ref={chipList} aria-label={t('surprise.activeFilters')}>
          {chips.map((c, index) => (
            <li key={c.key} className="surprise-chip">
              <span>{c.text}</span>
              <IconButton
                icon="cross"
                size={18}
                label={t('surprise.removeFilter', { filter: c.text })}
                onClick={() => {
                  change(c.key === 'libraryId' ? { libraryId: undefined, genre: undefined } : { [c.key]: undefined });
                  removedAt.current = index;
                }}
              />
            </li>
          ))}
        </ul>
      )}
      {draw.data === null && <p className="surprise-status" role="status">{t('surprise.empty')}</p>}
      {draw.isError && <ErrorText error={draw.error} />}
    </section>
  );
}
