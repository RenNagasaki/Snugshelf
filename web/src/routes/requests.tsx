import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { AdminRequestsPage, MyRequestsPage, parseAdminRequestsSearch } from '../pages/requests';
import { usePendingCount, useRequestEvents } from '../requests/api';
import { ItemRequestAction } from '../requests/RequestButton';
import { useMe } from '../ui/me';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `requests` (D146): own requests `/requests` (settings sidebar 30), the admin queue `/admin/requests` (nav admin 35 with
 * the pending count), item slot `actions` 25 (request in 4K, request missing seasons). Texts `requests.json`.
 */
const myRequestsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/requests',
  component: () => (
    <RequireAuth>
      <MyRequestsPage />
    </RequireAuth>
  ),
});

const adminRequestsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/requests',
  validateSearch: parseAdminRequestsSearch,
  component: function AdminRequestsRoute() {
    const search = adminRequestsRoute.useSearch();
    return (
      <RequireAuth admin>
        <AdminRequestsPage search={search} />
      </RequireAuth>
    );
  },
});

export const routes = [myRequestsRoute, adminRequestsRoute] as const;

export function MyRequestsLink() {
  const { t } = useTranslation();
  const me = useMe();
  if (me.data?.isGuest !== false) return null;
  return <Link to="/requests">{t('nav.requests')}</Link>;
}

export function AdminRequestsLink() {
  const { t } = useTranslation();
  const pending = usePendingCount(true);
  useRequestEvents();
  const count = pending.data ?? 0;
  return (
    <Link to="/admin/requests" aria-label={count > 0 ? t('nav.adminRequestsPending', { count }) : undefined}>
      {t('nav.adminRequests')}
      {count > 0 && (
        <span className="nav-count" aria-hidden="true">
          {count}
        </span>
      )}
    </Link>
  );
}

export const nav: readonly NavEntry[] = [
  { order: 30, group: 'settings', visible: 'signedIn', paths: ['/requests'], Link: MyRequestsLink },
  { order: 35, group: 'admin', visible: 'admin', Link: AdminRequestsLink },
];

export const slots: ItemSlots = { actions: [{ order: 25, Component: ItemRequestAction }] };
