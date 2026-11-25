import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { CleanupBanner, KeepAction } from '../cleanup/CleanupSlots';
import type { ItemSlots } from '../item/slots';
import { AdminCleanupPage, KeepsPage } from '../pages/cleanup';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `cleanup` (Lösch-Regeln, ROADMAP M4 Welle 0c, Texte `locales/<sprache>/cleanup.json`): Admin `/admin/cleanup`
 * (Platzhalter bis `m4-web`), `/keeps` (eigene Behalten-Markierungen, verlinkt aus `/account`), Slots `banner` und
 * `actions` (Behalten-Schalter, Stub) der Detailseite. Bausteine in `src/cleanup/`.
 */
const adminCleanupRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/cleanup',
  component: () => (
    <RequireAuth admin>
      <AdminCleanupPage />
    </RequireAuth>
  ),
});

const keepsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/keeps',
  component: () => (
    <RequireAuth>
      <KeepsPage />
    </RequireAuth>
  ),
});

export const routes = [adminCleanupRoute, keepsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 75,
    visible: 'admin',
    Link: function CleanupLink() {
      const { t } = useTranslation();
      return <Link to="/admin/cleanup">{t('nav.cleanup')}</Link>;
    },
  },
];

export const slots: ItemSlots = {
  banner: [{ order: 10, Component: CleanupBanner }],
  actions: [{ order: 30, Component: KeepAction }],
};
