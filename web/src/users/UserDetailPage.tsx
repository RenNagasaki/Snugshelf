import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { useAuth } from '../app/context';
import { UserAvatar } from '../avatars/UserAvatar';
import { PageHeader } from '../ui/blocks';
import { formatDate } from '../ui/format';
import { ErrorText } from '../ui/forms';
import { ListBones, Skeleton } from '../ui/Skeleton';
import { useUsers } from '../ui/users';
import { AccountActions } from './AccountActions';
import { AgeRatingSection } from './AgeRatingSection';
import { DeleteUserSection } from './DeleteUserSection';
import { KeepQuotaSection } from './KeepQuotaSection';
import { LimitsSection } from './LimitsSection';
import { LiveTvSection } from './LiveTvSection';
import { RequestsSection } from './RequestsSection';
import './users.css';
import { IconLink } from '../ui/IconButton';

function BackLink() {
  const { t } = useTranslation();
  return (
    <IconLink to="/admin/users" icon="back" label={t('admin.users.detail.back')} tipAlign="end" />
  );
}

/** `/admin/users/$id`: everything about one user; reads the shared user list, so every change refreshes list and page. */
export function UserDetailPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const users = useUsers();
  const user = users.data?.find((u) => u.id === id);
  if (users.isPending) {
    return (
      <Skeleton>
        <ListBones />
      </Skeleton>
    );
  }
  if (user === undefined) {
    return (
      <section className="user-detail">
        <PageHeader title={t('admin.users.title')} actions={<BackLink />} />
        {users.isError ? <ErrorText error={users.error} /> : <p role="status">{t('errors.user.not_found')}</p>}
      </section>
    );
  }
  return <UserDetail user={user} />;
}

function UserDetail({ user }: { readonly user: UserView }) {
  const { t, i18n } = useTranslation();
  const auth = useAuth();
  const self = auth.status === 'signedIn' && auth.userId === user.id;
  const isAdmin = user.role === 'admin';
  const role = `${t(`roles.${user.role}`)}${user.isGuest ? `, ${t('admin.users.guest')}` : ''}`;
  return (
    <section className="user-detail">
      <PageHeader title={self ? `${user.name} (${t('admin.users.you')})` : user.name} actions={<BackLink />} />
      <UserAvatar name={user.name} avatarUrl={user.avatarUrl} className="user-avatar-large" />
      <dl className="facts">
        <dt>{t('account.role')}</dt>
        <dd>{role}</dd>
        <dt>{t('admin.users.status')}</dt>
        <dd>{user.disabled ? t('admin.users.disabled') : t('admin.users.active')}</dd>
        <dt>{t('admin.users.lastLogin')}</dt>
        <dd>{formatDate(user.lastLoginAt, i18n.language)}</dd>
      </dl>
      <AccountActions user={user} self={self} />
      {isAdmin && <p className="hint">{t('admin.users.detail.adminNote')}</p>}
      {!isAdmin && <AgeRatingSection user={user} />}
      <LimitsSection key={`${String(user.maxStreams)}-${String(user.maxTranscodes)}-${String(user.maxRemoteBitrate)}`} user={user} />
      <KeepQuotaSection key={String(user.maxKeepMarks)} user={user} />
      {!isAdmin && <RequestsSection user={user} />}
      {!isAdmin && <LiveTvSection user={user} />}
      {!self && <DeleteUserSection user={user} />}
    </section>
  );
}
