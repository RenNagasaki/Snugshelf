import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import '../cleanup/cleanup.css';
import { ErrorText } from '../ui/forms';
import { formatDate, formatDay } from '../ui/format';

export const cleanupKeys = {
  rules: ['cleanup', 'rules'] as const,
  runs: ['cleanup', 'runs'] as const,
  candidates: ['cleanup', 'candidates'] as const,
  trash: ['cleanup', 'trash'] as const,
  myKeeps: ['cleanup', 'keeps', 'me'] as const,
};

/**
 * Admin-Seite `/admin/cleanup` (M4 Welle 0c): Regeln, Läufe, Kandidaten und Papierkorb nur lesend, Platzhalter bis
 * `m4-web` (Regel-Editor mit Vorschau, Freigabe, Papierkorb-Aktionen).
 */
export function AdminCleanupPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const rules = useQuery({ queryKey: cleanupKeys.rules, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules')) });
  const runs = useQuery({ queryKey: cleanupKeys.runs, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/runs')) });
  const candidates = useQuery({ queryKey: cleanupKeys.candidates, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/candidates')) });
  const trash = useQuery({ queryKey: cleanupKeys.trash, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/trash')) });
  return (
    <section aria-labelledby="cleanup-title">
      <h2 id="cleanup-title">{t('admin.cleanup.title')}</h2>
      <ErrorText error={rules.error ?? runs.error ?? candidates.error ?? trash.error} />
      <section aria-labelledby="cleanup-rules">
        <h3 id="cleanup-rules">{t('admin.cleanup.rules.title')}</h3>
        {rules.isSuccess && rules.data.length === 0 && <p>{t('admin.cleanup.rules.empty')}</p>}
        <ul>
          {(rules.data ?? []).map((rule) => (
            <li key={rule.id}>
              {rule.name} ({rule.dryRun ? t('admin.cleanup.rules.dryRun') : t('admin.cleanup.rules.armed')})
            </li>
          ))}
        </ul>
      </section>
      <section aria-labelledby="cleanup-runs">
        <h3 id="cleanup-runs">{t('admin.cleanup.runs.title')}</h3>
        {runs.isSuccess && runs.data.length === 0 && <p>{t('admin.cleanup.runs.empty')}</p>}
        <ul>
          {(runs.data ?? []).map((run) => (
            <li key={run.id}>
              {formatDate(run.startedAt, i18n.language)}: {t(`admin.cleanup.runs.states.${run.state}`)}
            </li>
          ))}
        </ul>
      </section>
      <section aria-labelledby="cleanup-candidates">
        <h3 id="cleanup-candidates">{t('admin.cleanup.candidates.title')}</h3>
        {candidates.isSuccess && candidates.data.items.length === 0 && <p>{t('admin.cleanup.candidates.empty')}</p>}
        <ul>
          {(candidates.data?.items ?? []).map((candidate) => (
            <li key={candidate.id}>
              {candidate.title ?? candidate.itemId}: {formatDay(candidate.deleteAt, i18n.language)}
            </li>
          ))}
        </ul>
      </section>
      <section aria-labelledby="cleanup-trash">
        <h3 id="cleanup-trash">{t('admin.cleanup.trash.title')}</h3>
        {trash.isSuccess && trash.data.length === 0 && <p>{t('admin.cleanup.trash.empty')}</p>}
        <ul>
          {(trash.data ?? []).map((entry) => (
            <li key={entry.id}>{entry.title}</li>
          ))}
        </ul>
      </section>
    </section>
  );
}

/** `/keeps`: eigene Behalten-Markierungen mit Notiz und Ablauf (verlinkt aus `/account`). */
export function KeepsPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const keeps = useQuery({ queryKey: cleanupKeys.myKeeps, queryFn: async () => unwrap(await api.GET('/api/v1/users/me/keeps')) });
  return (
    <section aria-labelledby="keeps-title">
      <h2 id="keeps-title">{t('cleanup.keeps.title')}</h2>
      <ErrorText error={keeps.error} />
      {keeps.isSuccess && keeps.data.length === 0 && <p>{t('cleanup.keeps.empty')}</p>}
      <ul>
        {(keeps.data ?? []).map((keep) => (
          <li key={keep.id}>
            <Link to="/item/$id" params={{ id: keep.itemId }}>
              {keep.title ?? keep.itemId}
            </Link>
            {keep.expiresAt != null && ` · ${t('cleanup.keeps.until', { date: formatDay(keep.expiresAt, i18n.language) })}`}
            {keep.reason != null && keep.reason !== '' && ` · ${keep.reason}`}
          </li>
        ))}
      </ul>
    </section>
  );
}
