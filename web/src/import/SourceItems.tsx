import { useInfiniteQuery, useMutation, useQuery } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Notice } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import { JobStatus, useJobErrorText } from '../ui/jobStatus';
import {
  BatchMatchError,
  batchError,
  canMarkNoMatch,
  canRelease,
  confirmSuggestions,
  defaultFilter,
  eligibleResults,
  itemQuery,
  keepSelected,
  markNoMatch,
  matchedByValues,
  matchStatuses,
  maxBatch,
  targetLibraries,
  type BatchPlan,
  type ImportSourceItemPage,
  type ImportSourceItemView,
  type ItemFilter,
  type ManualMatchAssignment,
} from './matching';
import { importKeys, type ImportSourceView } from './model';
import { ImportProgressView, useImportProgress } from './Runs';

/** Titel mit Jahr, ohne Titel der Schlüssel der Quelle. */
function label(title: string | null, year: number | string | null, fallback: string): string {
  if (title === null || title === '') return fallback;
  return year === null ? title : `${title} (${String(year)})`;
}

/** Name eines Snugshelf-Items (Vorschlag, Treffer) aus `GET /items/{id}`, bis dahin die Id. */
function useItemName(id: string): string {
  const detail = useItemDetail(id);
  return detail.data === undefined ? id : label(detail.data.title, detail.data.year, id);
}

function ItemName({ id }: { readonly id: string }) {
  return <>{useItemName(id)}</>;
}

/** Ein Vorschlag mit „Bestätigen“: der Name kommt aus dem Item, die Schaltfläche nennt ihn. */
function Suggestion({ id, disabled, onPick }: { readonly id: string; readonly disabled: boolean; readonly onPick: (id: string) => void }) {
  const { t } = useTranslation();
  const name = useItemName(id);
  return (
    <li>
      <span>{name}</span>{' '}
      <button type="button" disabled={disabled} aria-label={t('admin.import.items.confirmFor', { name })} onClick={() => { onPick(id); }}>
        {t('admin.import.items.confirm')}
      </button>
    </li>
  );
}

/**
 * Zuordnung eines Quell-Items: Vorschläge (Titel + Jahr, D104, nur zur Bestätigung), Suche nach einem Item gleicher Art
 * in den abgebildeten Bibliotheken, „bewusst ohne Treffer“ und Lösen einer manuellen Zuordnung.
 */
function MatchPanel({
  source,
  row,
  busy,
  onAssign,
  onRelease,
  onClose,
}: {
  readonly source: ImportSourceView;
  readonly row: ImportSourceItemView;
  readonly busy: boolean;
  readonly onAssign: (itemId: string | null) => void;
  readonly onRelease: () => void;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const searchId = useId();
  const [draft, setDraft] = useState(row.title ?? '');
  const [term, setTerm] = useState<string | null>(null);
  const search = useQuery({
    queryKey: importKeys.itemSearch(term ?? ''),
    enabled: term !== null,
    retry: false,
    queryFn: async () => unwrap(await api.GET('/api/v1/search', { params: { query: { q: term ?? '', limit: 50 } } })),
  });
  const libraries = targetLibraries(source, row.sourceLibraryKey);
  const results = search.data === undefined ? [] : eligibleResults(search.data.items, row, libraries);
  const name = label(row.title, row.year, row.sourceItemKey);
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    const value = draft.trim();
    if (value.length >= 2) setTerm(value);
  };
  return (
    <section className="card import-match" aria-labelledby={`match-${row.id}`}>
      <h4 id={`match-${row.id}`}>{t('admin.import.items.matchTitle', { name })}</h4>
      {row.sourcePath !== null && <p className="hint">{t('admin.import.items.sourcePath', { path: row.sourcePath })}</p>}
      {libraries.size === 0 && <p className="import-warning">{t('admin.import.items.noLibrary')}</p>}
      {row.suggestions.length > 0 && (
        <>
          <h5>{t('admin.import.items.suggestions')}</h5>
          <p className="hint">{t('admin.import.items.suggestionsHint')}</p>
          <ul className="plain-list">
            {row.suggestions.map((id) => (
              <Suggestion key={id} id={id} disabled={busy} onPick={onAssign} />
            ))}
          </ul>
        </>
      )}
      <form className="toolbar" onSubmit={submit} aria-label={t('admin.import.items.search')}>
        <div className="field">
          <label htmlFor={searchId}>{t('admin.import.items.searchLabel')}</label>
          <input id={searchId} type="search" value={draft} minLength={2} maxLength={100} onChange={(e) => { setDraft(e.target.value); }} />
        </div>
        <button type="submit">{t('admin.import.items.searchSubmit')}</button>
      </form>
      <ErrorText error={search.error} />
      {search.data !== undefined && results.length === 0 && <p>{t('admin.import.items.noResults')}</p>}
      {results.length > 0 && (
        <ul className="plain-list" aria-label={t('admin.import.items.results')}>
          {results.map((r) => {
            const result = r.kind === 'episode' && r.showTitle !== null ? `${r.showTitle}: ${label(r.title, r.year, r.id)}` : label(r.title, r.year, r.id);
            return (
              <li key={r.id}>
                <span>{result}</span>{' '}
                <button type="button" disabled={busy} aria-label={t('admin.import.items.assignFor', { name: result })} onClick={() => { onAssign(r.id); }}>
                  {t('admin.import.items.assign')}
                </button>
              </li>
            );
          })}
        </ul>
      )}
      <div className="toolbar">
        {canMarkNoMatch(row) && (
          <button type="button" disabled={busy} onClick={() => { onAssign(null); }}>
            {t('admin.import.items.noMatch')}
          </button>
        )}
        {canRelease(row) && (
          <button type="button" disabled={busy} onClick={onRelease}>
            {t('admin.import.items.release')}
          </button>
        )}
        <button type="button" onClick={onClose}>
          {t('admin.import.items.closePanel')}
        </button>
      </div>
      <p className="hint">{t('admin.import.items.noMatchHint')}</p>
    </section>
  );
}

/** Status-Zelle: Status, Herkunft, Treffer, „Quelle geändert“ und ein Fehler der Sammel-Route. */
function StatusCell({ row, error }: { readonly row: ImportSourceItemView; readonly error: string | undefined }) {
  const { t } = useTranslation();
  const errorText = useJobErrorText();
  return (
    <td>
      {t(`admin.import.matchStatus.${row.status}`)} · {t(`admin.import.items.matchedByValues.${row.matchedBy}`)}
      {row.itemId !== null && (
        <p className="hint">
          {t('admin.import.items.matchedTo')} <ItemName id={row.itemId} />
        </p>
      )}
      {row.sourceChanged && <p className="import-warning">{t('admin.import.items.sourceChanged')}</p>}
      {row.missingSince !== null && <p className="hint">{t('admin.import.items.missing')}</p>}
      {error !== undefined && <p className="error">{errorText(error)}</p>}
    </td>
  );
}

/**
 * Quell-Items einer Quelle mit manueller Zuordnung (IMPORT „Manuelle Zuordnung“, D49, D104): Filter nach Status und
 * Herkunft, Seiten per Cursor, Mehrfachauswahl über die Sammel-Route (höchstens {@link maxBatch}). Jede Änderung läuft
 * als Job `import-rematch`, Fortschritt über `import-progress` (ohne Lauf) und den Job; nach dem Ende lädt die Seite
 * alles unter `['import']` neu.
 */
export function SourceItems({ source }: { readonly source: ImportSourceView }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const ids = { status: useId(), matchedBy: useId() };
  const [filter, setFilter] = useState<ItemFilter>(defaultFilter);
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [open, setOpen] = useState<string | null>(null);
  const [job, setJob] = useState<{ readonly id: string; readonly skipped: number } | null>(null);
  const progress = useImportProgress(source.id);
  const list = useInfiniteQuery({
    queryKey: importKeys.items(source.id, filter.status, filter.matchedBy),
    initialPageParam: null as string | null,
    getNextPageParam: (last: ImportSourceItemPage) => last.next,
    queryFn: async ({ pageParam }): Promise<ImportSourceItemPage> =>
      unwrap(await api.GET('/api/v1/import/sources/{id}/items', { params: { path: { id: source.id }, query: itemQuery(filter, pageParam) } })),
  });
  const rows = list.data?.pages.flatMap((p) => p.items) ?? [];
  const current = keepSelected(selected, rows);
  const chosen = rows.filter((r) => current.has(r.id));
  const started = (jobId: string, skipped = 0) => {
    setJob({ id: jobId, skipped });
    setSelected(new Set());
    setOpen(null);
  };
  const single = useMutation({
    mutationFn: async ({ sourceItemId, itemId }: ManualMatchAssignment) =>
      unwrap(await api.PUT('/api/v1/import/sources/{id}/items/{sourceItemId}/match', { params: { path: { id: source.id, sourceItemId } }, body: { itemId } })),
    onMutate: () => { setJob(null); },
    onSuccess: (accepted) => { started(accepted.jobId); },
  });
  const release = useMutation({
    mutationFn: async (sourceItemId: string) =>
      unwrap(await api.DELETE('/api/v1/import/sources/{id}/items/{sourceItemId}/match', { params: { path: { id: source.id, sourceItemId } } })),
    onMutate: () => { setJob(null); },
    onSuccess: (accepted) => { started(accepted.jobId); },
  });
  const batch = useMutation({
    mutationFn: async (plan: BatchPlan) => {
      const result = await api.POST('/api/v1/import/sources/{id}/items/match', { params: { path: { id: source.id } }, body: { items: plan.items } });
      if (result.error !== undefined || !result.response.ok) throw batchError(result.response.status, result.error);
      return { jobId: result.data.jobId, skipped: plan.skipped };
    },
    onMutate: () => { setJob(null); },
    onSuccess: (accepted) => { started(accepted.jobId, accepted.skipped); },
  });
  const busy = single.isPending || release.isPending || batch.isPending;
  const error = single.error ?? release.error ?? batch.error;
  const entryErrors = new Map(batch.error instanceof BatchMatchError ? batch.error.errors.map((e) => [e.sourceItemId, e.code] as const) : []);
  const toggle = (id: string) => {
    const next = new Set(current);
    if (next.has(id)) next.delete(id);
    else if (next.size < maxBatch) next.add(id);
    setSelected(next);
  };
  const pageIds = rows.map((r) => r.id);
  const allOnPage = pageIds.length > 0 && pageIds.every((id) => current.has(id));
  const toggleAll = () => {
    setSelected(allOnPage ? new Set() : new Set(pageIds.slice(0, maxBatch)));
  };
  const runBatch = (plan: BatchPlan) => {
    if (plan.items.length > 0) batch.mutate(plan);
  };
  const changeFilter = (next: ItemFilter) => {
    setFilter(next);
    setSelected(new Set());
    setOpen(null);
  };
  const live = job === null ? undefined : progress.get(job.id);
  const openRow = rows.find((r) => r.id === open);
  const suggestionPlan = confirmSuggestions(chosen);
  const noMatchPlan = markNoMatch(chosen);
  return (
    <section aria-labelledby={`items-${source.id}`}>
      <h3 id={`items-${source.id}`}>{t('admin.import.items.title')}</h3>
      <p className="hint">{t('admin.import.items.intro')}</p>
      <div className="card toolbar" role="group" aria-label={t('admin.import.items.filter')}>
        <div className="field">
          <label htmlFor={ids.status}>{t('admin.import.items.status')}</label>
          <select id={ids.status} value={filter.status} onChange={(e) => { changeFilter({ ...filter, status: e.target.value as ItemFilter['status'] }); }}>
            <option value="">{t('admin.import.items.all')}</option>
            {matchStatuses.map((s) => (
              <option key={s} value={s}>
                {t(`admin.import.matchStatus.${s}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={ids.matchedBy}>{t('admin.import.items.matchedBy')}</label>
          <select id={ids.matchedBy} value={filter.matchedBy} onChange={(e) => { changeFilter({ ...filter, matchedBy: e.target.value as ItemFilter['matchedBy'] }); }}>
            <option value="">{t('admin.import.items.all')}</option>
            {matchedByValues.map((m) => (
              <option key={m} value={m}>
                {t(`admin.import.items.matchedByValues.${m}`)}
              </option>
            ))}
          </select>
        </div>
      </div>
      {job !== null && (
        <>
          <Notice>{t('admin.import.items.started')}</Notice>
          {job.skipped > 0 && <p className="hint">{t('admin.import.items.batchSkipped', { count: job.skipped })}</p>}
          <JobStatus key={job.id} id={job.id} label={t('jobs.kinds.import-rematch')} />
          {live !== undefined && <ImportProgressView progress={live} />}
        </>
      )}
      <ErrorText error={error} />
      <ErrorText error={list.error} />
      {list.data !== undefined && rows.length === 0 && <p>{t('admin.import.items.none')}</p>}
      {rows.length > 0 && (
        <>
          <div className="toolbar" role="group" aria-label={t('admin.import.items.selection')}>
            <span role="status">{t('admin.import.items.selected', { count: current.size })}</span>
            <button type="button" disabled={busy || suggestionPlan.items.length === 0} onClick={() => { runBatch(suggestionPlan); }}>
              {t('admin.import.items.confirmSelected')}
            </button>
            <button type="button" disabled={busy || noMatchPlan.items.length === 0} onClick={() => { runBatch(noMatchPlan); }}>
              {t('admin.import.items.noMatchSelected')}
            </button>
            {current.size >= maxBatch && <span className="hint">{t('admin.import.items.batchLimit', { count: maxBatch })}</span>}
          </div>
          <table aria-label={t('admin.import.items.title')}>
            <thead>
              <tr>
                <th scope="col">
                  <input type="checkbox" checked={allOnPage} onChange={toggleAll} aria-label={t('admin.import.items.selectAll')} />
                </th>
                <th scope="col">{t('admin.import.report.title')}</th>
                <th scope="col">{t('admin.import.report.kind')}</th>
                <th scope="col">{t('admin.import.items.status')}</th>
                <th scope="col">{t('admin.import.items.suggestions')}</th>
                <th scope="col">{t('admin.import.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => {
                const name = label(row.title, row.year, row.sourceItemKey);
                return (
                  <tr key={row.id} aria-current={row.id === open ? 'true' : undefined}>
                    <td>
                      <input
                        type="checkbox"
                        checked={current.has(row.id)}
                        disabled={!current.has(row.id) && current.size >= maxBatch}
                        onChange={() => { toggle(row.id); }}
                        aria-label={t('admin.import.items.selectFor', { name })}
                      />
                    </td>
                    <th scope="row">{name}</th>
                    <td>{t(`admin.import.kinds.${row.kind}`, { defaultValue: row.kind })}</td>
                    <StatusCell row={row} error={entryErrors.get(row.id)} />
                    <td>{row.suggestions.length}</td>
                    <td>
                      <button
                        type="button"
                        aria-expanded={row.id === open}
                        aria-label={t(row.id === open ? 'admin.import.items.closeFor' : 'admin.import.items.matchFor', { name })}
                        onClick={() => { setOpen(row.id === open ? null : row.id); }}
                      >
                        {row.id === open ? t('admin.import.items.closePanel') : t('admin.import.items.match')}
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
          {list.hasNextPage && (
            <button type="button" disabled={list.isFetchingNextPage} onClick={() => { void list.fetchNextPage(); }}>
              {t('admin.import.items.more')}
            </button>
          )}
        </>
      )}
      {openRow !== undefined && (
        <MatchPanel
          key={openRow.id}
          source={source}
          row={openRow}
          busy={busy}
          onAssign={(itemId) => { single.mutate({ sourceItemId: openRow.id, itemId }); }}
          onRelease={() => { release.mutate(openRow.id); }}
          onClose={() => { setOpen(null); }}
        />
      )}
    </section>
  );
}
