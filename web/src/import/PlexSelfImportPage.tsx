import { useMutation, useQuery } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { PageHeader } from '../ui/blocks';
import { ErrorText, Notice } from '../ui/forms';
import { selfImportParts, selfImportResultKeys, type SelfImportPart, type SelfImportServerView } from './model';
import { useSelfImport } from './useSelfImport';

const sourceType = 'plex';

/** Poll interval of the PIN and the job (the PIN lives 15 minutes, plex.tv limits how often it may be asked). */
export const selfImportPollMs = 2000;

/**
 * Own Plex data `/account/plex` (D155 (h), (p)): sign in at plex.tv with a PIN, pick a server, import the chosen parts
 * into the own account. Without a configured server only the to-watch shelf; the token stays on the server.
 */
export function PlexSelfImportPage() {
  const { t } = useTranslation();
  const { available, error } = useSelfImport(sourceType);
  return (
    <div className="settings-page">
      <PageHeader title={t('selfImport.title')} />
      <ErrorText error={error} />
      {available === false ? (
        <div className="card">
          <p>{t('selfImport.unavailable')}</p>
        </div>
      ) : (
        <p className="hint">{t('selfImport.intro')}</p>
      )}
      {available === true && <PlexSelfImport />}
    </div>
  );
}

function PlexSelfImport() {
  const { t } = useTranslation();
  const { api } = useServices();
  const [session, setSession] = useState<{ readonly id: string; readonly name: string | null } | null>(null);
  const pin = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/self-import/{type}/pins', { params: { path: { type: sourceType } } })),
    onSuccess: (created) => {
      window.open(created.authUrl, '_blank', 'noopener');
    },
  });
  const pinId = session === null ? pin.data?.pinId : undefined;
  const status = useQuery({
    queryKey: ['self-import', sourceType, 'pin', pinId],
    enabled: pinId !== undefined,
    retry: false,
    refetchInterval: (query) => (query.state.data?.state === 'pending' ? selfImportPollMs : false),
    queryFn: async () => {
      const result = unwrap(await api.GET('/api/v1/self-import/{type}/pins/{pinId}', { params: { path: { type: sourceType, pinId: pinId ?? '' } } }));
      if (result.state === 'signedIn' && result.session !== null) setSession({ id: result.session, name: result.accountName });
      return result;
    },
  });
  const forget = useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.DELETE('/api/v1/self-import/{type}/sessions/{session}', { params: { path: { type: sourceType, session: id } } }));
    },
    onSettled: () => {
      setSession(null);
      pin.reset();
    },
  });

  return (
    <>
      {session === null ? (
        <div className="card">
          <h2>{t('selfImport.signInTitle')}</h2>
          <p className="hint">{t('selfImport.signInHint')}</p>
          <button type="button" disabled={pin.isPending || status.data?.state === 'pending'} onClick={() => { pin.mutate(); }}>
            {t('selfImport.signIn')}
          </button>
          <ErrorText error={pin.error ?? status.error} />
          {pin.data !== undefined && status.data?.state !== 'expired' && (
            <p>
              {t('selfImport.waiting')}{' '}
              <a href={pin.data.authUrl} target="_blank" rel="noopener noreferrer">
                {t('selfImport.openPlex')}
              </a>
            </p>
          )}
          {status.data?.state === 'expired' && <p className="error">{t('selfImport.pinExpired')}</p>}
        </div>
      ) : (
        <SignedIn session={session.id} name={session.name} onSignOut={() => { forget.mutate(session.id); }} onExpired={() => { setSession(null); pin.reset(); }} />
      )}
    </>
  );
}

function SignedIn({
  session,
  name,
  onSignOut,
  onExpired,
}: {
  readonly session: string;
  readonly name: string | null;
  readonly onSignOut: () => void;
  readonly onExpired: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const formId = useId();
  const servers = useQuery({
    queryKey: ['self-import', sourceType, 'servers', session],
    retry: false,
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/self-import/{type}/sessions/{session}/servers', { params: { path: { type: sourceType, session } } })),
  });
  const [machine, setMachine] = useState('');
  const [parts, setParts] = useState<ReadonlySet<SelfImportPart>>(new Set(['watchlist']));
  const chosen: SelfImportServerView | undefined = servers.data?.find((s) => s.machineIdentifier === machine);
  const serverParts = chosen?.configured === true;
  const effective = selfImportParts.filter((p) => parts.has(p) && (p === 'watchlist' || serverParts));
  const start = useMutation({
    mutationFn: async () =>
      unwrap(await api.POST('/api/v1/self-import/{type}/jobs', {
        params: { path: { type: sourceType } },
        body: { session, parts: effective, machineIdentifier: serverParts ? machine : null },
      })),
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    start.mutate();
  };
  return (
    <>
      <div className="card">
        <p>{t('selfImport.signedInAs', { name: name ?? '–' })}</p>
        <button type="button" onClick={onSignOut}>
          {t('selfImport.signOut')}
        </button>
      </div>
      {start.data === undefined ? (
        <form className="card" onSubmit={submit} aria-labelledby={`${formId}-title`}>
          <h2 id={`${formId}-title`}>{t('selfImport.chooseTitle')}</h2>
          <ErrorText error={servers.error} />
          <fieldset>
            <legend>{t('selfImport.server')}</legend>
            <label className="choice">
              <input type="radio" name={`${formId}-server`} checked={machine === ''} onChange={() => { setMachine(''); }} />
              {t('selfImport.noServer')}
            </label>
            {servers.data?.map((server) => (
              <label key={server.machineIdentifier} className="choice">
                <input type="radio" name={`${formId}-server`} checked={machine === server.machineIdentifier} onChange={() => { setMachine(server.machineIdentifier); }} />
                {server.name}
                {!server.configured && <span className="hint"> {t('selfImport.notConfigured')}</span>}
              </label>
            ))}
          </fieldset>
          {chosen !== undefined && !chosen.configured && <p className="hint">{t('selfImport.notConfiguredHint')}</p>}
          <fieldset>
            <legend>{t('selfImport.parts')}</legend>
            {selfImportParts.map((part) => (
              <label key={part} className="choice">
                <input
                  type="checkbox"
                  checked={parts.has(part) && (part === 'watchlist' || serverParts)}
                  disabled={part !== 'watchlist' && !serverParts}
                  onChange={(e) => {
                    const next = new Set(parts);
                    if (e.target.checked) next.add(part);
                    else next.delete(part);
                    setParts(next);
                  }}
                />
                {t(`selfImport.partNames.${part}`)}
              </label>
            ))}
          </fieldset>
          <ErrorText error={start.error} />
          <button type="submit" disabled={start.isPending || effective.length === 0}>
            {t('selfImport.start')}
          </button>
        </form>
      ) : (
        <SelfImportJob jobId={start.data.jobId} onExpired={onExpired} />
      )}
    </>
  );
}

function SelfImportJob({ jobId, onExpired }: { readonly jobId: string; readonly onExpired: () => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const job = useQuery({
    queryKey: ['self-import', 'job', jobId],
    refetchInterval: (query) => (query.state.data === undefined || ['queued', 'running'].includes(query.state.data.state) ? selfImportPollMs : false),
    queryFn: async () => unwrap(await api.GET('/api/v1/self-import/jobs/{jobId}', { params: { path: { jobId } } })),
  });
  const data = job.data;
  const failed = data?.state === 'failed' || data?.state === 'interrupted';
  return (
    <div className="card" role="status">
      <ErrorText error={job.error} />
      {data !== undefined && !failed && data.state !== 'succeeded' && <p>{t('selfImport.running')}</p>}
      {data?.state === 'succeeded' && (
        <>
          <Notice>{t('selfImport.done')}</Notice>
          <ul>
            {selfImportResultKeys
              .filter((key) => data.result[key] !== undefined)
              .map((key) => (
                <li key={key}>{t(`selfImport.result.${key}`, { count: data.result[key] })}</li>
              ))}
          </ul>
        </>
      )}
      {failed && (
        <>
          <p className="error">{t(`errors.${data.errorCode ?? 'jobs.unexpected'}`, { defaultValue: t('selfImport.failed') })}</p>
          <button type="button" onClick={onExpired}>
            {t('selfImport.signInAgain')}
          </button>
        </>
      )}
    </div>
  );
}
