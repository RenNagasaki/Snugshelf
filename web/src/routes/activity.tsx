import { createRoute, Link, redirect } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminDashboardPage } from '../pages/activity';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `activity`: das Admin-Dashboard `/admin` (D118) mit laufenden Wiedergaben (ROADMAP M3 0c), Diagrammen zu
 * CPU, RAM, GPU und Bandbreite und dem Transcoding-Stand. Texte `locales/<sprache>/activity.json`.
 */
const dashboardRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin',
  component: () => (
    <RequireAuth admin>
      <AdminDashboardPage />
    </RequireAuth>
  ),
});

/** Frühere Seite „Aktivität“, heute Teil des Dashboards. */
const activityRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/activity',
  beforeLoad: () => {
    // eslint-disable-next-line @typescript-eslint/only-throw-error -- TanStack Router leitet per geworfenem redirect um.
    throw redirect({ to: '/admin' });
  },
});

export const routes = [dashboardRoute, activityRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 10,
    group: 'admin',
    visible: 'admin',
    Link: function DashboardLink() {
      const { t } = useTranslation();
      return (
        <Link to="/admin" activeOptions={{ exact: true }}>
          {t('nav.dashboard')}
        </Link>
      );
    },
  },
];

export const slots: ItemSlots = {};
