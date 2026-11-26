import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminImportPage } from '../pages/import';
import { rootRoute, type NavEntry } from './root';

/** Bereich `import` (Admin: Quellen, Läufe, Bericht, Zuordnungen, ROADMAP M3.5 Welle 0, Texte `locales/<sprache>/import.json`). */
const importRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/import',
  component: () => (
    <RequireAuth admin>
      <AdminImportPage />
    </RequireAuth>
  ),
});

export const routes = [importRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 65,
    group: 'admin',
    visible: 'admin',
    Link: function ImportLink() {
      const { t } = useTranslation();
      return <Link to="/admin/import">{t('nav.import')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
