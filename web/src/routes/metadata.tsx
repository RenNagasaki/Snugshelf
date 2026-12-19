import { createRoute, Link, redirect } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminContentPage } from '../metadata/AdminContentPage';
import { parseAdminContentSearch } from '../metadata/adminContentSearch';
import { FixMatchButton } from '../metadata/FixMatchButton';
import { rootRoute, type NavEntry } from './root';

/** Bereich `metadata` (Admin: Inhalte je Bibliothek und Fix-Match; Texte `locales/<sprache>/metadata.json`). */
const unmatchedRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/unmatched',
  validateSearch: (search: Record<string, unknown>) => (typeof search['library'] === 'string' && search['library'] !== '' ? { library: search['library'] } : {}),
  beforeLoad: ({ search }) => {
    // eslint-disable-next-line @typescript-eslint/only-throw-error -- TanStack Router leitet per geworfenem redirect um.
    throw redirect({ to: '/admin/content', search: { ...search, unmatched: true }, replace: true });
  },
});

/** Admin content overview per library (D155): search, unmatched filter, fix match per row. */
const contentRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/content',
  validateSearch: parseAdminContentSearch,
  component: function AdminContentRoute() {
    const search = contentRoute.useSearch();
    return (
      <RequireAuth admin>
        <AdminContentPage search={search} />
      </RequireAuth>
    );
  },
});

export const routes = [unmatchedRoute, contentRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 55,
    group: 'admin',
    visible: 'admin',
    Link: function ContentLink() {
      const { t } = useTranslation();
      return <Link to="/admin/content">{t('nav.content')}</Link>;
    },
  },
];

export const slots: ItemSlots = { actions: [{ order: 45, Component: FixMatchButton }] };
