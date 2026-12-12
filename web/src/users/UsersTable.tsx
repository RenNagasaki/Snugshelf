import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { UserAvatar } from '../avatars/UserAvatar';
import { formatDate } from '../ui/format';
import { ErrorText } from '../ui/forms';
import { useUsers } from '../ui/users';
import './users.css';

/** Compact list: name (link to the detail page), role, status, last sign-in; no actions and no fields in the rows. */
export function UsersTable() {
  const { t, i18n } = useTranslation();
  const auth = useAuth();
  const users = useUsers();
  const self = auth.status === 'signedIn' ? auth.userId : '';
  return (
    <>
      <ErrorText error={users.error} />
      <table>
        <thead>
          <tr>
            <th scope="col">{t('fields.username')}</th>
            <th scope="col">{t('account.role')}</th>
            <th scope="col">{t('admin.users.status')}</th>
            <th scope="col">{t('admin.users.lastLogin')}</th>
          </tr>
        </thead>
        <tbody>
          {users.data?.map((user) => (
            <tr key={user.id}>
              <th scope="row">
                <UserAvatar name={user.name} avatarUrl={user.avatarUrl} className="user-avatar-row" />
                <Link to="/admin/users/$id" params={{ id: user.id }}>
                  {user.name}
                </Link>
                {user.id === self && ` (${t('admin.users.you')})`}
              </th>
              <td>
                {t(`roles.${user.role}`)}
                {user.isGuest && `, ${t('admin.users.guest')}`}
              </td>
              <td>{user.disabled ? t('admin.users.disabled') : t('admin.users.active')}</td>
              <td>{formatDate(user.lastLoginAt, i18n.language)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  );
}
