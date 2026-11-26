import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AdminJobsPage } from '../pages/jobs';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `jobs` (Admin: Aufgaben mit SSE-Fortschritt, Starten von Hand; Texte `locales/<sprache>/jobs.json`). */
const jobsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/jobs',
  component: () => (
    <RequireAuth admin>
      <AdminJobsPage />
    </RequireAuth>
  ),
});

export const routes = [jobsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 50,
    group: 'admin',
    visible: 'admin',
    Link: function JobsLink() {
      const { t } = useTranslation();
      return <Link to="/admin/jobs">{t('nav.jobs')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
