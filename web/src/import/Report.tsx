import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { formatDate } from '../ui/format';
import { ErrorText, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useLibraries } from '../ui/libraries';
import { useUsers } from '../ui/users';
import {
  canConfirmBaseline,
  formatRatio,
  importKeys,
  num,
  reportAccountName,
  reportLibraryName,
  unmatchedRatioLimit,
  unmatchedReasons,
  type ImportAccountView,
  type ImportRunReport,
  type ImportRunView,
} from './model';
import { ListBones, Skeleton } from '../ui/Skeleton';

/** `GET /import/runs/{id}` mit Bericht (JSON; dieselbe Route liefert mit `format=csv` die CSV, `useCsvDownload`). */
function useRun(id: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: importKeys.run(id),
    queryFn: async (): Promise<ImportRunView> => {
      // Die Route nennt JSON und text/csv; ohne format=csv antwortet sie immer mit JSON.
      const run = unwrap(await api.GET('/api/v1/import/runs/{id}', { params: { path: { id } } }));
      if (typeof run === 'string') throw new TypeError('getImportRun answered with CSV without format=csv');
      return run;
    },
  });
}

/** CSV des Berichts (alle ungematchten Items) über den angemeldeten Client, dann als Datei speichern. */
function useCsvDownload(id: string) {
  const { api } = useServices();
  return useMutation({
    mutationFn: async () => {
      const result = await api.GET('/api/v1/import/runs/{id}', { params: { path: { id }, query: { format: 'csv' } }, parseAs: 'blob' });
      const blob = unwrap(result);
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = `import-run-${id}.csv`;
      document.body.append(link);
      link.click();
      link.remove();
      URL.revokeObjectURL(url);
    },
  });
}

function count(value: number | string, locale: string): string {
  return new Intl.NumberFormat(locale).format(num(value));
}

/** Hinweise des Berichts: Baseline, Lese-Lücken, „Quelle zurückgesetzt?“, Plays ohne Quell-Item. */
function ReportNotes({ report, accounts }: { readonly report: ImportRunReport; readonly accounts: readonly ImportAccountView[] }) {
  const { t, i18n } = useTranslation();
  const unavailable = new Set(report.accountsUnavailable);
  return (
    <>
      {report.sourceResetSuspected && <p className="import-warning" role="alert">{t('admin.import.report.sourceReset')}</p>}
      {num(report.playsWithoutSourceItem) > 0 && (
        <p className="hint">{t('admin.import.report.playsWithoutSourceItem', { count: num(report.playsWithoutSourceItem), formatted: count(report.playsWithoutSourceItem, i18n.language) })}</p>
      )}
      {num(report.missingSourceItems) > 0 && (
        <p className="hint">{t('admin.import.report.missingSourceItems', { count: num(report.missingSourceItems), formatted: count(report.missingSourceItems, i18n.language) })}</p>
      )}
      {report.baselineSet && <Notice>{t('admin.import.report.baselineSet')}</Notice>}
      {report.accountsWithReadGaps.length > 0 && (
        <>
          <p>{t('admin.import.report.readGaps')}</p>
          <ul>
            {report.accountsWithReadGaps.map((key) => (
              <li key={key}>
                {reportAccountName(report, key, accounts)}
                {unavailable.has(key) ? ` – ${t('admin.import.accessHints.unavailable')}` : ` – ${t('admin.import.accessHints.historyOnly')}`}
              </li>
            ))}
          </ul>
        </>
      )}
      {report.accountsUnavailable.length > 0 && <p className="hint">{t('admin.import.report.unavailableNoConfirm')}</p>}
    </>
  );
}

function UserTable({ report }: { readonly report: ImportRunReport }) {
  const { t, i18n } = useTranslation();
  const users = useUsers();
  const userName = new Map(users.data?.map((u) => [u.id, u.name]));
  if (report.users.length === 0) return <p>{t('admin.import.report.noUsers')}</p>;
  const columns = ['imported', 'unchanged', 'unmatched', 'conflicts', 'plays', 'parkedPlays'] as const;
  return (
    <table aria-label={t('admin.import.report.users')}>
      <thead>
        <tr>
          <th scope="col">{t('admin.import.user')}</th>
          <th scope="col">{t('admin.import.account')}</th>
          {columns.map((c) => (
            <th key={c} scope="col">
              {t(`admin.import.report.columns.${c}`)}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {report.users.map((u) => (
          <tr key={`${u.sourceAccountKey}-${u.userId}`}>
            <th scope="row">{userName.get(u.userId) ?? u.userId}</th>
            <td>{reportAccountName(report, u.sourceAccountKey)}</td>
            {columns.map((c) => (
              <td key={c}>{count(u[c], i18n.language)}</td>
            ))}
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function LibraryTable({ report }: { readonly report: ImportRunReport }) {
  const { t, i18n } = useTranslation();
  const libraries = useLibraries();
  const libraryName = new Map(libraries.data?.map((l) => [l.id, l.name]));
  if (report.libraries.length === 0) return null;
  return (
    <table aria-label={t('admin.import.report.libraries')}>
      <thead>
        <tr>
          <th scope="col">{t('admin.import.report.sourceLibrary')}</th>
          <th scope="col">{t('admin.import.report.library')}</th>
          <th scope="col">{t('admin.import.report.columns.items')}</th>
          <th scope="col">{t('admin.import.report.columns.unmatched')}</th>
          <th scope="col">{t('admin.import.report.columns.conflicts')}</th>
          <th scope="col">{t('admin.import.report.columns.ratio')}</th>
        </tr>
      </thead>
      <tbody>
        {report.libraries.map((l) => {
          const high = num(l.unmatchedRatio) >= unmatchedRatioLimit;
          return (
            <tr key={l.sourceLibraryKey}>
              <th scope="row">{l.sourceLibraryName ?? l.sourceLibraryKey}</th>
              <td>{l.libraryId === null ? '–' : (libraryName.get(l.libraryId) ?? l.libraryId)}</td>
              <td>{count(l.items, i18n.language)}</td>
              <td>{count(l.unmatched, i18n.language)}</td>
              <td>{count(l.conflicts, i18n.language)}</td>
              <td className={high ? 'import-ratio-high' : undefined}>
                {formatRatio(l.unmatchedRatio, i18n.language)}
                {high && <span className="hint"> ({t('admin.import.report.ratioHigh')})</span>}
              </td>
            </tr>
          );
        })}
      </tbody>
    </table>
  );
}

/** Liste `unmatchedItems` mit Grund (`noMatch`, `multiple`, `orderingMismatch`). Zuordnen von Hand unter „Quell-Items“ (`SourceItems.tsx`). */
function UnmatchedTable({ report }: { readonly report: ImportRunReport }) {
  const { t } = useTranslation();
  const reason = (r: string) => ((unmatchedReasons as readonly string[]).includes(r) ? t(`admin.import.report.reasons.${r}`) : r);
  if (report.unmatchedItems.length === 0) return <p>{t('admin.import.report.noUnmatched')}</p>;
  return (
    <>
      {report.unmatchedItemsTruncated && <p className="hint">{t('admin.import.report.truncated', { count: report.unmatchedItems.length })}</p>}
      <p className="hint">{t('admin.import.report.fixMatch')}</p>
      <table aria-label={t('admin.import.report.unmatched')}>
        <thead>
          <tr>
            <th scope="col">{t('admin.import.report.title')}</th>
            <th scope="col">{t('admin.import.report.year')}</th>
            <th scope="col">{t('admin.import.report.kind')}</th>
            <th scope="col">{t('admin.import.report.sourceLibrary')}</th>
            <th scope="col">{t('admin.import.report.status')}</th>
            <th scope="col">{t('admin.import.report.reason')}</th>
            <th scope="col">{t('admin.import.report.candidates')}</th>
          </tr>
        </thead>
        <tbody>
          {report.unmatchedItems.map((item) => (
            <tr key={`${item.sourceLibraryKey}-${item.sourceItemKey}`}>
              <th scope="row">{item.title ?? item.sourceItemKey}</th>
              <td>{item.year ?? '–'}</td>
              <td>{t(`admin.import.kinds.${item.kind}`, { defaultValue: item.kind })}</td>
              <td>{reportLibraryName(report, item.sourceLibraryKey)}</td>
              <td>{t(`admin.import.matchStatus.${item.status}`)}</td>
              <td>{reason(item.reason)}</td>
              <td>{item.candidates.length}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  );
}

/** Merkregal step of the run (D155 (h)); `watchlist: null` = the step did not run. */
function WatchlistSection({ report, accounts }: { readonly report: ImportRunReport; readonly accounts: readonly ImportAccountView[] }) {
  const { t, i18n } = useTranslation();
  const watchlist = report.watchlist;
  if (watchlist === null || watchlist === undefined) return null;
  const columns = ['onShelf', 'wishes', 'unchanged', 'skippedCount'] as const;
  return (
    <>
      <h5>{t('admin.import.report.watchlist.heading')}</h5>
      {watchlist.error !== null && (
        <p className="import-warning" role="alert">
          {t('admin.import.report.watchlist.stopped', { reason: t(`errors.${watchlist.error}`, { defaultValue: watchlist.error }) })}
        </p>
      )}
      <table aria-label={t('admin.import.report.watchlist.heading')}>
        <thead>
          <tr>
            {columns.map((c) => (
              <th key={c} scope="col">
                {t(`admin.import.report.watchlist.columns.${c}`)}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          <tr>
            {columns.map((c) => (
              <td key={c}>{count(watchlist[c], i18n.language)}</td>
            ))}
          </tr>
        </tbody>
      </table>
      {watchlist.privateAccounts.length > 0 && (
        <>
          <p>{t('admin.import.report.watchlist.private')}</p>
          <ul>
            {watchlist.privateAccounts.map((key) => (
              <li key={key}>{reportAccountName(report, key, accounts)}</li>
            ))}
          </ul>
        </>
      )}
      {watchlist.skipped.length > 0 && (
        <>
          {num(watchlist.skippedCount) > watchlist.skipped.length && (
            <p className="hint">
              {t('admin.import.report.watchlist.truncated', { count: watchlist.skipped.length, total: count(watchlist.skippedCount, i18n.language) })}
            </p>
          )}
          <table aria-label={t('admin.import.report.watchlist.skipped')}>
            <thead>
              <tr>
                <th scope="col">{t('admin.import.report.title')}</th>
                <th scope="col">{t('admin.import.report.year')}</th>
                <th scope="col">{t('admin.import.report.kind')}</th>
                <th scope="col">{t('admin.import.account')}</th>
              </tr>
            </thead>
            <tbody>
              {watchlist.skipped.map((entry, index) => (
                // Two accounts may skip the same title; the position keeps the rows apart.
                <tr key={`${entry.sourceAccountKey}-${String(index)}`}>
                  <th scope="row">{entry.title}</th>
                  <td>{entry.year ?? '–'}</td>
                  <td>{t(`admin.import.kinds.${entry.kind}`)}</td>
                  <td>{reportAccountName(report, entry.sourceAccountKey, accounts)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}
    </>
  );
}

/** Bestätigen der Lese-Lücken (`confirm-baseline`, D19, D95), nur am jüngsten ausgeführten Lauf. */
function ConfirmBaseline({ run }: { readonly run: ImportRunView }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  const confirm = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/import/runs/{id}/confirm-baseline', { params: { path: { id: run.id } } })),
    onSuccess: () => {
      setConfirming(false);
      void queries.invalidateQueries({ queryKey: importKeys.run(run.id) });
    },
  });
  const libraries = useLibraries();
  const libraryName = new Map(libraries.data?.map((l) => [l.id, l.name]));
  return (
    <div className="card">
      <p>{t('admin.import.report.confirmHint')}</p>
      {confirming ? (
        <span className="confirm">
          <button type="button" className="danger" disabled={confirm.isPending} onClick={() => { confirm.mutate(); }}>
            {t('admin.import.report.confirmSubmit')}
          </button>
          <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { setConfirming(false); }} />
        </span>
      ) : (
        <button type="button" onClick={() => { setConfirming(true); }}>
          {t('admin.import.report.confirm')}
        </button>
      )}
      <ErrorText error={confirm.error} />
      {confirm.data !== undefined && (
        <Notice>
          {t('admin.import.report.confirmed', {
            libraries: confirm.data
              .map((b) => `${libraryName.get(b.libraryId) ?? b.libraryId} (${formatDate(b.historyBaselineAt, i18n.language)})`)
              .join(', '),
          })}
        </Notice>
      )}
    </div>
  );
}

/** Bericht eines Laufs: erst beim Öffnen geladen (R-M7), dazu CSV-Download. */
export function RunReport({
  runId,
  latestExecutedId,
  accounts,
}: {
  readonly runId: string;
  readonly latestExecutedId: string | null;
  readonly accounts: readonly ImportAccountView[];
}) {
  const { t } = useTranslation();
  const run = useRun(runId);
  const csv = useCsvDownload(runId);
  const report = run.data?.report ?? null;
  return (
    <section className="card wide-card" aria-labelledby={`report-${runId}`}>
      <h4 id={`report-${runId}`}>{t('admin.import.report.heading')}</h4>
      <ErrorText error={run.error} />
      {run.isPending && (
        <Skeleton>
          <ListBones rows={3} />
        </Skeleton>
      )}
      {run.data !== undefined && report === null && <p>{t('admin.import.report.none')}</p>}
      {run.data !== undefined && report !== null && (
        <>
          <ReportNotes report={report} accounts={accounts} />
          {canConfirmBaseline(run.data, latestExecutedId) && <ConfirmBaseline run={run.data} />}
          <h5>{t('admin.import.report.users')}</h5>
          <UserTable report={report} />
          <h5>{t('admin.import.report.libraries')}</h5>
          <LibraryTable report={report} />
          <h5>{t('admin.import.report.unmatched')}</h5>
          <UnmatchedTable report={report} />
          <WatchlistSection report={report} accounts={accounts} />
          <IconButton icon="download" tipAlign="start" label={t('admin.import.report.csv')} disabled={csv.isPending} onClick={() => { csv.mutate(); }} />
          <ErrorText error={csv.error} />
        </>
      )}
    </section>
  );
}
