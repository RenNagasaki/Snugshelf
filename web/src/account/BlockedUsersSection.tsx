import { useTranslation } from 'react-i18next';
import { UserAvatar } from '../avatars/UserAvatar';
import { useBlockedUsers, useUnblockUser } from '../social/api';
import { Card } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import '../social/social.css';

/** Account › blocked users (VIEWS.md 8.2): everyone the user blocked, by name, each with "unblock"; live through `user-blocks`. */
export function BlockedUsersSection() {
  const { t } = useTranslation();
  const blocks = useBlockedUsers();
  const unblock = useUnblockUser();
  const users = blocks.data ?? [];
  return (
    <Card title={t('account.blocked.title')}>
      <p className="hint">{t('account.blocked.hint')}</p>
      <ErrorText error={blocks.error ?? unblock.error} />
      {blocks.isSuccess && users.length === 0 && <p>{t('account.blocked.empty')}</p>}
      {users.length > 0 && (
        <ul className="blocked-list">
          {users.map(({ user }) => (
            <li key={user.id} className="blocked-user">
              <UserAvatar name={user.name} avatarUrl={user.avatarUrl} className="review-avatar" />
              <span className="blocked-name">{user.name}</span>
              <button
                type="button"
                aria-label={t('account.blocked.unblockLabel', { name: user.name })}
                disabled={unblock.isPending}
                onClick={() => {
                  unblock.mutate(user.id);
                }}
              >
                {t('account.blocked.unblock')}
              </button>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
