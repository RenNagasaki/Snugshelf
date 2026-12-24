import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminAddonsPage } from '../pages/addons';
import { rootRoute, type NavEntry } from './root';

/** Area `addons` (admin: installed addons, install and update, repositories, trusted keys, restart, confirm, removal, data deletion; texts `locales/<lang>/addons.json`). */
const addonsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/addons',
  component: () => (
    <RequireAuth admin>
      <AdminAddonsPage />
    </RequireAuth>
  ),
});

export const routes = [addonsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 72,
    group: 'admin',
    visible: 'admin',
    Link: function AddonsLink() {
      const { t } = useTranslation();
      return <Link to="/admin/addons">{t('nav.addons')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
