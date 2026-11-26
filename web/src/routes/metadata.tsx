import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AdminUnmatchedPage } from '../pages/metadata';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `metadata` (Admin: Ungematcht je Bibliothek und Fix-Match; Texte `locales/<sprache>/metadata.json`). */
const unmatchedRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/unmatched',
  component: () => (
    <RequireAuth admin>
      <AdminUnmatchedPage />
    </RequireAuth>
  ),
});

export const routes = [unmatchedRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 60,
    group: 'admin',
    visible: 'admin',
    Link: function UnmatchedLink() {
      const { t } = useTranslation();
      return <Link to="/admin/unmatched">{t('nav.unmatched')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
