import { useTranslation } from 'react-i18next';
import { PageHeader } from '../ui/blocks';
import { InviteForm } from '../users/InviteForm';
import { UsersTable } from '../users/UsersTable';

/** `/admin/users`: invitation and the compact user list; everything per user is on `/admin/users/$id`. */
export function AdminUsersPage() {
  const { t } = useTranslation();
  return (
    <section>
      <PageHeader title={t('admin.users.title')} />
      <InviteForm />
      <UsersTable />
    </section>
  );
}
