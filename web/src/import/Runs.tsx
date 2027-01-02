import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { ProgressBar } from '../ui/blocks';
import { formatDate } from '../ui/format';
import { ErrorText, Notice } from '../ui/forms';
import { JobStatus } from '../ui/jobStatus';
import {
  importKeys,
  importProgressEvent,
  latestExecutedRunId,
  parseImportProgress,
  type ImportProgress,
  type ImportSourceView,
} from './model';
import { RunReport } from './Report';
import { IconButton } from '../ui/IconButton';

/**
 * Letzter Stand je Job aus dem Event `import-progress` (nur Admins) für eine Quelle. Events anderer Quellen und
 * Neuabgleiche ohne Quelle fallen weg.
 */
export function useImportProgress(sourceId: string): ReadonlyMap<string, ImportProgress> {
  const [byJob, setByJob] = useState<ReadonlyMap<string, ImportProgress>>(new Map());
  useServerEvent(
    importProgressEvent,
    useCallback(
      (event: ServerEvent) => {
        const progress = parseImportProgress(event.data);
        if (progress?.importSourceId !== sourceId) return;
        setByJob((old) => new Map(old).set(progress.jobId, progress));
      },
      [sourceId],
    ),
  );
  return byJob;
}

/** Phase, Fortschrittsbalken und Zähler eines Laufs. */
export function ImportProgressView({ progress }: { readonly progress: ImportProgress }) {
  const { t, i18n } = useTranslation();
  const percent = Math.round(progress.progress * 100);
  const format = new Intl.NumberFormat(i18n.language);
  const counters = Object.entries(progress.counters).sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return (
    <div className="import-progress" role="status">
      <span>{t(`admin.import.phases.${progress.phase}`, { defaultValue: progress.phase })}</span>
      <ProgressBar percent={percent} label={t('admin.import.progress')} />
      <span>{percent} %</span>
      {counters.length > 0 && (
        <ul className="job-result">
          {counters.map(([name, value]) => (
            <li key={name}>
              {t(`jobs.result.${name}`, { defaultValue: name })}: {format.format(value)}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/**
 * Läufe einer Quelle: starten (DryRun Standard), Fortschritt live, Liste ohne Bericht, Bericht erst beim Öffnen (R-M7).
 * Kein Abbrechen (D94).
 */
export function ImportRuns({ source }: { readonly source: ImportSourceView }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const dryRunId = useId();
  const [dryRun, setDryRun] = useState(true);
  const watchlistId = useId();
  const [watchlist, setWatchlist] = useState(true);
  const [startedJob, setStartedJob] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const progress = useImportProgress(source.id);
  const runs = useQuery({
    queryKey: importKeys.runs(source.id),
    queryFn: async () => unwrap(await api.GET('/api/v1/import/runs', { params: { query: { importSourceId: source.id } } })),
  });
  // Für Namen der Accounts im Bericht (Lese-Lücken). Archivierte Quellen antworten 409, dann bleibt die Liste leer.
  const accounts = useQuery({
    queryKey: importKeys.accounts(source.id),
    enabled: source.archivedAt === null && source.typeAvailable,
    queryFn: async () => unwrap(await api.GET('/api/v1/import/sources/{id}/accounts', { params: { path: { id: source.id } } })),
  });
  const start = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/import/runs', { body: { importSourceId: source.id, dryRun, watchlist } })),
    onMutate: () => {
      setStartedJob(null);
    },
    onSuccess: (accepted) => {
      setStartedJob(accepted.jobId);
      void queries.invalidateQueries({ queryKey: importKeys.runs(source.id) });
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    start.mutate();
  };
  const archived = source.archivedAt !== null;
  const latestExecuted = latestExecutedRunId(runs.data ?? []);
  const startedProgress = startedJob === null ? undefined : progress.get(startedJob);
  return (
    <section aria-labelledby={`runs-${source.id}`}>
      <h3 id={`runs-${source.id}`}>{t('admin.import.runs')}</h3>
      {!archived && (
        <form className="card toolbar" onSubmit={submit} aria-label={t('admin.import.startRun')}>
          <div className="choice">
            <input id={dryRunId} type="checkbox" checked={dryRun} onChange={(e) => { setDryRun(e.target.checked); }} />
            <label htmlFor={dryRunId}>{t('admin.import.dryRun')}</label>
          </div>
          <div className="choice">
            <input id={watchlistId} type="checkbox" checked={watchlist} onChange={(e) => { setWatchlist(e.target.checked); }} />
            <label htmlFor={watchlistId}>{t('admin.import.watchlist')}</label>
          </div>
          <button type="submit" disabled={start.isPending || !source.typeAvailable}>
            {dryRun ? t('admin.import.startDryRun') : t('admin.import.startRun')}
          </button>
          {!dryRun && <p className="hint">{t('admin.import.executeHint')}</p>}
        </form>
      )}
      <ErrorText error={start.error} />
      {startedJob !== null && (
        <>
          <Notice>{dryRun ? t('admin.import.dryRunStarted') : t('admin.import.runStarted')}</Notice>
          <JobStatus key={startedJob} id={startedJob} label={t('jobs.kinds.import-run')} />
          {startedProgress !== undefined && <ImportProgressView progress={startedProgress} />}
        </>
      )}
      <ErrorText error={runs.error} />
      {runs.data?.length === 0 && <p>{t('admin.import.noRuns')}</p>}
      {runs.data !== undefined && runs.data.length > 0 && (
        <table aria-label={t('admin.import.runs')}>
          <thead>
            <tr>
              <th scope="col">{t('admin.import.started')}</th>
              <th scope="col">{t('admin.import.mode')}</th>
              <th scope="col">{t('admin.import.trigger')}</th>
              <th scope="col">{t('admin.import.status')}</th>
              <th scope="col">{t('admin.import.finished')}</th>
              <th scope="col">{t('admin.import.report.heading')}</th>
            </tr>
          </thead>
          <tbody>
            {runs.data.map((run) => {
              const live = run.jobId === null || run.jobId === startedJob ? undefined : progress.get(run.jobId);
              const started = formatDate(run.startedAt, i18n.language);
              return (
                <tr key={run.id}>
                  <th scope="row">{started}</th>
                  <td>{run.dryRun ? t('admin.import.modeDryRun') : t('admin.import.modeExecute')}</td>
                  <td>{t(`admin.import.triggers.${run.trigger}`)}</td>
                  <td>
                    <span className={`job-state import-run-${run.status}`}>{t(`admin.import.runStatus.${run.status}`)}</span>
                    {run.status === 'running' && live !== undefined && <ImportProgressView progress={live} />}
                  </td>
                  <td>{formatDate(run.finishedAt, i18n.language)}</td>
                  <td className="actions">
                    <IconButton icon={open === run.id ? 'chevronUp' : 'chevronDown'} label={t(open === run.id ? 'admin.import.closeReportFor' : 'admin.import.openReportFor', { date: started })} aria-expanded={open === run.id} onClick={() => { setOpen(open === run.id ? null : run.id); }} />
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      {open !== null && <RunReport key={open} runId={open} latestExecutedId={latestExecuted} accounts={accounts.data ?? []} />}
    </section>
  );
}
