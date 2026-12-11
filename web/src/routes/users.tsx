import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { AdminUsersPage } from '../pages/users';
import type { ItemSlots } from '../item/slots';
import { UserDetailPage } from '../users/UserDetailPage';
import { rootRoute, type NavEntry } from './root';

/** Bereich `users` (Admin: User-Liste, Detailseite je User `/admin/users/$id`, Einladungen, Codes, Texte `locales/<sprache>/users.json`). */
const usersRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/users',
  component: () => (
    <RequireAuth admin>
      <AdminUsersPage />
    </RequireAuth>
  ),
});

const userRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/users/$id',
  component: function UserRoute() {
    const { id } = userRoute.useParams();
    return (
      <RequireAuth admin>
        <UserDetailPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [usersRoute, userRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 20,
    group: 'admin',
    visible: 'admin',
    Link: function UsersLink() {
      const { t } = useTranslation();
      return <Link to="/admin/users">{t('nav.users')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
