import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { formatDate } from '../ui/format';
import { ErrorText, Notice } from '../ui/forms';
import { JobDetails, useJobEvents } from '../ui/jobStatus';
import { jobStates, perLibraryJobKinds, startableJobKinds, upsertJob, type JobState, type JobView } from '../ui/jobs';
import { useLibraries } from '../ui/libraries';
import { PageHeader } from '../ui/blocks';

const listKey = ['jobs', 'list'] as const;

/** Aufgaben (ARCHITECTURE §8, D58, D65): Liste mit Filter, live über SSE `job`, Starten von Hand. */
export function AdminJobsPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const ids = { state: useId(), kind: useId(), library: useId() };
  const [state, setState] = useState<JobState | ''>('');
  const [kind, setKind] = useState<string>(startableJobKinds[0]);
  const [library, setLibrary] = useState('');
  const [started, setStarted] = useState<{ kind: string; count: number } | null>(null);
  const libraries = useLibraries();
  const jobs = useQuery({
    queryKey: [...listKey, state],
    queryFn: async () => unwrap(await api.GET('/api/v1/jobs', { params: { query: state === '' ? {} : { state } } })),
  });
  // Live: jedes Event in jede geladene Liste einsortieren, je nach deren Filter.
  useJobEvents(
    useCallback(
      (job: JobView) => {
        // Neue Bibliothek seit dem Laden: Namen für die Ziel-Spalte nachladen.
        const known = queries.getQueryData<{ id: string }[]>(['libraries']);
        if (job.targetType === 'Library' && known !== undefined && !known.some((l) => l.id === job.targetId)) {
          void queries.invalidateQueries({ queryKey: ['libraries'], exact: true });
        }
        for (const query of queries.getQueryCache().findAll({ queryKey: listKey })) {
          const filter = query.queryKey[2] as JobState | '' | undefined;
          queries.setQueryData<JobView[]>(query.queryKey, (old) =>
            old === undefined ? old : upsertJob(old, job, filter === '' || filter === undefined ? undefined : filter),
          );
        }
      },
      [queries],
    ),
  );
  const start = useMutation({
    mutationFn: async (request: { kind: string; libraryId: string | null }) => unwrap(await api.POST('/api/v1/jobs', { body: request })),
    onMutate: () => {
      setStarted(null);
    },
    onSuccess: (result, request) => {
      setStarted({ kind: request.kind, count: result.jobIds.length });
      void queries.invalidateQueries({ queryKey: listKey });
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    start.mutate({ kind, libraryId: perLibraryJobKinds.has(kind) && library !== '' ? library : null });
  };
  const kindText = (k: string) => t(`jobs.kinds.${k}`, { defaultValue: k });
  const libraryName = new Map(libraries.data?.map((l) => [l.id, l.name]));
  const target = (job: JobView) => {
    if (job.targetType === null) return '–';
    const name = job.targetId === null ? undefined : libraryName.get(job.targetId);
    const type = t(`admin.jobs.targets.${job.targetType}`, { defaultValue: job.targetType });
    return name !== undefined && job.targetType === 'Library' ? `${type}: ${name}` : `${type} ${job.targetId?.slice(0, 8) ?? ''}`;
  };
  return (
    <section>
      <PageHeader title={t('admin.jobs.title')} />
      <form className="card toolbar" onSubmit={submit}>
        <div className="field">
          <label htmlFor={ids.kind}>{t('admin.jobs.startKind')}</label>
          <select id={ids.kind} value={kind} onChange={(e) => { setKind(e.target.value); }}>
            {startableJobKinds.map((k) => (
              <option key={k} value={k}>
                {kindText(k)}
              </option>
            ))}
          </select>
        </div>
        {perLibraryJobKinds.has(kind) && (
          <div className="field">
            <label htmlFor={ids.library}>{t('admin.jobs.library')}</label>
            <select id={ids.library} value={library} onChange={(e) => { setLibrary(e.target.value); }}>
              <option value="">{t('admin.jobs.allLibraries')}</option>
              {libraries.data?.filter((l) => l.deletingAt === null).map((l) => (
                <option key={l.id} value={l.id}>
                  {l.name}
                </option>
              ))}
            </select>
          </div>
        )}
        <button type="submit" disabled={start.isPending}>
          {t('admin.jobs.start')}
        </button>
        {kind === 'trickplay' && library === '' && <p className="hint">{t('admin.jobs.trickplayAllHint')}</p>}
      </form>
      {started !== null && <Notice>{t('admin.jobs.started', { kind: kindText(started.kind), count: started.count })}</Notice>}
      <ErrorText error={start.error ?? jobs.error} />
      <div className="field">
        <label htmlFor={ids.state}>{t('admin.jobs.filter')}</label>
        <select
          id={ids.state}
          value={state}
          onChange={(e) => {
            const value = e.target.value;
            setState(jobStates.find((s) => s === value) ?? '');
          }}
        >
          <option value="">{t('admin.jobs.allStates')}</option>
          {jobStates.map((s) => (
            <option key={s} value={s}>
              {t(`admin.jobs.states.${s}`)}
            </option>
          ))}
        </select>
      </div>
      {jobs.data?.length === 0 && <p>{t('admin.jobs.none')}</p>}
      {jobs.data !== undefined && jobs.data.length > 0 && (
        <table aria-label={t('admin.jobs.title')}>
          <thead>
            <tr>
              <th scope="col">{t('admin.jobs.kind')}</th>
              <th scope="col">{t('admin.jobs.target')}</th>
              <th scope="col">{t('admin.jobs.state')}</th>
              <th scope="col">{t('admin.jobs.created')}</th>
              <th scope="col">{t('admin.jobs.finished')}</th>
            </tr>
          </thead>
          <tbody>
            {jobs.data.map((job) => (
              <tr key={job.id}>
                <th scope="row">{kindText(job.kind)}</th>
                <td>{target(job)}</td>
                <td className="job-status">
                  <JobDetails job={job} />
                </td>
                <td>{formatDate(job.createdAt, i18n.language)}</td>
                <td>{formatDate(job.finishedAt, i18n.language)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  );
}
