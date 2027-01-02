import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import { AccountMapping } from '../import/Accounts';
import { importKeys, sourceTypes, type ImportSourceView } from '../import/model';
import { SourceItems } from '../import/SourceItems';
import { ImportRuns } from '../import/Runs';
import { ArchiveSource, PurgeSource, ReactivateSource } from '../import/SourceActions';
import { SourceCreateForm, SourceSettings } from '../import/SourceForms';
import '../import/import.css';
import { formatDate } from '../ui/format';
import { ErrorText, Notice } from '../ui/forms';
import { useJobEvents } from '../ui/jobStatus';
import { isFinished, type JobView } from '../ui/jobs';
import { PageHeader } from '../ui/blocks';
import { IconButton } from '../ui/IconButton';

/** Jobs des Bereichs, nach deren Ende Quellen und Läufe neu geladen werden. */
const importJobKinds: ReadonlySet<string> = new Set(['import-run', 'import-purge', 'import-rematch']);

function SourceDetail({ source, onSaved }: { readonly source: ImportSourceView; readonly onSaved: (saved: ImportSourceView) => void }) {
  const archived = source.archivedAt !== null;
  return (
    <div className="import-detail">
      <SourceSettings key={`${source.id}-${source.archivedAt ?? ''}`} source={source} onSaved={onSaved} />
      {archived ? (
        <>
          <ReactivateSource source={source} onDone={onSaved} />
          <PurgeSource source={source} />
        </>
      ) : (
        <>
          {source.typeAvailable && <AccountMapping source={source} />}
          <ArchiveSource source={source} />
        </>
      )}
      <ImportRuns source={source} />
      <SourceItems source={source} />
    </div>
  );
}

/**
 * Admin „Import“ `/admin/import` (Bereich `import`, M3.5, IMPORT „Ablauf“): Quellen, Account- und
 * Bibliotheks-Zuordnung, Läufe mit Bericht (CSV) und Fortschritt über das Event `import-progress`.
 */
export function AdminImportPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [creating, setCreating] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const sources = useQuery({ queryKey: importKeys.sources, staleTime: 0, queryFn: async () => unwrap(await api.GET('/api/v1/import/sources')) });
  const available = useQuery({
    queryKey: importKeys.sourceTypes,
    staleTime: 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/import/source-types')),
  });
  const types = sourceTypes.filter((type) => available.data?.some((a) => a.type === type));
  useServerEvent(
    'addons-changed',
    useCallback(() => {
      void queries.invalidateQueries({ queryKey: importKeys.sourceTypes });
      void queries.invalidateQueries({ queryKey: importKeys.sources, exact: true });
    }, [queries]),
  );
  useJobEvents(
    useCallback(
      (job: JobView) => {
        if (!importJobKinds.has(job.kind) || !isFinished(job.state)) return;
        // Der Test fragt die Quelle selbst, er bleibt.
        void queries.invalidateQueries({ queryKey: importKeys.all, predicate: (q) => q.queryKey[3] !== 'test' });
      },
      [queries],
    ),
  );
  const current = sources.data?.find((s) => s.id === selected);
  const created = (source: ImportSourceView | null) => {
    setCreating(false);
    if (source !== null) {
      setSelected(source.id);
      setSaved(null);
    }
  };
  const onSaved = (source: ImportSourceView) => {
    setSaved(source.name);
  };
  return (
    <section aria-labelledby="import-title">
      <PageHeader id="import-title" title={t('admin.import.title')} />
      <p className="hint">{t('admin.import.intro')}</p>
      {types.length > 0 &&
        (creating ? (
          <SourceCreateForm types={types} onDone={created} />
        ) : (
          <IconButton icon="plus" label={t('admin.import.add')} onClick={() => { setSaved(null); setCreating(true); }} />
        ))}
      {available.data !== undefined && types.length === 0 && <p className="hint">{t('admin.import.addUnavailable')}</p>}
      <ErrorText error={available.error} />
      {saved !== null && <Notice>{t('admin.import.saved', { name: saved })}</Notice>}
      <ErrorText error={sources.error} />
      {sources.data?.length === 0 && <p>{t('admin.import.none')}</p>}
      {sources.data !== undefined && sources.data.length > 0 && (
        <table aria-label={t('admin.import.sources')}>
          <thead>
            <tr>
              <th scope="col">{t('admin.import.name')}</th>
              <th scope="col">{t('admin.import.type')}</th>
              <th scope="col">{t('admin.import.status')}</th>
              <th scope="col">{t('admin.import.lastRun')}</th>
              <th scope="col">{t('admin.import.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {sources.data.map((source) => (
              <tr key={source.id} aria-current={source.id === selected ? 'true' : undefined}>
                <th scope="row">{source.name}</th>
                <td>{t(`admin.import.types.${source.type}`, { defaultValue: source.type })}</td>
                <td>
                  {source.archivedAt !== null
                    ? t('admin.import.archivedSince', { date: formatDate(source.archivedAt, i18n.language) })
                    : t(source.typeAvailable ? 'admin.import.active' : 'admin.import.unavailable')}
                  {source.archivedAt !== null && !source.typeAvailable && <span className="hint"> ({t('admin.import.unavailable')})</span>}
                  {source.parallelMode && <span className="hint"> ({t('admin.import.parallelMode')})</span>}
                </td>
                <td>
                  {formatDate(source.lastRunAt, i18n.language)}
                  {source.lastSuccessAt !== null && (
                    <p className="hint">{t('admin.import.lastSuccess', { date: formatDate(source.lastSuccessAt, i18n.language) })}</p>
                  )}
                </td>
                <td className="actions">
                  <IconButton icon={source.id === selected ? 'chevronUp' : 'chevronDown'} label={t(source.id === selected ? 'admin.import.closeFor' : 'admin.import.manageFor', { name: source.name })} aria-expanded={source.id === selected} onClick={() => { setSaved(null); setSelected(source.id === selected ? null : source.id); }} />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {current !== undefined && <SourceDetail key={current.id} source={current} onSaved={onSaved} />}
    </section>
  );
}
