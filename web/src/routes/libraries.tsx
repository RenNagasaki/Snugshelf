import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AdminLibrariesPage } from '../pages/libraries';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `libraries` (Admin: Bibliotheken anlegen und bearbeiten, Scan, Löschen, Zugriff pro User; Texte `locales/<sprache>/libraries.json`). */
const librariesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/libraries',
  component: () => (
    <RequireAuth admin>
      <AdminLibrariesPage />
    </RequireAuth>
  ),
});

export const routes = [librariesRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 40,
    group: 'admin',
    visible: 'admin',
    Link: function LibrariesLink() {
      const { t } = useTranslation();
      return <Link to="/admin/libraries">{t('nav.libraries')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
