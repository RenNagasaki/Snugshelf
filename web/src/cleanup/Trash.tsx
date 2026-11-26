import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { formatDate, formatGigabytes } from '../ui/format';
import { JobStatus } from '../ui/jobStatus';
import { Confirm } from './Dialogs';
import { cleanupKeys } from './keys';
import { listLimit, unwrapCleanup, type TrashEntryView } from './model';

/**
 * `/admin/cleanup/trash`: Dateien im Papierkorb (mit „auch erledigte“ = `includeDone`). Pfade nur als Anzeige, nie als
 * Eingabe (Dateizugriff nur über IDs). Ohne Cursor (M-8): genau 500 Zeilen heißt gekürzt.
 */
export function TrashPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const [includeDone, setIncludeDone] = useState(false);
  const trash = useQuery({
    queryKey: cleanupKeys.trash(includeDone),
    queryFn: async () => unwrapCleanup(await api.GET('/api/v1/cleanup/trash', { params: { query: { includeDone, limit: listLimit } } })),
  });
  return (
    <section aria-labelledby="cleanup-trash-title">
      <h2 id="cleanup-trash-title">{t('admin.cleanup.trash.title')}</h2>
      <label className="choice">
        <input type="checkbox" checked={includeDone} onChange={(e) => { setIncludeDone(e.target.checked); }} /> {t('admin.cleanup.trash.includeDone')}
      </label>
      <ErrorText error={trash.error} />
      {trash.isSuccess && trash.data.length === 0 && <p>{t('admin.cleanup.trash.empty')}</p>}
      {trash.isSuccess && trash.data.length > 0 && (
        <table>
          <caption>{t('admin.cleanup.trash.title')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.cleanup.candidates.item')}</th>
              <th scope="col">{t('admin.cleanup.trash.originalPath')}</th>
              <th scope="col">{t('admin.cleanup.runs.bytes')}</th>
              <th scope="col">{t('admin.cleanup.trash.deletedAt')}</th>
              <th scope="col">{t('admin.cleanup.trash.done')}</th>
              <th scope="col">{t('admin.cleanup.candidates.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {trash.data.map((entry) => (
              <TrashRow key={entry.id} entry={entry} />
            ))}
          </tbody>
        </table>
      )}
      {trash.data?.length === listLimit && <p className="hint">{t('admin.cleanup.truncated')}</p>}
    </section>
  );
}

function TrashRow({ entry }: { readonly entry: TrashEntryView }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const [asking, setAsking] = useState(false);
  const [jobId, setJobId] = useState<string | null>(null);
  const refresh = () => {
    void client.invalidateQueries({ queryKey: ['cleanup', 'trash'] });
  };
  const restore = useMutation({
    mutationFn: async () => unwrapCleanup(await api.POST('/api/v1/cleanup/trash/{id}/restore', { params: { path: { id: entry.id } } })),
    onSuccess: refresh,
  });
  const purge = useMutation({
    mutationFn: async () => unwrapCleanup(await api.DELETE('/api/v1/cleanup/trash/{id}', { params: { path: { id: entry.id } } })),
    onSuccess: (job) => {
      setAsking(false);
      setJobId(job.jobId);
      refresh();
    },
    onError: () => {
      setAsking(false);
    },
  });
  const done = entry.restoredAt !== null || entry.purgedAt !== null;
  return (
    <tr>
      <th scope="row">{entry.title}</th>
      <td>
        <code>{entry.originalPath}</code>
      </td>
      <td>{formatGigabytes(entry.size, i18n.language)}</td>
      <td>{formatDate(entry.deletedAt, i18n.language)}</td>
      <td>
        {entry.restoredAt !== null && t('admin.cleanup.trash.restoredAt', { date: formatDate(entry.restoredAt, i18n.language) })}
        {entry.purgedAt !== null && t('admin.cleanup.trash.purgedAt', { date: formatDate(entry.purgedAt, i18n.language) })}
      </td>
      <td>
        {!done &&
          jobId === null &&
          (asking ? (
            <Confirm confirmLabel={t('admin.cleanup.trash.purge')} busy={purge.isPending} onConfirm={() => { purge.mutate(); }} onCancel={() => { setAsking(false); }}>
              {t('admin.cleanup.trash.purgeQuestion', { title: entry.title })}
            </Confirm>
          ) : (
            <div className="actions">
              <button type="button" disabled={restore.isPending} onClick={() => { restore.mutate(); }}>
                {t('admin.cleanup.trash.restoreOf', { title: entry.title })}
              </button>
              <button type="button" className="danger" onClick={() => { setAsking(true); }}>
                {t('admin.cleanup.trash.purgeOf', { title: entry.title })}
              </button>
            </div>
          ))}
        {jobId !== null && <JobStatus key={jobId} id={jobId} label={t('admin.cleanup.trash.purgeJob')} />}
        <ErrorText error={restore.error ?? purge.error} />
      </td>
    </tr>
  );
}
