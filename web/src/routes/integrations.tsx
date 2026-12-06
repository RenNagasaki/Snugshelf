import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminIntegrationsPage } from '../pages/integrations';
import { rootRoute, type NavEntry } from './root';

/** Area `integrations` (admin: Sonarr/Radarr instances, connection test, webhook secret; texts `locales/<lang>/integrations.json`). */
const integrationsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/integrations',
  component: () => (
    <RequireAuth admin>
      <AdminIntegrationsPage />
    </RequireAuth>
  ),
});

export const routes = [integrationsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 70,
    group: 'admin',
    visible: 'admin',
    Link: function IntegrationsLink() {
      const { t } = useTranslation();
      return <Link to="/admin/integrations">{t('nav.integrations')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
