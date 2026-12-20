import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useCallback, useEffect, useId, useRef, useState, type MouseEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import { PageHeader } from '../ui/blocks';
import { useDebounced } from '../ui/debounce';
import { formatDay } from '../ui/format';
import { ErrorText, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { imageUrl, ItemEventTypes } from '../ui/items';
import { JobStatus } from '../ui/jobStatus';
import { isBrowsableLibrary, useLibraries, useLibraryTypes } from '../ui/libraries';
import { keepScroll } from '../ui/scroll';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { adminContentKeys } from './adminContentKeys';
import { parseAdminContentSearch, sortBy, type AdminContentSearch, type AdminContentSort } from './adminContentSearch';
import { FixMatchDialog, titleOf, type Matched } from './FixMatchDialog';
import './metadata.css';

type AdminContentRow = components['schemas']['AdminContentRow'];

export const adminContentPageSize = 50;

/** Debounce of the title search before it goes into the URL and the query. */
const searchDelayMs = 300;

function Poster({ row }: { readonly row: AdminContentRow }) {
  const { baseUrl } = useServices();
  const [failed, setFailed] = useState(false);
  if (row.poster === null || failed) return <span className="admin-content-poster" aria-hidden="true" />;
  return <img className="admin-content-poster" src={imageUrl(baseUrl, row.poster.url, 160)} alt="" loading="lazy" onError={() => { setFailed(true); }} />;
}

function SortHeader({ column, label, search, onSort }: {
  readonly column: AdminContentSort;
  readonly label: string;
  readonly search: AdminContentSearch;
  readonly onSort: (next: AdminContentSearch) => void;
}) {
  const active = (search.sort ?? 'title') === column;
  const direction = active ? (search.desc === true ? 'descending' : 'ascending') : undefined;
  return (
    <th scope="col" aria-sort={direction ?? 'none'} className={`${column}-cell`}>
      <button type="button" className="sort" onClick={() => { onSort(sortBy(search, column)); }}>
        {label}
        {active && <span aria-hidden="true">{search.desc === true ? ' ↓' : ' ↑'}</span>}
      </button>
    </th>
  );
}

/**
 * Admin content overview `/admin/content` (D155 (8)): movies and shows of one library from `GET /admin/content` with the
 * title search, the filter "Unmatched only", sortable columns and page-number paging, all in the URL. A row click opens the
 * detail page, "Fix match" per row opens the fix-match dialog.
 */
export function AdminContentPage({ search }: { readonly search: AdminContentSearch }): ReactNode {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const navigate = useNavigate();
  const libraryId = useId();
  const searchId = useId();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const usable = libraries.data?.filter((l) => l.deletingAt === null && isBrowsableLibrary(l, types.data)) ?? [];
  const selected = usable.find((l) => l.id === search.library) ?? usable[0];
  const [term, setTerm] = useState(search.q ?? '');
  const debounced = useDebounced(term, searchDelayMs);
  const [open, setOpen] = useState<AdminContentRow | null>(null);
  const [matched, setMatched] = useState<Matched | null>(null);

  const go = useCallback(
    (next: Readonly<Record<string, unknown>> | AdminContentSearch) => void navigate({ to: '/admin/content', search: parseAdminContentSearch({ ...next }), replace: true, ...keepScroll }),
    [navigate],
  );
  // Only a new debounced term goes into the URL; a q changed by back/forward must not be overwritten by the old input.
  const sent = useRef(debounced);
  useEffect(() => {
    if (debounced === sent.current) return;
    sent.current = debounced;
    if (debounced.trim() !== (search.q ?? '').trim()) go({ ...search, q: debounced, page: undefined });
  }, [debounced, search, go]);

  const reload = useCallback(() => void queries.invalidateQueries({ queryKey: adminContentKeys.all }), [queries]);
  useServerEvent(ItemEventTypes.item, reload);
  useServerEvent(ItemEventTypes.itemMerged, reload);

  const page = search.page ?? 1;
  const params = {
    ...(selected === undefined ? {} : { libraryId: selected.id }),
    ...(search.q === undefined ? {} : { query: search.q }),
    ...(search.unmatched === true ? { unmatched: true } : {}),
    ...(search.sort === undefined ? {} : { sort: search.sort }),
    ...(search.desc === true ? { desc: true } : {}),
    page,
    pageSize: adminContentPageSize,
  };
  const content = useQuery({
    queryKey: adminContentKeys.page(params),
    enabled: selected !== undefined,
    placeholderData: keepPreviousData,
    queryFn: async () => unwrap(await api.GET('/api/v1/admin/content', { params: { query: params } })),
  });
  const rows = content.data?.items ?? [];
  const pages = content.data === undefined ? 1 : Math.max(1, Math.ceil(Number(content.data.total) / Number(content.data.pageSize)));

  const openRow = (row: AdminContentRow) => (event: MouseEvent<HTMLTableRowElement>) => {
    if (event.target instanceof Element && event.target.closest('a, button, input, select') !== null) return;
    void navigate({ to: '/item/$id', params: { id: row.id } });
  };

  return (
    <section>
      <PageHeader title={t('admin.content.title')} />
      <ErrorText error={libraries.error ?? content.error} />
      {libraries.data !== undefined && usable.length === 0 && <p>{t('admin.content.noLibraries')}</p>}
      {selected !== undefined && (
        <div className="admin-content-filters">
          <div className="field">
            <label htmlFor={libraryId}>{t('admin.content.library')}</label>
            <select id={libraryId} value={selected.id} onChange={(e) => { go({ ...search, library: e.target.value, page: undefined }); }}>
              {usable.map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor={searchId}>{t('admin.content.search')}</label>
            <input id={searchId} type="search" value={term} onChange={(e) => { setTerm(e.target.value); }} />
          </div>
          <label className="check">
            <input type="checkbox" checked={search.unmatched === true} onChange={(e) => { go({ ...search, unmatched: e.target.checked, page: undefined }); }} />
            {t('admin.content.unmatchedOnly')}
          </label>
        </div>
      )}
      {matched !== null && (
        <>
          <Notice>{t('admin.unmatched.matched', { title: matched.title })}</Notice>
          <JobStatus key={matched.jobId} id={matched.jobId} label={t('admin.unmatched.refreshJob')} />
        </>
      )}
      {content.isPending && selected !== undefined && (
        <Skeleton>
          <ListBones rows={5} />
        </Skeleton>
      )}
      {content.isSuccess && rows.length === 0 && <p>{search.unmatched === true && search.q === undefined ? t('admin.content.allMatched') : t('admin.content.none')}</p>}
      {rows.length > 0 && (
        <table className="admin-content-table" aria-label={t('admin.content.title')}>
          <thead>
            <tr>
              <th scope="col" className="poster-cell">
                <span className="sr-only">{t('admin.content.columns.poster')}</span>
              </th>
              <SortHeader column="title" label={t('admin.content.columns.title')} search={search} onSort={go} />
              <SortHeader column="year" label={t('admin.content.columns.year')} search={search} onSort={go} />
              <SortHeader column="matchState" label={t('admin.content.columns.matchState')} search={search} onSort={go} />
              <SortHeader column="catalogueId" label={t('admin.content.columns.catalogueId')} search={search} onSort={go} />
              <SortHeader column="addedAt" label={t('admin.content.columns.addedAt')} search={search} onSort={go} />
              <th scope="col">{t('admin.content.columns.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => (
              <tr key={row.id} onClick={openRow(row)}>
                <td className="poster-cell">
                  <Poster row={row} />
                </td>
                <th scope="row">
                  <Link to="/item/$id" params={{ id: row.id }}>
                    {row.title}
                  </Link>
                  <span className="hint"> · {t(`admin.unmatched.kinds.${row.kind}`)}</span>
                </th>
                <td className="year-cell">{row.year ?? '–'}</td>
                <td className="matchState-cell">{t(`admin.content.states.${row.matchState}`)}</td>
                <td className="tmdb-cell">{row.catalogueId ?? '–'}</td>
                <td className="added-cell">{formatDay(row.addedAt, i18n.language)}</td>
                <td className="actions">
                  <button
                    type="button"
                    aria-haspopup="dialog"
                    aria-label={t('admin.unmatched.fixFor', { title: titleOf(row) })}
                    onClick={() => {
                      setMatched(null);
                      setOpen(row);
                    }}
                  >
                    {t('admin.content.fix')}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {content.data !== undefined && pages > 1 && (
        <nav className="admin-content-pager" aria-label={t('admin.content.pages')}>
          <IconButton icon="previous" tipAlign="start" label={t('admin.content.previous')} disabled={page <= 1} onClick={() => { go({ ...search, page: page - 1 }); }} />
          <span>{t('admin.content.pageOf', { page, pages, total: content.data.total })}</span>
          <IconButton icon="next" label={t('admin.content.next')} disabled={page >= pages} onClick={() => { go({ ...search, page: page + 1 }); }} />
        </nav>
      )}
      {open !== null && (
        <FixMatchDialog
          item={open}
          onClose={() => { setOpen(null); }}
          onMatched={(m) => {
            setOpen(null);
            setMatched(m);
          }}
        />
      )}
    </section>
  );
}
