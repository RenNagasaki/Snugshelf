import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText, Field } from '../ui/forms';
import { JobStatus } from '../ui/jobStatus';
import { importKeys, type ImportSourceView } from './model';
import { errorCode } from './SourceForms';

/** Archivieren (D44): Bestätigung im UI, danach bleiben Historie, Pfad-Mapping und Zuordnung. */
export function ArchiveSource({ source }: { readonly source: ImportSourceView }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  const archive = useMutation({
    mutationFn: async () => unwrap(await api.DELETE('/api/v1/import/sources/{id}', { params: { path: { id: source.id } } })),
    onSuccess: () => {
      setConfirming(false);
      void queries.invalidateQueries({ queryKey: importKeys.all });
    },
  });
  return (
    <div className="card">
      <h4>{t('admin.import.archive')}</h4>
      <p className="hint">{t('admin.import.archiveHint')}</p>
      <ErrorText error={archive.error} />
      {confirming ? (
        <span className="confirm">
          <button type="button" className="danger" disabled={archive.isPending} onClick={() => { archive.mutate(); }}>
            {t('admin.import.confirmArchive', { name: source.name })}
          </button>
          <button type="button" onClick={() => { setConfirming(false); }}>
            {t('actions.cancel')}
          </button>
        </span>
      ) : (
        <button type="button" className="danger" onClick={() => { setConfirming(true); }}>
          {t('admin.import.archive')}
        </button>
      )}
    </div>
  );
}

/**
 * Endgültig löschen (`DELETE …?purge=true`, Job `import-purge`, D44). Der Bestätigungstext sagt, dass gematchte
 * Import-Events danach an keinem Neuabgleich mehr teilnehmen.
 */
export function PurgeSource({ source }: { readonly source: ImportSourceView }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const [confirming, setConfirming] = useState(false);
  const [jobId, setJobId] = useState<string | null>(null);
  const purge = useMutation({
    mutationFn: async () => {
      const result = await api.DELETE('/api/v1/import/sources/{id}', { params: { path: { id: source.id }, query: { purge: true } } });
      return unwrap(result);
    },
    onSuccess: (accepted) => {
      setConfirming(false);
      setJobId(accepted?.jobId ?? null);
    },
  });
  return (
    <div className="card">
      <h4>{t('admin.import.purge')}</h4>
      {confirming ? (
        <div role="alert">
          <p>{t('admin.import.purgeConfirmText')}</p>
          <span className="confirm">
            <button type="button" className="danger" disabled={purge.isPending} onClick={() => { purge.mutate(); }}>
              {t('admin.import.confirmPurge', { name: source.name })}
            </button>
            <button type="button" onClick={() => { setConfirming(false); }}>
              {t('actions.cancel')}
            </button>
          </span>
        </div>
      ) : (
        <button type="button" className="danger" onClick={() => { setConfirming(true); }}>
          {t('admin.import.purge')}
        </button>
      )}
      <ErrorText error={purge.error} />
      {jobId !== null && <JobStatus key={jobId} id={jobId} label={t('admin.import.purgeJob', { name: source.name })} />}
    </div>
  );
}

/**
 * Reaktivieren (D46): neue URL, Token erst nach `import.token_required` (sonst gilt die Token-Datei des Servers),
 * `acceptNewInstance` nach Rückfrage bei `import.source_instance_mismatch`.
 */
export function ReactivateSource({ source, onDone }: { readonly source: ImportSourceView; readonly onDone: (saved: ImportSourceView) => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [url, setUrl] = useState('');
  const [token, setToken] = useState('');
  const [needsToken, setNeedsToken] = useState(false);
  const [mismatch, setMismatch] = useState(false);
  const reactivate = useMutation({
    mutationFn: async (acceptNewInstance: boolean) =>
      unwrap(
        await api.POST('/api/v1/import/sources/{id}/reactivate', {
          params: { path: { id: source.id } },
          body: { url: url.trim(), token: token.trim() === '' ? null : token.trim(), acceptNewInstance },
        }),
      ),
    onMutate: () => {
      setMismatch(false);
    },
    onSuccess: (saved) => {
      void queries.invalidateQueries({ queryKey: importKeys.all });
      onDone(saved);
    },
    onError: (error) => {
      const code = errorCode(error);
      if (code === 'import.token_required') setNeedsToken(true);
      if (code === 'import.source_instance_mismatch') setMismatch(true);
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    reactivate.mutate(false);
  };
  const title = t('admin.import.reactivateTitle', { name: source.name });
  return (
    <form className="card" onSubmit={submit} aria-label={title}>
      <h4>{title}</h4>
      <p className="hint">{t('admin.import.reactivateHint')}</p>
      <Field label={t('admin.import.url')} value={url} required type="url" onChange={(e) => { setUrl(e.target.value); }} />
      {needsToken && <Field label={t('admin.import.token')} value={token} required type="password" autoComplete="off" onChange={(e) => { setToken(e.target.value); }} />}
      {mismatch ? (
        <div className="confirm" role="alert">
          <p>{t('errors.import.source_instance_mismatch')}</p>
          <button type="button" className="danger" onClick={() => { reactivate.mutate(true); }}>
            {t('admin.import.acceptNewInstance')}
          </button>
          <button type="button" onClick={() => { setMismatch(false); }}>
            {t('actions.cancel')}
          </button>
        </div>
      ) : (
        <ErrorText error={reactivate.error} />
      )}
      <div className="actions">
        <button type="submit" disabled={reactivate.isPending}>
          {t('admin.import.reactivate')}
        </button>
      </div>
    </form>
  );
}
