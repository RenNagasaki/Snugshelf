import { unwrap } from '../api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { formatDate, formatGigabytes } from '../ui/format';
import { JobStatus } from '../ui/jobStatus';
import { Confirm } from './Dialogs';
import { cleanupKeys } from './keys';
import { listLimit, toNumber, type CleanupRuleView, type CleanupRunView } from './model';
import { useRules } from './RuleList';
import { PageHeader } from '../ui/blocks';

function useRuns() {
  const { api } = useServices();
  return useQuery({
    queryKey: cleanupKeys.runs(undefined, listLimit),
    queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/runs', { params: { query: { limit: listLimit } } })),
  });
}

/** Dauer in ganzen Minuten bzw. Sekunden, `–` ohne Ende. */
export function runDuration(run: Pick<CleanupRunView, 'startedAt' | 'finishedAt'>): string {
  if (run.finishedAt == null) return '–';
  const seconds = Math.max(0, Math.round((new Date(run.finishedAt).getTime() - new Date(run.startedAt).getTime()) / 1000));
  return seconds < 60 ? `${String(seconds)} s` : `${String(Math.round(seconds / 60))} min`;
}

function useRunLabels(rules: readonly CleanupRuleView[] | undefined) {
  const { t } = useTranslation();
  return (run: CleanupRunView) => {
    const rule = run.ruleId === null ? undefined : rules?.find((r) => r.id === run.ruleId);
    return rule?.name ?? t(`admin.cleanup.runs.triggers.${run.trigger}`);
  };
}

/** `/admin/cleanup/runs`: angehaltene Läufe oben mit Freigeben/Verwerfen, darunter alle (neueste zuerst). */
export function RunsPage() {
  const { t, i18n } = useTranslation();
  const runs = useRuns();
  const rules = useRules();
  const label = useRunLabels(rules.data);
  const paused = (runs.data ?? []).filter((r) => r.state === 'paused');
  return (
    <section aria-labelledby="cleanup-runs-title">
      <PageHeader id="cleanup-runs-title" title={t('admin.cleanup.runs.title')} />
      <ErrorText error={runs.error} />
      {paused.length > 0 && (
        <section className="card" aria-labelledby="cleanup-paused">
          <h3 id="cleanup-paused">{t('admin.cleanup.runs.pausedTitle')}</h3>
          <ul className="plain-list">
            {paused.map((run) => (
              <li key={run.id}>
                <PausedRun run={run} label={label(run)} />
              </li>
            ))}
          </ul>
        </section>
      )}
      {runs.isSuccess && runs.data.length === 0 && <p>{t('admin.cleanup.runs.empty')}</p>}
      {runs.isSuccess && runs.data.length > 0 && (
        <table>
          <caption className="sr-only">{t('admin.cleanup.runs.title')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.cleanup.runs.started')}</th>
              <th scope="col">{t('admin.cleanup.runs.rule')}</th>
              <th scope="col">{t('admin.cleanup.runs.mode')}</th>
              <th scope="col">{t('admin.cleanup.runs.state')}</th>
              <th scope="col">{t('admin.cleanup.runs.matched')}</th>
              <th scope="col">{t('admin.cleanup.runs.items')}</th>
              <th scope="col">{t('admin.cleanup.runs.bytes')}</th>
              <th scope="col">{t('admin.cleanup.runs.duration')}</th>
            </tr>
          </thead>
          <tbody>
            {runs.data.map((run) => (
              <tr key={run.id}>
                <th scope="row">
                  <Link to="/admin/cleanup/runs/$id" params={{ id: run.id }}>
                    {formatDate(run.startedAt, i18n.language)}
                  </Link>
                </th>
                <td>{label(run)}</td>
                <td>{run.dryRun ? t('admin.cleanup.rules.dryRun') : t('admin.cleanup.runs.live')}</td>
                <td>
                  {t(`admin.cleanup.runs.states.${run.state}`)}
                  {run.pausedReason !== null && ` (${t(`admin.cleanup.runs.pausedReasons.${run.pausedReason}`)})`}
                </td>
                <td>{toNumber(run.matched)}</td>
                <td>{toNumber(run.items)}</td>
                <td>{formatGigabytes(run.bytes, i18n.language)}</td>
                <td>{runDuration(run)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {runs.data?.length === listLimit && <p className="hint">{t('admin.cleanup.truncated')}</p>}
    </section>
  );
}

/** Angehaltener Lauf: Grund (Grenze mit Zählern, Restore) und Freigeben/Verwerfen mit Bestätigung im UI. */
export function PausedRun({ run, label }: { readonly run: CleanupRunView; readonly label: string }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const [confirm, setConfirm] = useState<'approve' | 'discard' | null>(null);
  const decide = useMutation({
    mutationFn: async (what: 'approve' | 'discard') =>
      what === 'approve'
        ? unwrap(await api.POST('/api/v1/cleanup/runs/{id}/approve', { params: { path: { id: run.id } } }))
        : unwrap(await api.POST('/api/v1/cleanup/runs/{id}/discard', { params: { path: { id: run.id } } })),
    onSuccess: (view) => {
      setConfirm(null);
      client.setQueryData(cleanupKeys.run(view.id), view);
      void client.invalidateQueries({ queryKey: cleanupKeys.runsPrefix });
    },
    onError: () => {
      setConfirm(null);
    },
  });
  const reason =
    run.pausedReason === 'limits'
      ? t('admin.cleanup.runs.limitsReached', { count: toNumber(run.items), size: formatGigabytes(run.bytes, i18n.language) })
      : run.pausedReason === 'restore'
        ? t('errors.cleanup.restore_paused')
        : t('admin.cleanup.runs.states.paused');
  return (
    <div>
      <p>
        <Link to="/admin/cleanup/runs/$id" params={{ id: run.id }}>
          {label} · {formatDate(run.startedAt, i18n.language)}
        </Link>
        : {reason}
      </p>
      {confirm === null ? (
        <div className="actions">
          <button type="button" onClick={() => { setConfirm('approve'); }}>
            {t('admin.cleanup.runs.approve')}
          </button>
          <button type="button" className="danger" onClick={() => { setConfirm('discard'); }}>
            {t('admin.cleanup.runs.discard')}
          </button>
        </div>
      ) : (
        <Confirm
          confirmLabel={t(`admin.cleanup.runs.${confirm}`)}
          busy={decide.isPending}
          onConfirm={() => { decide.mutate(confirm); }}
          onCancel={() => { setConfirm(null); }}
        >
          {t(`admin.cleanup.runs.${confirm}Question`)}
        </Confirm>
      )}
      <ErrorText error={decide.error} />
    </div>
  );
}

/** `/admin/cleanup/runs/$id`: Zähler, bei DryRun die Treffer, Job-Status (z. B. `cleanup.run_discarded` als Fehler des Jobs). */
export function RunDetailPage({ id }: { readonly id: string }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const run = useQuery({
    queryKey: cleanupKeys.run(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/runs/{id}', { params: { path: { id } } })),
  });
  const rules = useRules();
  const label = useRunLabels(rules.data);
  const data = run.data;
  return (
    <section aria-labelledby="cleanup-run-title">
      <PageHeader id="cleanup-run-title" title={data === undefined ? t('admin.cleanup.runs.detail') : t('admin.cleanup.runs.detailOf', { name: label(data) })} />
      <ErrorText error={run.error} />
      {data !== undefined && (
        <>
          {data.state === 'paused' && <PausedRun run={data} label={label(data)} />}
          <dl className="facts">
            <dt>{t('admin.cleanup.runs.started')}</dt>
            <dd>{formatDate(data.startedAt, i18n.language)}</dd>
            <dt>{t('admin.cleanup.runs.finished')}</dt>
            <dd>{formatDate(data.finishedAt, i18n.language)}</dd>
            <dt>{t('admin.cleanup.runs.trigger')}</dt>
            <dd>{t(`admin.cleanup.runs.triggers.${data.trigger}`)}</dd>
            <dt>{t('admin.cleanup.runs.mode')}</dt>
            <dd>{data.dryRun ? t('admin.cleanup.rules.dryRun') : t('admin.cleanup.runs.live')}</dd>
            <dt>{t('admin.cleanup.runs.state')}</dt>
            <dd>{t(`admin.cleanup.runs.states.${data.state}`)}</dd>
            <dt>{t('admin.cleanup.runs.matched')}</dt>
            <dd>{toNumber(data.matched)}</dd>
            <dt>{t('admin.cleanup.runs.items')}</dt>
            <dd>{toNumber(data.items)}</dd>
            <dt>{t('admin.cleanup.runs.bytes')}</dt>
            <dd>{formatGigabytes(data.bytes, i18n.language)}</dd>
            <dt>{t('admin.cleanup.runs.duration')}</dt>
            <dd>{runDuration(data)}</dd>
          </dl>
          {data.jobId !== null && (
            <>
              <JobStatus key={data.jobId} id={data.jobId} label={t('admin.cleanup.runs.job')} />
              <p>
                <Link to="/admin/jobs">{t('admin.cleanup.runs.allJobs')}</Link>
              </p>
            </>
          )}
          {data.dryRun && (
            <table>
              <caption>{t('admin.cleanup.runs.runItems')}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('admin.cleanup.candidates.item')}</th>
                  <th scope="col">{t('admin.cleanup.runs.bytes')}</th>
                  <th scope="col">{t('admin.cleanup.editor.action')}</th>
                </tr>
              </thead>
              <tbody>
                {(data.runItems ?? []).map((item) => (
                  <tr key={`${item.itemId}:${item.mediaVersionId ?? ''}`}>
                    <th scope="row">
                      <Link to="/item/$id" params={{ id: item.itemId }}>
                        {item.title}
                      </Link>
                    </th>
                    <td>{formatGigabytes(item.bytes, i18n.language)}</td>
                    <td>{t(`admin.cleanup.actions.${item.action ?? 'notifyOnly'}`)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}
    </section>
  );
}
