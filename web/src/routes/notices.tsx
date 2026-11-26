import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AdminNoticesPage } from '../pages/notices';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `notices` (Admin: Hinweise, Texte `locales/<sprache>/notices.json`). */
const noticesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/notices',
  component: () => (
    <RequireAuth admin>
      <AdminNoticesPage />
    </RequireAuth>
  ),
});

export const routes = [noticesRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 30,
    group: 'admin',
    visible: 'admin',
    Link: function NoticesLink() {
      const { t } = useTranslation();
      return <Link to="/admin/notices">{t('nav.notices')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
