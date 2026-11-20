import { useQuery } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import { EventTypes } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { newerJob, parseJobEvent, progressPercent, resultEntries, type JobView } from './jobs';
import './admin.css';

/** Ruft handler für jedes SSE-Event `job` mit lesbarem Inhalt (nur Admins bekommen es). */
export function useJobEvents(handler: (job: JobView) => void): void {
  useServerEvent(
    EventTypes.job,
    useCallback(
      (event: ServerEvent) => {
        const job = parseJobEvent(event.data);
        if (job !== null) handler(job);
      },
      [handler],
    ),
  );
}

/**
 * Stand eines Jobs: einmal `GET /jobs/{id}`, danach live über SSE. Der Aufrufer setzt `key={id}`, damit ein neuer Job
 * mit leerem Stand beginnt.
 */
export function useJob(id: string): JobView | null {
  const { api } = useServices();
  const [live, setLive] = useState<JobView | null>(null);
  const fetched = useQuery({
    queryKey: ['jobs', 'one', id],
    queryFn: async () => unwrap(await api.GET('/api/v1/jobs/{id}', { params: { path: { id } } })),
  });
  useJobEvents(
    useCallback(
      (job: JobView) => {
        if (job.id === id) setLive((previous) => newerJob(previous, job));
      },
      [id],
    ),
  );
  return newerJob(fetched.data ?? null, live);
}

/** Text eines Fehlercodes aus `Job.Error` (`errors.<code>`, sonst der Code selbst). */
export function useJobErrorText(): (code: string) => string {
  const { t } = useTranslation();
  return (code) => t(`errors.${code}`, { defaultValue: code });
}

/** Zustand, Fortschritt, Fehler und Zähler eines Jobs (Aufgaben-Seite und Einzel-Status). */
export function JobDetails({ job }: { readonly job: JobView }) {
  const { t, i18n } = useTranslation();
  const errorText = useJobErrorText();
  const percent = progressPercent(job.progress);
  const results = resultEntries(job.result, i18n.language);
  return (
    <>
      <span className={`job-state job-${job.state}`}>{t(`admin.jobs.states.${job.state}`)}</span>
      {job.state === 'running' && percent !== null && (
        <progress max={100} value={percent} aria-label={t('admin.jobs.progressOf', { kind: t(`jobs.kinds.${job.kind}`, { defaultValue: job.kind }) })}>
          {percent} %
        </progress>
      )}
      {job.error !== null && <span className="error">{errorText(job.error)}</span>}
      {results.length > 0 && (
        <ul className="job-result">
          {results.map(([key, value]) => (
            <li key={key}>
              {t(`jobs.result.${key}`, { defaultValue: key })}: {value}
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

/** Live-Status eines einzelnen Jobs, z. B. nach „Scan starten“ (role=status, damit Screenreader die Änderung hören). */
export function JobStatus({ id, label }: { readonly id: string; readonly label: string }) {
  const job = useJob(id);
  return (
    <p className="job-status" role="status">
      {label}: {job === null ? '…' : <JobDetails job={job} />}
    </p>
  );
}
