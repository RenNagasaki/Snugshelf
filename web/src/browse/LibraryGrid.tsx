import { keepPreviousData, useInfiniteQuery, useQuery } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useCallback, useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { AddToCollectionMenu } from '../collections/AddToCollectionButton';
import { smartFilterOf } from '../collections/api';
import { CreateCollectionDialog } from '../collections/CollectionList';
import { IconButton, IconLink } from '../ui/IconButton';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import type { ItemCard } from '../ui/items';
import { libraryQuery, useLibraryTypes } from '../ui/libraries';
import { PosterCard } from '../ui/PosterCard';
import { PosterGridBones, Skeleton, TitleBones } from '../ui/Skeleton';
import { keepScroll } from '../ui/scroll';
import { VirtualGrid } from '../ui/VirtualGrid';
import {
  facetQuery,
  gridSorts,
  jumpTo,
  letterCounts,
  letters,
  otherLetter,
  parseGridSearch,
  resolutions,
  showsResolutionFilter,
  topKind,
  updateGridSearch,
  type GridSearch,
} from './gridState';
import { PersonFilter } from './filters/PersonFilter';
import { handleGridKey } from './keyboard';
import { gridFacetsQuery, gridItemsQuery } from './queries';
import './browse.css';

/** Route of the grid: the library page, or the Regal tab of the library tabs (Feedback I). */
export type GridPath = '/library/$id' | '/library/$id/shelf';

/** Leere Eingabe = kein Filter. */
const toYear = (value: string) => (value.trim() === '' ? undefined : Number(value));

/** Filter und Sortierung; jede Änderung schreibt die URL (eigener Verlaufseintrag). */
function GridFilters({
  libraryId,
  search,
  genres,
  kind,
  onChange,
}: {
  readonly libraryId: string;
  readonly search: GridSearch;
  readonly genres: readonly string[];
  readonly kind: string | undefined;
  readonly onChange: (next: GridSearch) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const [yearFrom, setYearFrom] = useState(search.yearFrom === undefined ? '' : String(search.yearFrom));
  const [yearTo, setYearTo] = useState(search.yearTo === undefined ? '' : String(search.yearTo));
  const applyYears = (event: SyntheticEvent) => {
    event.preventDefault();
    onChange(updateGridSearch(search, { yearFrom: toYear(yearFrom), yearTo: toYear(yearTo) }));
  };
  const watched = search.watched === undefined ? '' : String(search.watched);
  return (
    <form className="grid-filters" aria-label={t('browse.grid.filters')} onSubmit={applyYears}>
      <div className="grid-field">
        <label htmlFor={`${id}-genre`}>{t('browse.grid.genre')}</label>
        <select id={`${id}-genre`} value={search.genre ?? ''} onChange={(e) => {
          onChange(updateGridSearch(search, { genre: e.target.value || undefined }));
        }}>
          <option value="">{t('browse.grid.allGenres')}</option>
          {search.genre !== undefined && !genres.includes(search.genre) && <option value={search.genre}>{search.genre}</option>}
          {genres.map((g) => (
            <option key={g} value={g}>
              {g}
            </option>
          ))}
        </select>
      </div>
      <div className="grid-field">
        <label htmlFor={`${id}-watched`}>{t('browse.grid.watched')}</label>
        <select id={`${id}-watched`} value={watched} onChange={(e) => {
          onChange(updateGridSearch(search, { watched: e.target.value === '' ? undefined : e.target.value === 'true' }));
        }}>
          <option value="">{t('browse.grid.any')}</option>
          <option value="false">{t('browse.grid.unwatched')}</option>
          <option value="true">{t('browse.grid.watchedOnly')}</option>
        </select>
      </div>
      {showsResolutionFilter(kind) && (
        <div className="grid-field">
          <label htmlFor={`${id}-resolution`}>{t('browse.grid.resolution')}</label>
          <select id={`${id}-resolution`} value={search.resolution ?? ''} onChange={(e) => {
            const value = e.target.value;
            onChange(updateGridSearch(search, { resolution: resolutions.find((r) => r === value) }));
          }}>
            <option value="">{t('browse.grid.any')}</option>
            {resolutions.map((r) => (
              <option key={r} value={r}>
                {t(`browse.grid.resolutions.${r}`)}
              </option>
            ))}
          </select>
        </div>
      )}
      <div className="grid-field">
        <label htmlFor={`${id}-sort`}>{t('browse.grid.sort')}</label>
        <select id={`${id}-sort`} value={search.sort ?? 'title'} onChange={(e) => {
          const value = e.target.value;
          onChange(updateGridSearch(search, { sort: gridSorts.find((s) => s === value) }));
        }}>
          {gridSorts.map((s) => (
            <option key={s} value={s}>
              {t(`browse.grid.sorts.${s}`)}
            </option>
          ))}
        </select>
      </div>
      <label className="grid-check">
        <input type="checkbox" checked={search.desc === true} onChange={(e) => {
          onChange(updateGridSearch(search, { desc: e.target.checked || undefined }));
        }} />
        {t('browse.grid.desc')}
      </label>
      <div className="grid-field">
        <label htmlFor={`${id}-from`}>{t('browse.grid.yearFrom')}</label>
        <input id={`${id}-from`} type="number" inputMode="numeric" className="grid-year" value={yearFrom} onChange={(e) => {
          setYearFrom(e.target.value);
        }} />
      </div>
      <div className="grid-field">
        <label htmlFor={`${id}-to`}>{t('browse.grid.yearTo')}</label>
        <input id={`${id}-to`} type="number" inputMode="numeric" className="grid-year" value={yearTo} onChange={(e) => {
          setYearTo(e.target.value);
        }} />
      </div>
      <IconButton icon="check" label={t('browse.grid.applyYears')} submit />
      <PersonFilter libraryId={libraryId} search={search} onChange={onChange} />
    </form>
  );
}

/** A–Z-Leiste: Liste von Links (der aktive Sprung trägt `aria-current` vom Router), Buchstaben ohne Treffer nur als Text. */
function LetterBar({
  libraryId,
  path,
  search,
  counts,
}: {
  readonly libraryId: string;
  readonly path: GridPath;
  readonly search: GridSearch;
  readonly counts: ReadonlyMap<string, number>;
}) {
  const { t } = useTranslation();
  return (
    <nav className="letter-bar" aria-label={t('browse.grid.letters')}>
      <ul>
        {letters.map((letter) => {
          const count = counts.get(letter) ?? 0;
          const label = letter === otherLetter ? t('browse.grid.otherLetter') : letter;
          return (
            <li key={letter}>
              {count > 0 ? (
                <Link
                  to={path}
                  params={{ id: libraryId }}
                  search={jumpTo(search, letter)}
                  {...keepScroll}
                  aria-label={t('browse.grid.jump', { letter: label, count })}
                >
                  {letter}
                </Link>
              ) : (
                <span className="letter-empty">
                  <span aria-hidden="true">{letter}</span>
                  <span className="sr-only">{t('browse.grid.jumpEmpty', { letter: label })}</span>
                </span>
              )}
            </li>
          );
        })}
      </ul>
    </nav>
  );
}

/**
 * Bibliotheksraster `/library/$id` (Plan `m2-browse`): Gesamtzahl und A–Z aus `GET /items/facets`, Karten aus
 * `GET /items` je Seite (100) im `VirtualGrid`, Filter und Sortierung als Suchparameter der Route. With `label` the grid
 * shows no page header of its own and is named by the label (the library Regal tab, whose frame already names the library).
 */
export function LibraryGrid({
  libraryId,
  search,
  path = '/library/$id',
  label,
}: {
  readonly libraryId: string;
  readonly search: GridSearch;
  readonly path?: GridPath;
  readonly label?: string;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const [selecting, setSelecting] = useState(false);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [saving, setSaving] = useState(false);
  const navigate = useNavigate();
  const library = useQuery(libraryQuery(api, libraryId));
  const types = useLibraryTypes();
  const kind = library.data === undefined ? undefined : topKind(types.data?.get(library.data.type));
  const ready = library.isSuccess && !types.isPending;
  const facets = useQuery({ ...gridFacetsQuery(api, libraryId, search, kind), enabled: ready, placeholderData: keepPreviousData });
  const items = useInfiniteQuery({ ...gridItemsQuery(api, libraryId, search, kind), enabled: ready });
  const change = useCallback(
    (next: GridSearch) => {
      void navigate({ to: path, params: { id: libraryId }, search: next, ...keepScroll });
    },
    [navigate, libraryId, path],
  );
  const { hasNextPage, isFetchingNextPage, fetchNextPage } = items;
  const loadMore = useCallback(() => {
    if (hasNextPage && !isFetchingNextPage) void fetchNextPage();
  }, [hasNextPage, isFetchingNextPage, fetchNextPage]);

  if (library.isPending) return <GridSkeleton />;
  if (library.isError) return <ErrorText error={library.error} />;
  const cards: ItemCard[] = items.data?.pages.flatMap((p) => p.items) ?? [];
  const total = facets.data === undefined ? null : Number(facets.data.total);
  const genres = (facets.data?.genres ?? []).map((g) => g.value);
  const filtered = Object.keys(facetQuery(search)).length > 0;
  const smartFilter = smartFilterOf(search);
  const collectable = kind !== undefined;
  const toggle = (id: string) => {
    setSelected((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };
  const stopSelecting = () => {
    setSelecting(false);
    setSelected(new Set());
  };
  return (
    <section className="library-grid" {...(label === undefined ? { 'aria-labelledby': `library-${libraryId}` } : { 'aria-label': label })}>
      {label === undefined && <PageHeader id={`library-${libraryId}`} title={library.data.name} />}
      <GridFilters
        key={`${String(search.yearFrom)}-${String(search.yearTo)}`}
        libraryId={libraryId}
        search={search}
        genres={genres}
        kind={kind}
        onChange={change}
      />
      <div className="grid-meta">
        <p role="status">
          {total === null ? (
            <>
              {'\u00a0'}
              <span className="sr-only">{t('app.loading')}</span>
            </>
          ) : (
            t('browse.grid.total', { count: total })
          )}
        </p>
        {filtered && (
          <IconLink to={path} params={{ id: libraryId }} search={{}} {...keepScroll} icon="restore" label={t('browse.grid.reset')} />
        )}
        {collectable && smartFilter !== null && (
          <IconButton icon="save" label={t('collections.grid.saveFilter')} aria-haspopup="dialog" onClick={() => { setSaving(true); }} />
        )}
        {collectable && !selecting && (
          <IconButton icon="select" label={t('collections.grid.select')} onClick={() => { setSelecting(true); }} />
        )}
      </div>
      {saving && smartFilter !== null && (
        <CreateCollectionDialog libraryId={libraryId} filter={smartFilter} onClose={() => { setSaving(false); }} />
      )}
      {selecting && (
        <div className="grid-selection" role="group" aria-label={t('collections.grid.selection')}>
          <p role="status">{t('collections.grid.selected', { count: selected.size })}</p>
          <AddToCollectionMenu
            libraryId={libraryId}
            itemIds={[...selected]}
            label={t('collections.grid.addSelected', { count: selected.size })}
            onDone={stopSelecting}
          />
          <IconButton icon="cross" tipAlign="end" label={t('collections.grid.endSelection')} onClick={stopSelecting} />
        </div>
      )}
      <LetterBar libraryId={libraryId} path={path} search={search} counts={letterCounts(facets.data)} />
      {items.isError && <ErrorText error={items.error} />}
      {items.isSuccess && cards.length === 0 && <p>{t('browse.grid.empty')}</p>}
      {/* Pfeiltasten bewegen den Fokus zwischen den Karten (keyboard.ts), der Container selbst ist kein Tab-Halt. */}
      {items.isPending && (
        <Skeleton>
          <PosterGridBones />
        </Skeleton>
      )}
      <div className="grid-keys" role="presentation" onKeyDown={handleGridKey}>
        <VirtualGrid
          items={cards}
          getKey={(card) => card.id}
          renderItem={(card) =>
            selecting ? (
              <div className="grid-selectable">
                <PosterCard card={card} />
                <label className="grid-select">
                  <input type="checkbox" checked={selected.has(card.id)} onChange={() => { toggle(card.id); }} />
                  <span className="sr-only">{t('collections.grid.selectTitle', { title: card.title })}</span>
                </label>
              </div>
            ) : (
              <PosterCard card={card} />
            )
          }
          label={t('browse.grid.items', { library: library.data.name })}
          onEndReached={loadMore}
        />
      </div>
      {isFetchingNextPage && <p>{t('browse.grid.loadingMore')}</p>}
    </section>
  );
}

/** Skelett des Rasters (D128 Stufe 3): Überschrift, Filterfläche, Zeile der Gesamtzahl, A–Z, Poster. */
export function GridSkeleton() {
  return (
    <Skeleton>
      <TitleBones />
      <div className="bone bone-grid-filters" />
      <TitleBones size="line" />
      <PosterGridBones />
    </Skeleton>
  );
}

/** Suchparameter der Route aus der URL (für `validateSearch`). */
export const validateGridSearch = parseGridSearch;
