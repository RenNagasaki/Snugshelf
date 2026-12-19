import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { CandidatesPage } from '../cleanup/Candidates';
import '../cleanup/cleanup.css';
import { useCleanupEvents } from '../cleanup/events';
import { AdminKeepsPage, KeepsPage } from '../cleanup/Keeps';
import { RuleEditorPage } from '../cleanup/RuleEditor';
import { RulesPage } from '../cleanup/RuleList';
import { RunDetailPage, RunsPage } from '../cleanup/Runs';
import { TrashPage } from '../cleanup/Trash';
import '../ui/admin.css';

export { KeepsPage };

/** Unterseiten von `/admin/cleanup` (M4, Plan `m4-web`), je eine `h2`. */
export const cleanupTabs = [
  { to: '/admin/cleanup/rules', key: 'rules' },
  { to: '/admin/cleanup/runs', key: 'runs' },
  { to: '/admin/cleanup/candidates', key: 'candidates' },
  { to: '/admin/cleanup/keeps', key: 'keeps' },
  { to: '/admin/cleanup/trash', key: 'trash' },
] as const;

/** Rahmen der Admin-Seiten: Unternavigation (der Router markiert die aktive mit `aria-current`) und die Event-Pflege. */
function AdminCleanupLayout({ children }: { readonly children: ReactNode }) {
  const { t } = useTranslation();
  useCleanupEvents();
  return (
    <div className="cleanup-admin">
      <nav aria-label={t('admin.cleanup.title')} className="cleanup-tabs">
        <ul>
          {cleanupTabs.map((tab) => (
            <li key={tab.key}>
              <Link to={tab.to}>{t(`admin.cleanup.tabs.${tab.key}`)}</Link>
            </li>
          ))}
        </ul>
      </nav>
      {children}
    </div>
  );
}

const inLayout = (page: ReactNode) => <AdminCleanupLayout>{page}</AdminCleanupLayout>;

export const AdminCleanupRules = () => inLayout(<RulesPage />);
export const AdminCleanupRule = ({ id }: { readonly id: string }) => inLayout(<RuleEditorPage id={id} />);
export const AdminCleanupRuns = () => inLayout(<RunsPage />);
export const AdminCleanupRun = ({ id }: { readonly id: string }) => inLayout(<RunDetailPage id={id} />);
export const AdminCleanupCandidates = () => inLayout(<CandidatesPage />);
export const AdminCleanupKeeps = () => inLayout(<AdminKeepsPage />);
export const AdminCleanupTrash = () => inLayout(<TrashPage />);
