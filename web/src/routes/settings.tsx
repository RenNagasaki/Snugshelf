import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminSettingsPage } from '../pages/settings';
import { rootRoute, type NavEntry } from './root';

/** Bereich `settings` (Admin: Einstellungen des Servers zur Laufzeit, D120, Texte `locales/<sprache>/settings.json`). */
const settingsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/settings',
  component: () => (
    <RequireAuth admin>
      <AdminSettingsPage />
    </RequireAuth>
  ),
});

export const routes = [settingsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 85,
    group: 'admin',
    visible: 'admin',
    Link: function SettingsLink() {
      const { t } = useTranslation();
      return <Link to="/admin/settings">{t('nav.settings')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
