import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { PlexSelfImportPage } from '../import/PlexSelfImportPage';
import { useSelfImport } from '../import/useSelfImport';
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

/** Own Plex data (D155 (h)): sign in to Plex once and take over watchlist, playlists, watched state and ratings. */
const selfImportRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/account/plex',
  component: () => (
    <RequireAuth>
      <PlexSelfImportPage />
    </RequireAuth>
  ),
});

export const routes = [importRoute, selfImportRoute] as const;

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
  {
    order: 28,
    group: 'settings',
    visible: 'signedIn',
    paths: ['/account/plex'],
    Link: function SelfImportLink() {
      const { t } = useTranslation();
      const { available, error } = useSelfImport('plex');
      return available === true && error === null ? <Link to="/account/plex">{t('nav.selfImport')}</Link> : null;
    },
  },
];

export const slots: ItemSlots = {};
