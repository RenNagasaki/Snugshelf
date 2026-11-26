import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminAppearancePage } from '../pages/appearance';
import { rootRoute, type NavEntry } from './root';

/** Bereich `appearance` (Admin: Erscheinungsbild des Servers, D116, Texte `locales/<sprache>/appearance.json`). */
const appearanceRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/appearance',
  component: () => (
    <RequireAuth admin>
      <AdminAppearancePage />
    </RequireAuth>
  ),
});

export const routes = [appearanceRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 80,
    group: 'admin',
    visible: 'admin',
    Link: function AppearanceLink() {
      const { t } = useTranslation();
      return <Link to="/admin/appearance">{t('nav.appearance')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
