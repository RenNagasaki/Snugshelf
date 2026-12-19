import { unwrap } from '../api/client';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { formatDate, formatGigabytes } from '../ui/format';
import { JobStatus } from '../ui/jobStatus';
import { Confirm } from './Dialogs';
import { cleanupKeys } from './keys';
import { type TrashEntryView } from './model';
import { MoreButton, pageSize, useCursorList } from './paging';
import { PageHeader } from '../ui/blocks';

/**
 * `/admin/cleanup/trash`: Dateien im Papierkorb (mit „auch erledigte“ = `includeDone`). Pfade nur als Anzeige, nie als
 * Eingabe (Dateizugriff nur über IDs). Cursor wie bei den Kandidaten.
 */
export function TrashPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const [includeDone, setIncludeDone] = useState(false);
  const { query: trash, items } = useCursorList(cleanupKeys.trash(includeDone), async (cursor, signal) =>
    unwrap(await api.GET('/api/v1/cleanup/trash', { params: { query: { includeDone, limit: pageSize, ...(cursor === null ? {} : { cursor }) } }, signal })),
  );
  return (
    <section aria-labelledby="cleanup-trash-title">
      <PageHeader id="cleanup-trash-title" title={t('admin.cleanup.trash.title')} />
      <label className="choice">
        <input type="checkbox" checked={includeDone} onChange={(e) => { setIncludeDone(e.target.checked); }} /> {t('admin.cleanup.trash.includeDone')}
      </label>
      <ErrorText error={trash.error} />
      {trash.isSuccess && items.length === 0 && <p>{t('admin.cleanup.trash.empty')}</p>}
      {items.length > 0 && (
        <table>
          <caption className="sr-only">{t('admin.cleanup.trash.title')}</caption>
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
            {items.map((entry) => (
              <TrashRow key={entry.id} entry={entry} />
            ))}
          </tbody>
        </table>
      )}
      <MoreButton query={trash} />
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
    mutationFn: async () => unwrap(await api.POST('/api/v1/cleanup/trash/{id}/restore', { params: { path: { id: entry.id } } })),
    onSuccess: refresh,
  });
  const purge = useMutation({
    mutationFn: async () => unwrap(await api.DELETE('/api/v1/cleanup/trash/{id}', { params: { path: { id: entry.id } } })),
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
              <IconButton icon="restore" tipAlign="end" label={t('admin.cleanup.trash.restoreOf', { title: entry.title })} disabled={restore.isPending} onClick={() => { restore.mutate(); }} />
              <IconButton icon="trash" tone="danger" tipAlign="end" label={t('admin.cleanup.trash.purgeOf', { title: entry.title })} onClick={() => { setAsking(true); }} />
            </div>
          ))}
        {jobId !== null && <JobStatus key={jobId} id={jobId} label={t('admin.cleanup.trash.purgeJob')} />}
        <ErrorText error={restore.error ?? purge.error} />
      </td>
    </tr>
  );
}
