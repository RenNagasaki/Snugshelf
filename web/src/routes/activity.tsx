import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminActivityPage } from '../pages/activity';
import { rootRoute, type NavEntry } from './root';

/** Bereich `activity` (Admin: laufende Wiedergaben, ROADMAP M3 0c, Texte `locales/<sprache>/activity.json`). */
const activityRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/activity',
  component: () => (
    <RequireAuth admin>
      <AdminActivityPage />
    </RequireAuth>
  ),
});

export const routes = [activityRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 70,
    group: 'admin',
    visible: 'admin',
    Link: function ActivityLink() {
      const { t } = useTranslation();
      return <Link to="/admin/activity">{t('nav.activity')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
